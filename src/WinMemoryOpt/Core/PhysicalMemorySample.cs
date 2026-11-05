namespace WinMemoryOpt.Core
{
    public sealed class PhysicalMemorySample
    {
        public ulong TotalBytes { get; private set; }
        public ulong AvailableBytes { get; private set; }
        public double UsagePercent => (double)(TotalBytes - AvailableBytes) / TotalBytes * 100.0;
        public double AvailableMB => AvailableBytes / (1024.0 * 1024.0);
        public double TotalGB => TotalBytes / (1024.0 * 1024.0 * 1024.0);
        public double AvailableGB => AvailableBytes / (1024.0 * 1024.0 * 1024.0);

        private PhysicalMemorySample(ulong totalBytes, ulong availableBytes)
        { TotalBytes = totalBytes; AvailableBytes = availableBytes; }

        public static PhysicalMemorySample? FromBytes(ulong totalBytes, ulong availableBytes)
        {
            return totalBytes == 0 || availableBytes > totalBytes ? null : new PhysicalMemorySample(totalBytes, availableBytes);
        }
    }
}
