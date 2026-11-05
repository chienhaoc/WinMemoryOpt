using System;
using System.Collections.Generic;
using System.Threading;

namespace WinMemoryOpt.Core
{
    public enum TargetOutcome { Skipped, Succeeded, Failed, Blocked, PressureRelieved }
    public sealed class BatchOutcome
    {
        public int Succeeded { get; internal set; }
        public int Skipped { get; internal set; }
        public int Failed { get; internal set; }
        public bool Cancelled { get; internal set; }
        public bool Blocked { get; internal set; }
        public string ErrorType { get; internal set; } = "";
        public int? NativeError { get; internal set; }
        public OperationOutcome ToOperationOutcome() =>
            Failed > 0 || ((Cancelled || Blocked) && Succeeded > 0) ? OperationOutcome.Failure :
            Succeeded > 0 && !Cancelled && !Blocked ? OperationOutcome.Success : OperationOutcome.NotExecuted;
    }
    public static class AutomaticBatch
    {
        public static BatchOutcome Run<T>(IEnumerable<T> targets, int maxTargets, CancellationToken cancellation, Func<T, TargetOutcome> execute)
        {
            if (maxTargets < 1) throw new ArgumentOutOfRangeException(nameof(maxTargets));
            var result = new BatchOutcome();
            int visited = 0;
            int inspected = 0;
            foreach (var target in targets)
            {
                if (visited >= maxTargets) break;
                if (inspected++ >= Math.Max(20, maxTargets)) break;
                if (cancellation.IsCancellationRequested) { result.Cancelled = true; break; }
                TargetOutcome outcome;
                try { outcome = execute(target); }
                catch (Exception ex)
                {
                    result.ErrorType = ex.GetType().Name;
                    if (ex is System.ComponentModel.Win32Exception win32) result.NativeError = win32.NativeErrorCode;
                    outcome = TargetOutcome.Failed;
                }
                if (outcome == TargetOutcome.Skipped) result.Skipped++;
                else if (outcome == TargetOutcome.Succeeded) { visited++; result.Succeeded++; }
                else if (outcome == TargetOutcome.PressureRelieved) break;
                else if (outcome == TargetOutcome.Blocked) { result.Blocked = true; break; }
                else { result.Failed++; break; }
            }
            if (cancellation.IsCancellationRequested) result.Cancelled = true;
            return result;
        }
    }
}
