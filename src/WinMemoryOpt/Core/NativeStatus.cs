using System;
namespace WinMemoryOpt.Core
{
    public static class NativeStatus
    {
        // NT_SUCCESS: success and informational statuses have a nonnegative signed value.
        public static bool IsSuccess(uint status) => unchecked((int)status) >= 0;
    }
}
