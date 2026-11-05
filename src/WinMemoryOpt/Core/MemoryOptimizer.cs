using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinMemoryOpt.Core
{
    public class ProcessInfo
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
        public double WorkingSetMB { get; set; }
        public DateTime StartTimeUtc { get; set; }
    }

    public class MemoryReleaseResult
    {
        public ApiOutcome Outcome { get; set; } = ApiOutcome.NotExecuted;
        public bool Success => Outcome == ApiOutcome.Success;
        public double? AvailableChangeMB { get; set; }
        public string Details { get; set; } = "";
        public double? UsageBefore { get; set; }
        public double? UsageAfter { get; set; }
    }

    public class DecisionResult
    {
        public OperationOutcome Outcome { get; set; } = OperationOutcome.NotExecuted;
        public OperationOutcome ApiOutcome { get; set; } = OperationOutcome.NotExecuted;
        public double? AvailableChangeMB { get; set; }
    }

    public class MemoryOptimizer
    {
        private static string DescribeRam(PhysicalMemorySample? sample) => sample == null ? "unavailable" :
            $"available bytes={sample.AvailableBytes}, total bytes={sample.TotalBytes}";
        private int _warningsCount = 0;
        private readonly AppConfig _config;
        private readonly IManualOperationBackend _manualBackend;
        private readonly Func<PhysicalMemorySample?> _manualSampler;
        private readonly Action<string, string> _manualLog;
        private readonly IAutomaticTargetBackend _automaticBackend;
        private readonly Func<PhysicalMemorySample?> _automaticRamSampler;
        private readonly Func<CommitSample?> _automaticCommitSampler;
        private readonly Action<string, string> _automaticLog;
        public int Threshold { get; set; }
        public string Mode { get; set; }

        public MemoryOptimizer(AppConfig config, IManualOperationBackend? manualBackend = null,
            Func<PhysicalMemorySample?>? manualSampler = null, Action<string, string>? manualLog = null,
            IAutomaticTargetBackend? automaticBackend = null, Func<PhysicalMemorySample?>? automaticRamSampler = null,
            Func<CommitSample?>? automaticCommitSampler = null, Action<string, string>? automaticLog = null)
        {
            _config = config;
            _manualBackend = manualBackend ?? new WindowsManualOperationBackend();
            _manualSampler = manualSampler ?? TryGetPhysicalSample;
            _manualLog = manualLog ?? AppLogger.Log;
            _automaticBackend = automaticBackend ?? new WindowsAutomaticTargetBackend();
            _automaticRamSampler = automaticRamSampler ?? TryGetPhysicalSample;
            _automaticCommitSampler = automaticCommitSampler ?? CommitMetrics.TryRead;
            _automaticLog = automaticLog ?? AppLogger.Log;
            Threshold = config.Threshold;
            Mode = config.Mode;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            
            public MEMORYSTATUSEX()
            {
                dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public static PhysicalMemorySample? TryGetPhysicalSample()
        {
            var stats = new MEMORYSTATUSEX();
            return GlobalMemoryStatusEx(stats) ? PhysicalMemorySample.FromBytes(stats.ullTotalPhys, stats.ullAvailPhys) : null;
        }

        public static bool TryGetPressureSample(out double usagePercent, out double availableMB)
        {
            var sample = TryGetPhysicalSample();
            usagePercent = sample?.UsagePercent ?? 0;
            availableMB = sample?.AvailableMB ?? 0;
            return sample != null;
        }

        public static List<ProcessInfo> GetHeavyProcesses(int topCount = 3, long minWorkingSetMB = 500)
        {
            var result = new List<ProcessInfo>();
            var processes = Process.GetProcesses();
            foreach (var p in processes)
            {
                try
                {
                    double wsMB = p.WorkingSet64 / (1024.0 * 1024.0);
                    if (wsMB > minWorkingSetMB)
                    {
                        result.Add(new ProcessInfo
                        {
                            Name = p.ProcessName,
                            Id = p.Id,
                            StartTimeUtc = p.StartTime.ToUniversalTime(),
                            WorkingSetMB = Math.Round(wsMB, 2)
                        });
                    }
                }
                catch
                {
                    // Ignore processes that have exited or are inaccessible
                }
                finally
                {
                    p.Dispose();
                }
            }

            return result.OrderByDescending(p => p.WorkingSetMB).Take(topCount).ToList();
        }

        public MemoryReleaseResult InvokeMemoryRelease(string? mode = null, System.Threading.CancellationToken cancellationToken = default)
        {
            string execMode = mode ?? Mode;
            PhysicalMemorySample? Sample()
            {
                try { return _manualSampler(); }
                catch (Exception ex)
                {
                    _manualLog("WARN", "Manual memory measurement unavailable: " + ex.Message);
                    return null;
                }
            }
            try
            {
                if (cancellationToken.IsCancellationRequested) return new MemoryReleaseResult { Details = "Cancelled before operation." };
                var before = Sample();
                if (cancellationToken.IsCancellationRequested)
                {
                    _manualLog("WARN", "Manual operation cancelled after measurement; no API was invoked.");
                    return new MemoryReleaseResult { Details = "Cancelled before operation." };
                }
                ApiOutcome outcome;
                string details;
                switch (execMode)
                {
                    case "Auto":
                    case "ProcessWorkingSet":
                        var batch = _manualBackend.TrimWorkingSets(cancellationToken);
                        outcome = OperationResultClassifier.FromBatch(batch.Succeeded, batch.Failed, !string.IsNullOrEmpty(batch.Reason));
                        details = $"Working set API: succeeded={batch.Succeeded}, failed={batch.Failed}, skipped={batch.Skipped}; maximum 20 candidates. {batch.Reason}";
                        break;
                    case "SystemStandbyList":
                    case "ModifiedPageList":
                    case "SystemWorkingSets":
                        uint status = execMode == "SystemStandbyList" ? _manualBackend.PurgeStandbyList() :
                            execMode == "ModifiedPageList" ? _manualBackend.FlushModifiedPageList() : _manualBackend.PurgeSystemWorkingSets();
                        outcome = NativeStatus.IsSuccess(status) ? ApiOutcome.Success : ApiOutcome.Failure;
                        details = $"{execMode} NTSTATUS: 0x{status:X8}. System-wide operation; per-process exclusions do not apply.";
                        break;
                    default:
                        return new MemoryReleaseResult { Outcome = ApiOutcome.NotExecuted, Details = "Unknown mode; no operation performed." };
                }
                var after = Sample();
                double? change = OperationResultClassifier.AvailableChange(before?.AvailableMB, after?.AvailableMB);
                string measurement = change.HasValue
                    ? $"Immediate available RAM change: {change.Value:F2} MB; this does not establish sustained improvement."
                    : "Memory measurement unavailable; effect cannot be determined.";
                details = $"API result: {outcome}. " + details + " " + measurement;
                _manualLog(outcome == ApiOutcome.Success ? "INFO" : "WARN", $"Manual mode={execMode}; {details} RAM before: {DescribeRam(before)}; RAM after: {DescribeRam(after)}.");
                return new MemoryReleaseResult
                {
                    Outcome = outcome,
                    AvailableChangeMB = change,
                    Details = details,
                    UsageBefore = before?.UsagePercent,
                    UsageAfter = after?.UsagePercent
                };
            }
            catch (Exception ex)
            {
                _manualLog("ERROR", "Manual memory operation failed: " + ex.Message);
                return new MemoryReleaseResult { Outcome = ApiOutcome.Failure, Details = "Operation failed: " + ex.Message };
            }
        }

        public DecisionResult InvokeDecisionEngine(System.Threading.CancellationToken cancellationToken = default, string eventId = "", int round = 0)
        {
            void Log(string level, string message) => _automaticLog(level, $"Automatic event={eventId}; round={round}; {message}");
            var policy = _config.Policy?.Copy();
            int triggerThreshold = Threshold;
            if (policy == null || !policy.IsValid())
            {
                Log("WARN", "Automatic operation not executed: invalid policy configuration.");
                return new DecisionResult { Outcome = OperationOutcome.NotExecuted };
            }
            PhysicalMemorySample? ReadRam()
            {
                try { return _automaticRamSampler(); }
                catch (Exception ex) { Log("WARN", "Automatic RAM measurement unavailable: " + ex.Message); return null; }
            }
            CommitSample? ReadCommit()
            {
                try { return _automaticCommitSampler(); }
                catch (Exception ex) { Log("WARN", "Automatic commit measurement unavailable: " + ex.Message); return null; }
            }
            PhysicalMemorySample? before = ReadRam();
            CommitSample? commitBefore = ReadCommit();
            string? Check(PhysicalMemorySample? ram, CommitSample? commit) => AutomaticPreflight.BlockReason(
                ram?.UsagePercent, ram?.AvailableMB, commit != null && commit.IsValid() ? (double?)commit.UsagePercent : null, triggerThreshold, policy.CommitStopPercent, cancellationToken);
            string? blockReason = Check(before, commitBefore);
            if (blockReason != null)
            {
                Log("WARN", "Automatic operation not executed: " + blockReason);
                return new DecisionResult { Outcome = OperationOutcome.NotExecuted };
            }
            var foreground = _automaticBackend.GetForeground();
            if (foreground == null || foreground.Pid <= 0 || foreground.StartTicks <= 0 || ForegroundPolicy.IsAmbiguousHost(foreground.Name))
            {
                Log("WARN", "Automatic operation not executed: foreground unavailable.");
                return new DecisionResult { Outcome = OperationOutcome.NotExecuted };
            }
            var candidates = _automaticBackend.GetCandidates(policy.MaxTargets);
            BatchOutcome batch = AutomaticBatch.Run(candidates, policy.MaxTargets, cancellationToken,
                target => _automaticBackend.Apply(target, foreground, () => Check(ReadRam(), ReadCommit()), cancellationToken));
            var after = ReadRam();
            var commitAfter = ReadCommit();
            double? change = OperationResultClassifier.AvailableChange(before?.AvailableMB, after?.AvailableMB);
            OperationOutcome apiOutcome = batch.ToOperationOutcome();
            bool validCommitAfter = commitAfter != null && commitAfter.IsValid();
            OperationOutcome outcome = apiOutcome != OperationOutcome.Success ? apiOutcome :
                after == null || !validCommitAfter ? OperationOutcome.MeasurementUnavailable :
                commitAfter!.UsagePercent >= policy.CommitStopPercent ? OperationOutcome.CommitPressure : apiOutcome;
            string DescribeCommit(CommitSample? sample) => sample == null ? "unavailable" :
                $"committed MB={sample.CommittedMB:R}, limit MB={sample.LimitMB:R}, usage percent={sample.UsagePercent:R}";
            Log(outcome == OperationOutcome.Success ? "INFO" : "WARN", $"Decision Engine API result: {apiOutcome}; policy outcome: {outcome}; succeeded={batch.Succeeded}; failed={batch.Failed}; skipped={batch.Skipped}; cancelled={batch.Cancelled}; blocked={batch.Blocked}; exception={batch.ErrorType}; Win32 error={batch.NativeError}; RAM before: {DescribeRam(before)}; RAM after: {DescribeRam(after)}; commit before: {DescribeCommit(commitBefore)}; commit after: {DescribeCommit(commitAfter)}; immediate available-memory change MB={(change.HasValue ? change.Value.ToString("F2") : "unavailable")}. Sustained effect is evaluated separately.");
            return new DecisionResult { Outcome = outcome, ApiOutcome = apiOutcome, AvailableChangeMB = change };
        }

        public static bool IsStartOnBoot()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = "/Query /TN \"WinMemoryOpt_AutoStart\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (Process? p = Process.Start(psi))
                {
                    p?.WaitForExit();
                    if (p?.ExitCode == 0) return true;
                }

                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
                return key?.GetValue("WinMemoryOpt") != null;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetStartOnBoot(bool enable)
        {
            const string taskName = "WinMemoryOpt_AutoStart";
            string exePath;
            using (var current = Process.GetCurrentProcess()) exePath = current.MainModule?.FileName ?? "";
            if (string.IsNullOrWhiteSpace(exePath)) return false;

            try
            {
                if (enable)
                {
                    // Attempt Task Scheduler (Bypass UAC with HIGHEST privilege level at user logon)
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = StartupCommand.CreateArguments(exePath),
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };

                    using (Process? p = Process.Start(psi))
                    {
                        p?.WaitForExit();
                        if (p?.ExitCode == 0)
                        {
                            AppLogger.Log("INFO", "Enabled auto-start via Task Scheduler (Bypass UAC / Highest Privilege).");
                            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                            key?.DeleteValue("WinMemoryOpt", false);
                            return true;
                        }
                    }

                    // Fallback to Registry Run Key if standard user (non-admin command context)
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        if (key == null) return false;
                        key.SetValue("WinMemoryOpt", $"\"{exePath}\"");
                        AppLogger.Log("INFO", "Enabled auto-start via HKCU Registry Run Key (Fallback).");
                    }
                    return true;
                }
                else
                {
                    // Delete Task Scheduler entry (Requires UAC elevation if created as HIGHEST)
                    bool schtasksSuccess = false;
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Delete /TN \"{taskName}\" /F",
                        UseShellExecute = true,
                        Verb = "runas",
                        WindowStyle = ProcessWindowStyle.Hidden
                    };
                    using (Process? p = Process.Start(psi))
                    {
                        p?.WaitForExit();
                        if (p?.ExitCode == 0) schtasksSuccess = true;
                    }

                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                    {
                        key?.DeleteValue("WinMemoryOpt", false);
                    }
                    AppLogger.Log("INFO", "Disabled auto-start on boot.");
                    return schtasksSuccess || !IsStartOnBoot();
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("ERROR", "SetStartOnBoot failed: " + ex.Message);
                return false;
            }
        }

        public void IncrementWarnings()
        {
            _warningsCount++;
        }
    }
}
