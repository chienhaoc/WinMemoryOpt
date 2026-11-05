using System;
namespace WinMemoryOpt.Core
{
    public enum ApiOutcome { NotExecuted, Success, PartialSuccess, Failure }
    public static class OperationResultClassifier
    {
        public static ApiOutcome FromBatch(int succeeded, int failed, bool incomplete)
        {
            if (succeeded < 0 || failed < 0) throw new ArgumentOutOfRangeException();
            if (succeeded > 0) return failed > 0 || incomplete ? ApiOutcome.PartialSuccess : ApiOutcome.Success;
            return failed > 0 ? ApiOutcome.Failure : ApiOutcome.NotExecuted;
        }
        public static double? AvailableChange(double? before, double? after)
        {
            if (!before.HasValue || !after.HasValue || double.IsNaN(before.Value) || double.IsNaN(after.Value) ||
                double.IsInfinity(before.Value) || double.IsInfinity(after.Value) || before.Value < 0 || after.Value < 0) return null;
            return after.Value - before.Value;
        }
    }
}
