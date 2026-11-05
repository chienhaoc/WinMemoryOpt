using System;
namespace WinMemoryOpt.Core
{
    public static class AutomaticActionGuard
    {
        // Persistence must precede acquisition and any native operation.
        public static IDisposable? TryBegin(Func<bool> persist, Func<IDisposable?> acquire, Action busy)
        {
            if (!persist()) return null;
            IDisposable? lease = acquire();
            if (lease == null) busy();
            return lease;
        }
    }
}
