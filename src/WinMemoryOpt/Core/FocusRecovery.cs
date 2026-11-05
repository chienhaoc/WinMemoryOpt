using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WinMemoryOpt.Core
{
    public sealed class FocusSnapshot
    {
        public int Pid { get; set; }
        public long StartUtcTicks { get; set; }
        public int Priority { get; set; }
        public uint ControlMask { get; set; }
        public uint StateMask { get; set; }
    }

    public enum FocusRestoreStatus { Restored, GoneOrReused, Failed }

    // Journal is written before any changes. An unresolved entry is never silently discarded.
    public sealed class FocusRecovery
    {
        private static string JournalPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WinMemoryOpt", "focus-recovery.json");
        private readonly List<FocusSnapshot> _entries = new List<FocusSnapshot>();
        private readonly FocusJournal _journal;
        private readonly Func<FocusSnapshot, FocusRestoreStatus> _restoreTarget;
        private readonly Action<string, string> _log;
        public int Pending => _entries.Count;
        public bool JournalReadable { get; private set; } = true;

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessInformation(IntPtr process, int infoClass, ref MemoryHelper.PROCESS_POWER_THROTTLING_STATE info, uint size);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetPriorityClass(IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetPriorityClass(IntPtr process, uint priority);

        public FocusRecovery() : this(JournalPath, RestoreWindows, AppLogger.Log) { }

        public FocusRecovery(string journalPath, Func<FocusSnapshot, FocusRestoreStatus> restoreTarget, Action<string, string> log)
        {
            _journal = new FocusJournal(journalPath);
            _restoreTarget = restoreTarget ?? throw new ArgumentNullException(nameof(restoreTarget));
            _log = log ?? throw new ArgumentNullException(nameof(log));
            try
            {
                if (!_journal.TryRead(out var entries) || entries == null) throw new InvalidDataException("Missing focus recovery data");
                foreach (var item in entries)
                {
                    if (item == null || item.Pid <= 0 || item.StartUtcTicks <= 0 || item.StartUtcTicks > DateTime.MaxValue.Ticks ||
                        !Enum.IsDefined(typeof(ProcessPriorityClass), item.Priority) || (item.StateMask & ~item.ControlMask) != 0 ||
                        _entries.Exists(existing => existing.Pid == item.Pid && existing.StartUtcTicks == item.StartUtcTicks))
                        throw new InvalidDataException("Invalid focus recovery entry");
                    _entries.Add(item);
                }
            }
            catch (Exception ex) { JournalReadable = false; _log("ERROR", "Focus recovery data unavailable: " + ex.Message); }
        }

        private bool Save()
        {
            if (_journal.TryWrite(_entries)) return true;
            _log("ERROR", "Focus recovery write failed.");
            return false;
        }

        public TargetOutcome Apply(ProcessInfo target, int foregroundPid, string foregroundName, long foregroundStartTicks, System.Threading.CancellationToken cancellation = default)
        {
            if (cancellation.IsCancellationRequested || !JournalReadable || foregroundPid <= 0 || ForegroundPolicy.IsAmbiguousHost(foregroundName) ||
                !ProcessSnapshot.TryGetParents(out var parents) || !parents.ContainsKey(foregroundPid) || !parents.ContainsKey(target.Id)) return TargetOutcome.Blocked;
            if (ForegroundPolicy.SameImage(foregroundName, target.Name) || MemoryHelper.IsProtectedProcessName(target.Name) ||
                ForegroundPolicy.ProtectedPids(foregroundPid, parents).Contains(target.Id)) return TargetOutcome.Skipped;
            try
            {
                using (var process = Process.GetProcessById(target.Id))
                {
                    if (!ProcessIdentity.Matches(target.Id, target.StartTimeUtc.Ticks, process.Id, process.StartTime.ToUniversalTime().Ticks) || process.ProcessName != target.Name ||
                        MemoryHelper.IsProtectedProcessName(process.ProcessName) || !ProcessSnapshot.MatchesForeground(foregroundPid, foregroundName, foregroundStartTicks)) return TargetOutcome.Blocked;
                    using (var handle = ProcessAccess.OpenFocusTarget(target.Id, target.StartTimeUtc.Ticks, true))
                    {
                        if (!ProcessSnapshot.MatchesForeground(foregroundPid, foregroundName, foregroundStartTicks)) return TargetOutcome.Blocked;
                        IntPtr raw = handle.DangerousGetHandle();
                        var state = new MemoryHelper.PROCESS_POWER_THROTTLING_STATE { Version = 1 };
                        if (!GetProcessInformation(raw, 4, ref state, (uint)Marshal.SizeOf(typeof(MemoryHelper.PROCESS_POWER_THROTTLING_STATE))))
                        { int error = Marshal.GetLastWin32Error(); _log("WARN", $"Focus GetProcessInformation failed; Win32 error={error}."); return TargetOutcome.Failed; }
                        uint priority = GetPriorityClass(raw);
                        if (priority == 0) { int error = Marshal.GetLastWin32Error(); _log("WARN", $"Focus GetPriorityClass failed; Win32 error={error}."); return TargetOutcome.Failed; }
                        if (!Enum.IsDefined(typeof(ProcessPriorityClass), (int)priority)) { _log("WARN", $"Focus priority class is unsupported: {priority}."); return TargetOutcome.Failed; }
                        var snapshot = new FocusSnapshot { Pid = target.Id, StartUtcTicks = target.StartTimeUtc.Ticks, Priority = (int)priority, ControlMask = state.ControlMask, StateMask = state.StateMask };
                        var newState = new MemoryHelper.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = 1, StateMask = 1 };
                        bool StillAllowed()
                        {
                            bool valid = ProcessSnapshot.TryGetParents(out var currentParents);
                            return ForegroundPolicy.Assess(foregroundPid, foregroundName, target.Id, target.Name,
                                valid ? currentParents : null, ProcessSnapshot.MatchesForeground(foregroundPid, foregroundName, foregroundStartTicks),
                                MemoryHelper.IsProtectedProcessName(target.Name)) == TargetOutcome.Succeeded;
                        }
                        FocusTransactionResult outcome = FocusTransaction.Run(
                            () => { _entries.Add(snapshot); if (Save()) return true; _entries.Remove(snapshot); return false; },
                            () => { bool ok = MemoryHelper.SetProcessInformation(raw, 4, ref newState, (uint)Marshal.SizeOf(typeof(MemoryHelper.PROCESS_POWER_THROTTLING_STATE))); if (!ok) { int error = Marshal.GetLastWin32Error(); _log("WARN", $"Focus SetProcessInformation failed; Win32 error={error}."); } return ok; },
                            () => { if (!SetPriorityClass(raw, (uint)ProcessPriorityClass.Idle)) { int error = Marshal.GetLastWin32Error(); _log("WARN", $"Focus SetPriorityClass failed; Win32 error={error}."); throw new System.ComponentModel.Win32Exception(error); } },
                            () => Restore(snapshot), cancellation, StillAllowed, () => Remove(snapshot));
                        if (outcome != FocusTransactionResult.Applied)
                        {
                            AppLogger.Log("WARN", "Focus transaction result: " + outcome);
                            return FocusTransaction.Classify(outcome);
                        }
                        if (cancellation.IsCancellationRequested || !StillAllowed() || cancellation.IsCancellationRequested)
                        { Restore(snapshot); return TargetOutcome.Blocked; }
                        if (!MemoryHelper.EmptyWorkingSet(raw))
                        {
                            int error = Marshal.GetLastWin32Error();
                            _log("WARN", $"Focus working set trim failed; Win32 error={error}; priority and efficiency changes are recorded for restoration.");
                            return TargetOutcome.Failed;
                        }
                        return TargetOutcome.Succeeded;
                    }
                }
            }
            catch (Exception ex) { AppLogger.Log("WARN", "Focus operation failed; recovery entry retained: " + ex.Message); return TargetOutcome.Failed; }
        }

        private bool Restore(FocusSnapshot snapshot)
        {
            try
            {
                var status = _restoreTarget(snapshot);
                if (status == FocusRestoreStatus.Restored || status == FocusRestoreStatus.GoneOrReused) return Remove(snapshot);
                _log("WARN", "Focus restoration incomplete; recovery entry retained.");
                return false;
            }
            catch (Exception ex) { _log("WARN", "Focus restore failed: " + ex.Message); return false; }
        }

        private static FocusRestoreStatus RestoreWindows(FocusSnapshot snapshot)
        {
                Process process;
                try { process = Process.GetProcessById(snapshot.Pid); }
                catch (ArgumentException) { return FocusRestoreStatus.GoneOrReused; }
                using (process)
                {
                    if (!ProcessIdentity.Matches(snapshot.Pid, snapshot.StartUtcTicks, process.Id, process.StartTime.ToUniversalTime().Ticks)) return FocusRestoreStatus.GoneOrReused;
                    using (var handle = ProcessAccess.OpenFocusTarget(snapshot.Pid, snapshot.StartUtcTicks, false))
                    {
                        IntPtr raw = handle.DangerousGetHandle();
                        var state = new MemoryHelper.PROCESS_POWER_THROTTLING_STATE { Version = 1, ControlMask = snapshot.ControlMask, StateMask = snapshot.StateMask };
                        bool restored = FocusRestore.Run(
                            () => { bool ok = MemoryHelper.SetProcessInformation(raw, 4, ref state, (uint)Marshal.SizeOf(typeof(MemoryHelper.PROCESS_POWER_THROTTLING_STATE))); if (!ok) { int error = Marshal.GetLastWin32Error(); AppLogger.Log("WARN", $"Focus power restoration failed; Win32 error={error}."); } return ok; },
                            () => { bool ok = SetPriorityClass(raw, (uint)snapshot.Priority); if (!ok) { int error = Marshal.GetLastWin32Error(); AppLogger.Log("WARN", $"Focus priority restoration failed; Win32 error={error}."); } return ok; },
                            () => true);
                        return restored ? FocusRestoreStatus.Restored : FocusRestoreStatus.Failed;
                    }
                }
        }

        private bool Remove(FocusSnapshot snapshot)
        {
            int index = _entries.IndexOf(snapshot);
            _entries.RemoveAt(index);
            if (Save()) return true;
            _entries.Insert(index, snapshot);
            return false;
        }

        public int RestoreAll()
        {
            if (!JournalReadable) return 0;
            int restored = 0;
            foreach (var entry in _entries.ToArray()) if (Restore(entry)) restored++;
            return restored;
        }
    }
}
