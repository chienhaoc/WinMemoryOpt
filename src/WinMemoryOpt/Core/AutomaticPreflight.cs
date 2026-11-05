using System;
using System.Threading;

namespace WinMemoryOpt.Core
{
    public static class AutomaticPreflight
    {
        // Revalidate immediately before mutation; a previous UI sample can be stale.
        public static string? BlockReason(double? ramUsage, double? availableMB, double? commitUsage,
            double threshold, double commitStop, CancellationToken cancellation)
        {
            if (cancellation.IsCancellationRequested) return "Cancelled";
            if (double.IsNaN(threshold) || double.IsInfinity(threshold) || threshold < 1 || threshold > 100 ||
                double.IsNaN(commitStop) || double.IsInfinity(commitStop) || commitStop < 50 || commitStop > 90)
                return "Invalid automatic policy thresholds";
            if (!ramUsage.HasValue || !availableMB.HasValue || !commitUsage.HasValue ||
                double.IsNaN(ramUsage.Value) || double.IsInfinity(ramUsage.Value) || ramUsage.Value < 0 || ramUsage.Value > 100 ||
                double.IsNaN(availableMB.Value) || double.IsInfinity(availableMB.Value) || availableMB.Value < 0 ||
                double.IsNaN(commitUsage.Value) || double.IsInfinity(commitUsage.Value) || commitUsage.Value < 0)
                return "Memory sample unavailable";
            if (commitUsage.Value >= commitStop) return "System commit pressure too high";
            if (ramUsage.Value < threshold) return "RAM pressure no longer meets the trigger";
            return null;
        }
    }
}
