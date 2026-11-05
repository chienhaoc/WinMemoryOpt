using System;
using System.Collections.Generic;
using System.Threading;
namespace WinMemoryOpt.Core
{
    public static class FocusBatch
    {
        public static BatchOutcome Run<T>(IEnumerable<T> targets, CancellationToken cancellation, Func<T, TargetOutcome> apply)
        {
            var result = new BatchOutcome();
            foreach (var target in targets)
            {
                if (cancellation.IsCancellationRequested) { result.Cancelled = true; break; }
                TargetOutcome outcome;
                try { outcome = apply(target); }
                catch (Exception ex)
                {
                    result.ErrorType = ex.GetType().Name;
                    if (ex is System.ComponentModel.Win32Exception win32) result.NativeError = win32.NativeErrorCode;
                    outcome = TargetOutcome.Failed;
                }
                if (outcome == TargetOutcome.Succeeded) result.Succeeded++;
                else if (outcome == TargetOutcome.Skipped) result.Skipped++;
                else if (outcome == TargetOutcome.Blocked) { result.Blocked = true; break; }
                else { result.Failed++; break; }
            }
            if (cancellation.IsCancellationRequested) result.Cancelled = true;
            return result;
        }
    }
}
