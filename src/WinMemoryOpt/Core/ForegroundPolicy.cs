using System;
using System.Collections.Generic;

namespace WinMemoryOpt.Core
{
    public static class ForegroundPolicy
    {
        public static TargetOutcome Refresh(Func<TargetOutcome> assess)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                TargetOutcome result = assess();
                if (result != TargetOutcome.Blocked) return result;
            }
            return TargetOutcome.Blocked;
        }
        public static HashSet<int> ProtectedPids(int foreground, IDictionary<int, int> parents)
        {
            if (foreground <= 0 || !parents.ContainsKey(foreground)) throw new ArgumentException("Foreground missing from process snapshot");
            var result = new HashSet<int> { foreground };
            int parent = foreground;
            while (parents.TryGetValue(parent, out int next) && next > 0 && parents.ContainsKey(next) && result.Add(next)) parent = next;
            // Descendants of foreground are protected; siblings of its ancestors are not assumed related.
            bool changed;
            var descendants = new HashSet<int> { foreground };
            do
            {
                changed = false;
                foreach (var pair in parents)
                    if (pair.Key > 0 && descendants.Contains(pair.Value) && descendants.Add(pair.Key)) changed = true;
            } while (changed);
            result.UnionWith(descendants);
            return result;
        }
        public static TargetOutcome Assess(int foreground, string? foregroundName, int target, string? targetName,
            IDictionary<int, int>? parents, bool foregroundStable, bool targetProtected)
        {
            if (!foregroundStable || IsAmbiguousHost(foregroundName) || parents == null || !parents.ContainsKey(foreground) || !parents.ContainsKey(target)) return TargetOutcome.Blocked;
            return targetProtected || SameImage(foregroundName, targetName) || ProtectedPids(foreground, parents).Contains(target)
                ? TargetOutcome.Skipped : TargetOutcome.Succeeded;
        }
        public static bool SameImage(string? foregroundName, string? targetName) =>
            string.IsNullOrEmpty(foregroundName) || string.IsNullOrEmpty(targetName) ||
            string.Equals(foregroundName, targetName, StringComparison.OrdinalIgnoreCase);
        public static bool IsAmbiguousHost(string? name) => string.IsNullOrEmpty(name) ||
            string.Equals(name, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase);
    }
}
