using System;
using System.Runtime.InteropServices;

namespace WinMemoryOpt.Core
{
    public sealed class CommitSample
    {
        public double CommittedMB { get; set; }
        public double LimitMB { get; set; }
        public double UsagePercent { get; set; }
        public bool IsValid() => !double.IsNaN(CommittedMB) && !double.IsInfinity(CommittedMB) && CommittedMB >= 0 &&
            !double.IsNaN(LimitMB) && !double.IsInfinity(LimitMB) && LimitMB > 0 &&
            !double.IsNaN(UsagePercent) && !double.IsInfinity(UsagePercent) && UsagePercent >= 0 &&
            Math.Abs(UsagePercent - (CommittedMB / LimitMB * 100.0)) <= Math.Max(1e-9, UsagePercent * 1e-12);
    }

    public static class CommitMetrics
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct PerformanceInformation
        {
            public uint Size;
            public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable;
            public UIntPtr SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
            public uint HandleCount, ProcessCount, ThreadCount;
        }
        [DllImport("psapi.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetPerformanceInfo(ref PerformanceInformation info, uint size);

        public static CommitSample? TryRead()
        {
            uint size = (uint)Marshal.SizeOf(typeof(PerformanceInformation));
            var info = new PerformanceInformation { Size = size };
            if (!GetPerformanceInfo(ref info, size)) return null;
            return FromPages(info.CommitTotal.ToUInt64(), info.CommitLimit.ToUInt64(), info.PageSize.ToUInt64());
        }

        public static CommitSample? FromPages(ulong committed, ulong limit, ulong pageSize)
        {
            if (limit == 0 || pageSize == 0) return null;
            // Convert before multiplication to avoid integer overflow. A total above the
            // current limit is a valid pressure signal, not a reason to clamp to 100%.
            double pageMB = pageSize / (1024.0 * 1024.0);
            var sample = new CommitSample { CommittedMB = committed * pageMB, LimitMB = limit * pageMB, UsagePercent = (double)committed / limit * 100.0 };
            return sample.IsValid() ? sample : null;
        }
    }
}
