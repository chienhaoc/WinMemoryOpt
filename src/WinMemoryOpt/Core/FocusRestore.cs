using System;
namespace WinMemoryOpt.Core
{
    public static class FocusRestore
    {
        // Both independent restorations are attempted even if one throws. The journal
        // entry is retired only when both succeed and its removal is durable.
        public static bool Run(Func<bool> restorePower, Func<bool> restorePriority, Func<bool> removeJournalEntry)
        {
            bool power = false, priority = false;
            try { power = restorePower(); } catch { }
            try { priority = restorePriority(); } catch { }
            if (!power || !priority) return false;
            try { return removeJournalEntry(); } catch { return false; }
        }
    }
}
