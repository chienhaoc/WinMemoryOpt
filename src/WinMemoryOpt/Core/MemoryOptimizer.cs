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
    }

    public class MemoryReleaseResult
    {
        public bool Success { get; set; }
        public double ReclaimedMB { get; set; }
        public string Details { get; set; } = "";
        public double UsageBefore { get; set; }
        public double UsageAfter { get; set; }
        public string? HeavyApps { get; set; }
    }

    public class DecisionResult
    {
        public bool Success { get; set; }
        public double ReclaimedMB { get; set; }
    }

    public class MemoryOptimizer
    {
        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OneDrive", "OneDrive.Sync.Service", "svchost", "System", "Registry",
            "csrss", "wininit", "services", "lsass", "winlogon", "dwm", "explorer",
            "MsMpEng", "SearchApp", "SearchIndexer", "RuntimeBroker", "Memory Compression",
            "WinMemoryOpt"
        };

        private int _warningsCount = 0;
        private readonly AppConfig _config;
        public int Threshold { get; set; }
        public string Mode { get; set; }

        public MemoryOptimizer(AppConfig config)
        {
            _config = config;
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

        public static double GetCurrentMemoryUsagePercent()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats) && stats.ullTotalPhys > 0)
            {
                return Math.Round((double)(stats.ullTotalPhys - stats.ullAvailPhys) / stats.ullTotalPhys * 100.0, 2);
            }
            return 0;
        }

        public static (double FreeGB, double TotalGB) GetMemoryStats()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats))
            {
                return (
                    Math.Round(stats.ullAvailPhys / (1024.0 * 1024.0 * 1024.0), 2),
                    Math.Round(stats.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 2)
                );
            }
            return (0, 0);
        }

        public static (double FreeGB, double TotalGB) GetVirtualMemoryStats()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats))
            {
                return (
                    Math.Round(stats.ullAvailPageFile / (1024.0 * 1024.0 * 1024.0), 2),
                    Math.Round(stats.ullTotalPageFile / (1024.0 * 1024.0 * 1024.0), 2)
                );
            }
            return (0, 0);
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

        public MemoryReleaseResult InvokeMemoryRelease(string? mode = null)
        {
            string execMode = mode ?? Mode;
            AppLogger.Log("INFO", $"Memory release triggered. Mode: {execMode}");
            
            var statsBefore = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(statsBefore);
            double memBeforeMB = statsBefore.ullAvailPhys / (1024.0 * 1024.0);
            double totalMemMB = statsBefore.ullTotalPhys / (1024.0 * 1024.0);

            var heavyProcs = GetHeavyProcesses(3, 500);
            string? heavyProcNames = null;
            if (heavyProcs.Count > 0)
            {
                heavyProcNames = string.Join(", ", heavyProcs.Select(p => $"{p.Name} ({p.WorkingSetMB} MB)"));
                AppLogger.Log("WARN", $"Active Response: Detected heavy applications running: {heavyProcNames}. Preparing aggressive trim.");
            }

            bool success = true;
            string details = "";

            try
            {
                switch (execMode)
                {
                    case "ProcessWorkingSet":
                        int count = MemoryHelper.PurgeWorkingSets();
                        details = $"Trimmed working sets of {count} processes.";
                        break;
                    case "SystemStandbyList":
                        uint status = MemoryHelper.PurgeStandbyList(false);
                        details = $"Purged standby list. status: 0x{status:X}";
                        break;
                    case "ModifiedPageList":
                        status = MemoryHelper.FlushModifiedPageList();
                        details = $"Flushed modified page list. status: 0x{status:X}";
                        break;
                    case "SystemWorkingSets":
                        status = MemoryHelper.PurgeSystemWorkingSets();
                        details = $"Purged system-wide working sets. status: 0x{status:X}";
                        break;
                    case "Auto":
                        int countAuto = MemoryHelper.PurgeWorkingSets();
                        details = $"Auto mode: Trimmed {countAuto} eligible processes; skipped global cache purges for stability.";
                        break;
                    default:
                        AppLogger.Log("WARN", $"Unknown release mode: {execMode}. Defaulting to Auto.");
                        int countDef = MemoryHelper.PurgeWorkingSets();
                        details = $"Default mode: Trimmed {countDef} processes.";
                        break;
                }

                var statsAfter = new MEMORYSTATUSEX();
                GlobalMemoryStatusEx(statsAfter);
                double memAfterMB = statsAfter.ullAvailPhys / (1024.0 * 1024.0);
                double savedMB = Math.Round(memAfterMB - memBeforeMB, 2);
                bool meaningfulImprovement = savedMB >= 0;
                
                double pctBefore = totalMemMB > 0 ? Math.Round(((totalMemMB - memBeforeMB) / totalMemMB) * 100, 1) : 0;
                double pctAfter = totalMemMB > 0 ? Math.Round(((totalMemMB - memAfterMB) / totalMemMB) * 100, 1) : 0;

                AppLogger.Log(meaningfulImprovement ? "SUCCESS" : "WARN", $"{details} Reclaimed: {savedMB} MB. Memory usage went from {pctBefore}% to {pctAfter}%.");
                
                return new MemoryReleaseResult
                {
                    Success = success && meaningfulImprovement,
                    ReclaimedMB = Math.Max(0, savedMB),
                    Details = details,
                    UsageBefore = pctBefore,
                    UsageAfter = pctAfter,
                    HeavyApps = heavyProcNames
                };
            }
            catch (Exception ex)
            {
                AppLogger.Log("ERROR", $"Failed to execute memory release: {ex.Message}");
                return new MemoryReleaseResult
                {
                    Success = false,
                    ReclaimedMB = 0,
                    Details = $"Error: {ex.Message}",
                    UsageBefore = 0,
                    UsageAfter = 0,
                    HeavyApps = null
                };
            }
        }

        public DecisionResult InvokeDecisionEngine()
        {
            var stats = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(stats);
            double totalMem = stats.ullTotalPhys;
            double freeMem = stats.ullAvailPhys;
            double currentUsagePercent = totalMem > 0 ? Math.Round(((totalMem - freeMem) / totalMem) * 100, 2) : 0;

            if (currentUsagePercent < 60)
            {
                AppLogger.Log("DEBUG", $"Logic -> Memory usage is below 60% ({currentUsagePercent}%). Healthy state, action aborted.");
                return new DecisionResult { Success = false, ReclaimedMB = 0 };
            }

            string defensePosture = "Standard";
            if (_warningsCount > 5) defensePosture = "Aggressive";
            else if (_warningsCount > 0) defensePosture = "Guarded";

            AppLogger.Log("INFO", $"Logic -> Triggered Optimization. Defense Posture: {defensePosture}. Current Usage: {currentUsagePercent}%");

            int fgPid = MemoryHelper.GetForegroundProcessId();
            string? fgProcName = null;
            if (fgPid > 0)
            {
                try
                {
                    using (var fgProc = Process.GetProcessById(fgPid))
                    {
                        fgProcName = fgProc.ProcessName;
                        AppLogger.Log("INFO", $"Action -> Protecting foreground app: {fgProcName} (PID: {fgPid})");
                    }
                }
                catch { }
            }

            var heavyProcs = GetHeavyProcesses(10, 200);
            var badApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "devenv", "Code", "Discord", "Teams" };

            foreach (var p in heavyProcs)
            {
                if (fgPid > 0 && p.Id == fgPid)
                {
                    AppLogger.Log("INFO", $"Action -> Skipped: {p.Name} (PID: {p.Id}) | Rule: Foreground App Protection");
                    continue;
                }

                if (ProtectedProcessNames.Contains(p.Name))
                {
                    AppLogger.Log("INFO", $"Action -> Skipped: {p.Name} (PID: {p.Id}) | Rule: Protected system/sync process");
                    continue;
                }

                if (badApps.Contains(p.Name))
                {
                    MemoryHelper.PurgeProcessWorkingSetById(p.Id);
                    AppLogger.Log("INFO", $"Action -> Suppressing: {p.Name} (PID: {p.Id}) | Rule: Matched BadAppsDB (Currently {p.WorkingSetMB} MB)");
                }
                else
                {
                    try
                    {
                        using (var proc = Process.GetProcessById(p.Id))
                        {
                            MemoryHelper.EmptyWorkingSet(proc.Handle);
                            AppLogger.Log("INFO", $"Action -> Micro-optimizing: {p.Name} (PID: {p.Id}) | Rule: WorkingSet > 200MB (Currently {p.WorkingSetMB} MB)");
                        }
                    }
                    catch { }
                }
            }

            AppLogger.Log("INFO", "Action -> Skipped global standby-list purge | Rule: Safe automatic mode");

            var statsAfter = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(statsAfter);
            double savedMB = Math.Round(((double)statsAfter.ullAvailPhys - (double)freeMem) / (1024.0 * 1024.0), 2);
            
            bool meaningfulImprovement = savedMB >= 32;
            AppLogger.Log(meaningfulImprovement ? "SUCCESS" : "WARN", $"Decision Engine completed. Reclaimed: {savedMB} MB. Meaningful improvement: {meaningfulImprovement}.");

            return new DecisionResult
            {
                Success = meaningfulImprovement,
                ReclaimedMB = Math.Max(0, savedMB)
            };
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
            string exePath = Process.GetCurrentProcess().MainModule?.FileName ?? "";

            try
            {
                if (enable)
                {
                    // Attempt Task Scheduler (Bypass UAC with HIGHEST privilege level at user logon)
                    string formattedTr = $"\"{exePath}\"";
                    ProcessStartInfo psi = new ProcessStartInfo
                    {
                        FileName = "schtasks.exe",
                        Arguments = $"/Create /TN \"{taskName}\" /TR \"{formattedTr}\" /SC ONLOGON /RL HIGHEST /F",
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
                        key?.SetValue("WinMemoryOpt", $"\"{exePath}\"");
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
