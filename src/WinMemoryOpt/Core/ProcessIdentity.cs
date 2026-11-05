using System;
namespace WinMemoryOpt.Core
{
    public static class ProcessIdentity
    {
        public static bool Matches(int expectedPid, long expectedStartUtcTicks, int actualPid, long actualStartUtcTicks)
        {
            return expectedPid > 0 && expectedStartUtcTicks > 0 && expectedPid == actualPid && expectedStartUtcTicks == actualStartUtcTicks;
        }
    }
}
