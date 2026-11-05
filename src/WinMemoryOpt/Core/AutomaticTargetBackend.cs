using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace WinMemoryOpt.Core
{
    public sealed class ForegroundIdentity
    {
        public int Pid { get; set; }
        public string Name { get; set; } = "";
        public long StartTicks { get; set; }
    }
    public interface IAutomaticTargetBackend
    {
        ForegroundIdentity? GetForeground();
        List<ProcessInfo> GetCandidates(int maximum);
        TargetOutcome Apply(ProcessInfo target, ForegroundIdentity foreground, Func<string?> preflight, System.Threading.CancellationToken cancellation);
    }
    public sealed class WindowsAutomaticTargetBackend : IAutomaticTargetBackend
    {
        public ForegroundIdentity? GetForeground()
        {
            int pid = MemoryHelper.GetForegroundProcessId();
            try
            {
                using (var process = Process.GetProcessById(pid))
                {
                    var foreground = new ForegroundIdentity { Pid = pid, Name = process.ProcessName, StartTicks = process.StartTime.ToUniversalTime().Ticks };
                    return pid > 0 && foreground.StartTicks > 0 && !ForegroundPolicy.IsAmbiguousHost(foreground.Name) ? foreground : null;
                }
            }
            catch { return null; }
        }
        public List<ProcessInfo> GetCandidates(int maximum) => MemoryOptimizer.GetHeavyProcesses(20, 200);
        public TargetOutcome Apply(ProcessInfo target, ForegroundIdentity foreground, Func<string?> preflight, System.Threading.CancellationToken cancellation)
        {
            if (!ProcessSnapshot.TryGetParents(out var parents) || !parents.ContainsKey(foreground.Pid) || !parents.ContainsKey(target.Id)) return TargetOutcome.Blocked;
            if (ForegroundPolicy.ProtectedPids(foreground.Pid, parents).Contains(target.Id) ||
                ForegroundPolicy.SameImage(foreground.Name, target.Name) || MemoryHelper.IsProtectedProcessName(target.Name)) return TargetOutcome.Skipped;
            using (var process = Process.GetProcessById(target.Id))
            {
                if (!ProcessIdentity.Matches(target.Id, target.StartTimeUtc.Ticks, process.Id, process.StartTime.ToUniversalTime().Ticks) ||
                    !string.Equals(process.ProcessName, target.Name, StringComparison.OrdinalIgnoreCase) ||
                    !ProcessSnapshot.MatchesForeground(foreground.Pid, foreground.Name, foreground.StartTicks) ||
                    MemoryHelper.IsProtectedProcessName(process.ProcessName)) return TargetOutcome.Blocked;
                using (var handle = ProcessAccess.OpenWorkingSetTarget(target.Id, target.StartTimeUtc.Ticks))
                {
                    if (!ProcessSnapshot.MatchesForeground(foreground.Pid, foreground.Name, foreground.StartTicks)) return TargetOutcome.Blocked;
                    string? reason = preflight();
                    if (reason != null) { AppLogger.Log("INFO", "Automatic target not executed: " + reason); return reason == "RAM pressure no longer meets the trigger" ? TargetOutcome.PressureRelieved : TargetOutcome.Blocked; }
                    if (!ProcessSnapshot.MatchesForeground(foreground.Pid, foreground.Name, foreground.StartTicks)) return TargetOutcome.Blocked;
                    if (cancellation.IsCancellationRequested) return TargetOutcome.Blocked;
                    bool ok = MemoryHelper.EmptyWorkingSet(handle.DangerousGetHandle());
                    int error = ok ? 0 : Marshal.GetLastWin32Error();
                    AppLogger.Log(ok ? "INFO" : "WARN", $"Automatic working set operation: {target.Name} (PID: {target.Id}), success: {ok}, Win32 error: {error}");
                    return ok ? TargetOutcome.Succeeded : TargetOutcome.Failed;
                }
            }
        }
    }
}
