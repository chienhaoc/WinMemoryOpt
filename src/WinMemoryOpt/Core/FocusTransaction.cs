using System;
namespace WinMemoryOpt.Core
{
    public enum FocusTransactionResult { Applied, JournalFailed, ApplyFailedRestored, ApplyFailedPending, Aborted, AbortedPending }
    public static class FocusTransaction
    {
        public static TargetOutcome Classify(FocusTransactionResult result) =>
            result == FocusTransactionResult.Applied ? TargetOutcome.Succeeded :
            result == FocusTransactionResult.Aborted ? TargetOutcome.Blocked : TargetOutcome.Failed;

        public static FocusTransactionResult Run(Func<bool> record, Func<bool> applyPower, Action applyPriority, Func<bool> rollback,
            System.Threading.CancellationToken cancellation = default, Func<bool>? preflight = null, Func<bool>? discardUnchanged = null)
        {
            if (cancellation.IsCancellationRequested) return FocusTransactionResult.Aborted;
            try { if (!record()) return FocusTransactionResult.JournalFailed; }
            catch { return FocusTransactionResult.JournalFailed; }
            bool applied;
            bool mutationAttempted = false;
            try
            {
                bool Allowed() => !cancellation.IsCancellationRequested && (preflight == null || preflight()) && !cancellation.IsCancellationRequested;
                applied = false;
                if (Allowed()) { mutationAttempted = true; applied = applyPower(); }
                if (applied && Allowed()) { applyPriority(); applied = Allowed(); }
                else applied = false;
            }
            catch { applied = false; }
            if (applied) return FocusTransactionResult.Applied;
            if (!mutationAttempted && discardUnchanged != null)
            {
                try { return discardUnchanged() ? FocusTransactionResult.Aborted : FocusTransactionResult.AbortedPending; }
                catch { return FocusTransactionResult.AbortedPending; }
            }
            try { return rollback() ? FocusTransactionResult.ApplyFailedRestored : FocusTransactionResult.ApplyFailedPending; }
            catch { return FocusTransactionResult.ApplyFailedPending; }
        }
    }
}
