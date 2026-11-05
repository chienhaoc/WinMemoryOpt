using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Diagnostics;

namespace WinMemoryOpt.Core
{
    public class MemoryHelper
    {
        private static readonly HashSet<string> ProtectedProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "OneDrive", "OneDrive.Sync.Service", "svchost", "System", "Registry",
            "csrss", "wininit", "services", "lsass", "winlogon", "dwm", "explorer",
            "MsMpEng", "SearchApp", "SearchIndexer", "RuntimeBroker", "Memory Compression",
            "WinMemoryOpt"
        };

        public static bool IsProtectedProcessName(string name) => ProtectedProcessNames.Contains(name);

        // SystemMemoryListInformation = 80
        private const int SystemMemoryListInformation = 80;

        // Commands for SystemMemoryListInformation
        public enum SystemMemoryListCommand
        {
            MemoryEmptyWorkingSets = 2,
            MemoryFlushModifiedList = 3,
            MemoryPurgeStandbyList = 4,
            MemoryPurgeLowPriorityStandbyList = 5
        }

        [DllImport("ntdll.dll")]
        public static extern uint NtSetSystemInformation(
            int SystemInformationClass,
            IntPtr SystemInformation,
            int SystemInformationLength
        );

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessWorkingSetSize(
            IntPtr hProcess,
            IntPtr dwMinimumWorkingSetSize,
            IntPtr dwMaximumWorkingSetSize
        );

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr hIcon);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        public static uint GetForegroundWindowPID()
        {
            IntPtr hWnd = GetForegroundWindow();
            if (hWnd != IntPtr.Zero)
            {
                uint pid;
                GetWindowThreadProcessId(hWnd, out pid);
                return pid;
            }
            return 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessInformation(
            IntPtr hProcess,
            int ProcessInformationClass,
            ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
            uint ProcessInformationSize
        );

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool OpenProcessToken(
            IntPtr ProcessHandle,
            uint DesiredAccess,
            out IntPtr TokenHandle
        );

        [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Auto)]
        public static extern bool LookupPrivilegeValue(
            string? lpSystemName,
            string lpName,
            out LUID lpLuid
        );

        [DllImport("advapi32.dll", SetLastError = true)]
        public static extern bool AdjustTokenPrivileges(
            IntPtr TokenHandle,
            bool DisableAllPrivileges,
            ref TOKEN_PRIVILEGES NewState,
            int BufferLength,
            IntPtr PreviousState,
            IntPtr ReturnLength
        );

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID
        {
            public uint LowPart;
            public int HighPart;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct LUID_AND_ATTRIBUTES
        {
            public LUID Luid;
            public uint Attributes;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct TOKEN_PRIVILEGES
        {
            public uint PrivilegeCount;
            public LUID_AND_ATTRIBUTES Privilege;
        }

        private const uint TOKEN_ADJUST_PRIVILEGES = 0x00000020;
        private const uint TOKEN_QUERY = 0x00000008;
        private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

        private const string SE_INCREASE_QUOTA_NAME = "SeIncreaseQuotaPrivilege";
        private const string SE_PROFILE_SINGLE_PROCESS_NAME = "SeProfileSingleProcessPrivilege";

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        public static bool EnablePrivilege(string privilegeName)
        {
            IntPtr hToken = IntPtr.Zero;
            try
            {
                bool tokenOpened;
                using (var currentProcess = Process.GetCurrentProcess())
                {
                    tokenOpened = OpenProcessToken(currentProcess.Handle, TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out hToken);
                }
                if (!tokenOpened)
                {
                    return false;
                }

                LUID luid;
                if (!LookupPrivilegeValue(null, privilegeName, out luid))
                {
                    return false;
                }

                TOKEN_PRIVILEGES tp = new TOKEN_PRIVILEGES();
                tp.PrivilegeCount = 1;
                tp.Privilege.Luid = luid;
                tp.Privilege.Attributes = SE_PRIVILEGE_ENABLED;

                bool adjusted = AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                return adjusted && Marshal.GetLastWin32Error() == 0;
            }
            finally
            {
                if (hToken != IntPtr.Zero)
                {
                    CloseHandle(hToken);
                }
            }
        }

        public static bool EnableMemoryPrivileges()
        {
            bool q = EnablePrivilege(SE_INCREASE_QUOTA_NAME);
            bool p = EnablePrivilege(SE_PROFILE_SINGLE_PROCESS_NAME);
            return q && p;
        }

        public sealed class WorkingSetBatchResult
        {
            public int Succeeded { get; set; }
            public int Failed { get; set; }
            public int Skipped { get; set; }
            public string Reason { get; set; } = "";
        }

        // One manually requested batch is limited; targeted cleanup remains separately available.
        public static WorkingSetBatchResult PurgeWorkingSets(System.Threading.CancellationToken cancellationToken = default)
        {
            const int maxTargets = 20;
            var result = new WorkingSetBatchResult();
            foreach (var selected in MemoryOptimizer.GetHeavyProcesses(maxTargets, 0))
            {
                if (cancellationToken.IsCancellationRequested)
                { result.Reason = "Cancelled; remaining targets not attempted."; break; }
                bool StillAllowed()
                {
                    return ForegroundPolicy.Refresh(() => AssessCurrentForeground(selected)) == TargetOutcome.Succeeded;
                }
                if (!StillAllowed()) { result.Skipped++; continue; }
                TargetOutcome targetOutcome = PurgeProcessWorkingSet(selected, cancellationToken, StillAllowed);
                if (targetOutcome == TargetOutcome.Succeeded) result.Succeeded++;
                else if (targetOutcome == TargetOutcome.Blocked)
                { result.Skipped++; }
                else
                {
                    result.Failed++;
                }
            }
            return result;
        }

        private static TargetOutcome AssessCurrentForeground(ProcessInfo selected)
        {
            try
            {
                int pid = GetForegroundProcessId();
                using (var foreground = Process.GetProcessById(pid))
                {
                    string name = foreground.ProcessName;
                    long start = foreground.StartTime.ToUniversalTime().Ticks;
                    bool valid = ProcessSnapshot.TryGetParents(out var parents);
                    return ForegroundPolicy.Assess(pid, name, selected.Id, selected.Name, valid ? parents : null,
                        ProcessSnapshot.MatchesForeground(pid, name, start), IsProtectedProcessName(selected.Name));
                }
            }
            catch { return TargetOutcome.Blocked; }
        }

        // Reopen and verify the selected process immediately before the operation.
        public static TargetOutcome PurgeProcessWorkingSet(ProcessInfo selected, System.Threading.CancellationToken cancellationToken = default, Func<bool>? preflight = null)
        {
            bool attempted = false;
            try
            {
                using (var process = Process.GetProcessById(selected.Id))
                {
                    if (!ProcessIdentity.Matches(selected.Id, selected.StartTimeUtc.Ticks, process.Id, process.StartTime.ToUniversalTime().Ticks) ||
                        !string.Equals(selected.Name, process.ProcessName, StringComparison.OrdinalIgnoreCase) ||
                        IsProtectedProcessName(process.ProcessName)) return TargetOutcome.Blocked;
                    using (var handle = ProcessAccess.OpenWorkingSetTarget(selected.Id, selected.StartTimeUtc.Ticks))
                    {
                        return WorkingSetAttempt.RunDetailed(
                            () => { attempted = true; bool ok = SetProcessWorkingSetSize(handle.DangerousGetHandle(), new IntPtr(-1), new IntPtr(-1)); if (!ok) AppLogger.Log("WARN", $"SetProcessWorkingSetSize failed: Win32 error {Marshal.GetLastWin32Error()}"); return ok; },
                            () => { attempted = true; bool ok = EmptyWorkingSet(handle.DangerousGetHandle()); if (!ok) AppLogger.Log("WARN", $"EmptyWorkingSet failed: Win32 error {Marshal.GetLastWin32Error()}"); return ok; }, cancellationToken, preflight);
                    }
                }
            }
            catch (Exception ex)
            {
                string error = ex is System.ComponentModel.Win32Exception win32 ? win32.NativeErrorCode.ToString() : "unavailable";
                AppLogger.Log("WARN", $"Working set target unavailable: {ex.GetType().Name}; Win32 error: {error}");
                return attempted ? TargetOutcome.Failed : TargetOutcome.Blocked;
            }
        }

        public static uint PurgeStandbyList(bool lowPriorityOnly = false)
        {
            if (!EnableMemoryPrivileges())
                AppLogger.Log("WARN", "One or more requested memory privileges could not be enabled; NT status will determine the operation result.");
            
            SystemMemoryListCommand cmd = lowPriorityOnly 
                ? SystemMemoryListCommand.MemoryPurgeLowPriorityStandbyList 
                : SystemMemoryListCommand.MemoryPurgeStandbyList;

            int commandVal = (int)cmd;
            IntPtr pCommand = Marshal.AllocHGlobal(sizeof(int));
            Marshal.WriteInt32(pCommand, commandVal);

            try
            {
                uint result = NtSetSystemInformation(
                    SystemMemoryListInformation,
                    pCommand,
                    sizeof(int)
                );
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(pCommand);
            }
        }

        public static uint FlushModifiedPageList()
        {
            if (!EnableMemoryPrivileges())
                AppLogger.Log("WARN", "One or more requested memory privileges could not be enabled; NT status will determine the operation result.");

            int commandVal = (int)SystemMemoryListCommand.MemoryFlushModifiedList;
            IntPtr pCommand = Marshal.AllocHGlobal(sizeof(int));
            Marshal.WriteInt32(pCommand, commandVal);

            try
            {
                uint result = NtSetSystemInformation(
                    SystemMemoryListInformation,
                    pCommand,
                    sizeof(int)
                );
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(pCommand);
            }
        }

        public static uint PurgeSystemWorkingSets()
        {
            if (!EnableMemoryPrivileges())
                AppLogger.Log("WARN", "One or more requested memory privileges could not be enabled; NT status will determine the operation result.");

            int commandVal = (int)SystemMemoryListCommand.MemoryEmptyWorkingSets;
            IntPtr pCommand = Marshal.AllocHGlobal(sizeof(int));
            Marshal.WriteInt32(pCommand, commandVal);

            try
            {
                uint result = NtSetSystemInformation(
                    SystemMemoryListInformation,
                    pCommand,
                    sizeof(int)
                );
                return result;
            }
            finally
            {
                Marshal.FreeHGlobal(pCommand);
            }
        }

        public static bool DestroyIconHandle(IntPtr hIcon)
        {
            return DestroyIcon(hIcon);
        }

        public static int GetForegroundProcessId()
        {
            IntPtr hWnd = GetForegroundWindow();
            if (hWnd == IntPtr.Zero) return 0;
            uint processId;
            GetWindowThreadProcessId(hWnd, out processId);
            return (int)processId;
        }
    }
}
