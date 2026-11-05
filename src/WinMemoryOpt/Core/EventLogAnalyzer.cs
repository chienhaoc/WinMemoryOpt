using System;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;

namespace WinMemoryOpt.Core
{
    public sealed class AnalysisResult
    {
        public bool Success { get; set; }
        public int WarningsCount { get; set; }
        public string Error { get; set; } = "";
    }

    public static class EventLogAnalyzer
    {
        public static string BuildQuery(DateTime utcNow, int days)
        {
            if (utcNow.Kind != DateTimeKind.Utc || days < 1 || days > 365) throw new ArgumentOutOfRangeException(nameof(days));
            string since = utcNow.AddDays(-days).ToString("o", CultureInfo.InvariantCulture);
            string until = utcNow.ToString("o", CultureInfo.InvariantCulture);
            return $"*[System[Provider[@Name='Microsoft-Windows-Resource-Exhaustion-Detector'] and (EventID=2004) and TimeCreated[@SystemTime>='{since}' and @SystemTime<='{until}']]]";
        }

        // Count structured system metadata only; do not parse localized descriptions or log identities.
        public static AnalysisResult Analyze(int days = 7) => AnalyzeFrom(() => CountEvents(BuildQuery(DateTime.UtcNow, days)), true);

        public static AnalysisResult AnalyzeFrom(Func<int> countEvents, bool logErrors = false)
        {
            try
            {
                int count = countEvents();
                if (count < 0) throw new InvalidOperationException("Invalid event count.");
                return new AnalysisResult { Success = true, WarningsCount = count };
            }
            catch (Exception ex)
            {
                if (logErrors) AppLogger.Log("WARN", "Event log analysis failed: " + ex.Message);
                return new AnalysisResult { Success = false, Error = ex.Message };
            }
        }

        private static int CountEvents(string filter)
        {
            var query = new EventLogQuery("System", PathType.LogName, filter);
            using (var reader = new EventLogReader(query))
            {
                int count = 0;
                EventRecord record;
                while ((record = reader.ReadEvent()) != null)
                {
                    using (record) { checked { count++; } }
                }
                return count;
            }
        }
    }
}
