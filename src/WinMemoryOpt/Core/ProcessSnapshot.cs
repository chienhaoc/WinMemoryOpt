using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WinMemoryOpt.Core
{
    public static class ProcessSnapshot
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Entry
        {
            public uint Size, Usage, ProcessId;
            public UIntPtr DefaultHeapId;
            public uint ModuleId, Threads, ParentProcessId;
            public int BasePriority;
            public uint Flags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);

        public static bool MatchesForeground(int pid, string name, long startTicks)
        {
            try
            {
                if (MemoryHelper.GetForegroundProcessId() != pid) return false;
                using (var process = System.Diagnostics.Process.GetProcessById(pid))
                    return ProcessIdentity.Matches(pid, startTicks, process.Id, process.StartTime.ToUniversalTime().Ticks) &&
                        string.Equals(name, process.ProcessName, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        public static bool TryGetParents(out Dictionary<int, int> parents)
        {
            parents = new Dictionary<int, int>();
            IntPtr snapshot = CreateToolhelp32Snapshot(2, 0);
            if (snapshot == new IntPtr(-1)) return false;
            try
            {
                var entry = new Entry { Size = (uint)Marshal.SizeOf(typeof(Entry)), Executable = "" };
                if (!Process32FirstW(snapshot, ref entry)) return false;
                do
                {
                    if (entry.ProcessId <= int.MaxValue && entry.ParentProcessId <= int.MaxValue)
                        parents[(int)entry.ProcessId] = (int)entry.ParentProcessId;
                } while (Process32NextW(snapshot, ref entry));
                return Marshal.GetLastWin32Error() == 18; // ERROR_NO_MORE_FILES
            }
            finally { CloseHandle(snapshot); }
        }
    }
}
