using System;
using System.Threading;

namespace WinMemoryOpt.Core
{
    public static class WorkingSetAttempt
    {
        public static bool Run(Func<bool> primary, Func<bool> fallback, CancellationToken cancellation, Func<bool>? preflight = null)
            => RunDetailed(primary, fallback, cancellation, preflight) == TargetOutcome.Succeeded;

        public static TargetOutcome RunDetailed(Func<bool> primary, Func<bool> fallback, CancellationToken cancellation, Func<bool>? preflight = null)
        {
            if (cancellation.IsCancellationRequested || (preflight != null && !preflight()) || cancellation.IsCancellationRequested) return TargetOutcome.Blocked;
            if (primary()) return TargetOutcome.Succeeded;
            if (cancellation.IsCancellationRequested || (preflight != null && !preflight()) || cancellation.IsCancellationRequested) return TargetOutcome.Failed;
            return fallback() ? TargetOutcome.Succeeded : TargetOutcome.Failed;
        }
    }
}
