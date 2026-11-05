using System;
using System.Threading;

namespace WinMemoryOpt.Core
{
    // Covers all application mutation entry points, including nested UI message loops.
    public static class OperationCoordinator
    {
        private static int _busy;
        public static IDisposable? TryAcquire()
        {
            return Interlocked.CompareExchange(ref _busy, 1, 0) == 0 ? new Lease() : null;
        }
        private sealed class Lease : IDisposable
        {
            private int _released;
            public void Dispose()
            {
                if (Interlocked.Exchange(ref _released, 1) == 0) Interlocked.Exchange(ref _busy, 0);
            }
        }
    }
}
