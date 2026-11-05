using System.Threading;

namespace WinMemoryOpt.Core
{
    public sealed class ManualBatchResult
    {
        public int Succeeded { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
        public string Reason { get; set; } = "";
    }

    public interface IManualOperationBackend
    {
        ManualBatchResult TrimWorkingSets(CancellationToken cancellationToken);
        uint PurgeStandbyList();
        uint FlushModifiedPageList();
        uint PurgeSystemWorkingSets();
    }

    public sealed class WindowsManualOperationBackend : IManualOperationBackend
    {
        public ManualBatchResult TrimWorkingSets(CancellationToken cancellationToken)
        {
            var batch = MemoryHelper.PurgeWorkingSets(cancellationToken);
            return new ManualBatchResult { Succeeded = batch.Succeeded, Failed = batch.Failed, Skipped = batch.Skipped, Reason = batch.Reason };
        }
        public uint PurgeStandbyList() => MemoryHelper.PurgeStandbyList(false);
        public uint FlushModifiedPageList() => MemoryHelper.FlushModifiedPageList();
        public uint PurgeSystemWorkingSets() => MemoryHelper.PurgeSystemWorkingSets();
    }
}
