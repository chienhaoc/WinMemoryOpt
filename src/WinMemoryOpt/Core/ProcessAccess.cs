using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace WinMemoryOpt.Core
{
    public static class ProcessAccess
    {
        private const uint ProcessSetQuota = 0x0100;
        private const uint ProcessSetInformation = 0x0200;
        private const uint ProcessQueryLimitedInformation = 0x1000;
        [StructLayout(LayoutKind.Sequential)]
        private struct FileTime { public uint Low, High; }
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inheritHandle, int processId);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(SafeProcessHandle process, out FileTime creation, out FileTime exit, out FileTime kernel, out FileTime user);

        // Identity is checked on the exact handle used for mutation, avoiding PID reuse between opens.
        public static SafeProcessHandle OpenWorkingSetTarget(int pid, long expectedStartTicks) =>
            OpenVerified(pid, expectedStartTicks, ProcessSetQuota | ProcessQueryLimitedInformation);

        public static SafeProcessHandle OpenFocusTarget(int pid, long expectedStartTicks, bool includeWorkingSet) =>
            OpenVerified(pid, expectedStartTicks, ProcessSetInformation | ProcessQueryLimitedInformation | (includeWorkingSet ? ProcessSetQuota : 0));

        private static SafeProcessHandle OpenVerified(int pid, long expectedStartTicks, uint access)
        {
            var handle = OpenProcess(access, false, pid);
            if (handle.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new Win32Exception(error);
            }
            try
            {
                if (!GetProcessTimes(handle, out var creation, out _, out _, out _))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                long filetime = unchecked((long)(((ulong)creation.High << 32) | creation.Low));
                long actualTicks = DateTime.FromFileTimeUtc(filetime).Ticks;
                if (!ProcessIdentity.Matches(pid, expectedStartTicks, pid, actualTicks))
                    throw new InvalidOperationException("Process identity changed.");
                return handle;
            }
            catch { handle.Dispose(); throw; }
        }
    }
}
