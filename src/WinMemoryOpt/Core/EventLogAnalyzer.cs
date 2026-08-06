using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WinMemoryOpt.Core
{
    public class HeavyAppInfo
    {
        public string AppName { get; set; } = "";
        public double TotalMB { get; set; }
    }

    public class AnalysisResult
    {
        public int RecommendedThreshold { get; set; }
        public int WarningsCount { get; set; }
        public double TotalMemoryGB { get; set; }
        public double CurrentUsagePercent { get; set; }
        public List<HeavyAppInfo> HeavyApps { get; set; } = new();
    }

    public class EventLogAnalyzer
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private class MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
            
            public MEMORYSTATUSEX()
            {
                dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            }
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MEMORYSTATUSEX lpBuffer);

        public static AnalysisResult Analyze(int days = 7, int defaultThreshold = 80)
        {
            AppLogger.Log("INFO", "Starting Windows Event Log analysis...");

            var heavyAppsDict = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            int warningsCount = 0;
            int threshold = defaultThreshold;

            try
            {
                DateTime startTime = DateTime.Now.AddDays(-days);
                string query = $"*[System[Provider[@Name='Microsoft-Windows-Resource-Exhaustion-Detector'] and (EventID=2004) and TimeCreated[@SystemTime>='{startTime:o}']]]";
                
                var eventQuery = new EventLogQuery("System", PathType.LogName, query);
                using var reader = new EventLogReader(eventQuery);
                
                EventRecord record;
                while ((record = reader.ReadEvent()) != null)
                {
                    warningsCount++;
                    string message = record.FormatDescription();
                    if (message != null)
                    {
                        var regex = new Regex(@"(?i)([a-zA-Z0-9_\-\.]+)\s*\(\d+\)\s*(?:consumed|消耗了)\s*(\d+)\s*(?:bytes|位元組)");
                        var matches = regex.Matches(message);
                        foreach (Match match in matches)
                        {
                            if (match.Success)
                            {
                                string appName = match.Groups[1].Value;
                                if (double.TryParse(match.Groups[2].Value, out double bytes))
                                {
                                    if (heavyAppsDict.ContainsKey(appName))
                                    {
                                        heavyAppsDict[appName] += bytes;
                                    }
                                    else
                                    {
                                        heavyAppsDict[appName] = bytes;
                                    }
                                }
                            }
                        }
                    }
                }

                if (warningsCount > 0)
                {
                    AppLogger.Log("INFO", $"Found {warningsCount} low-memory warnings in the last {days} days.");
                }
                else
                {
                    AppLogger.Log("INFO", $"No Windows Resource-Exhaustion-Detector warnings found in the last {days} days.");
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("WARN", $"Could not read Windows Event Logs (might require Administrator privileges). Using default threshold logic. Error: {ex.Message}");
            }

            var stats = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(stats);
            double totalMemoryGB = Math.Round(stats.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 2);
            double freeMemoryGB = Math.Round(stats.ullAvailPhys / (1024.0 * 1024.0 * 1024.0), 2);
            double currentUsagePercent = Math.Round(((double)(stats.ullTotalPhys - stats.ullAvailPhys) / stats.ullTotalPhys) * 100.0, 2);

            AppLogger.Log("INFO", $"Current physical memory usage: {currentUsagePercent}% ({freeMemoryGB} GB free of {totalMemoryGB} GB total)");

            if (warningsCount > 5)
            {
                threshold = 75;
                AppLogger.Log("INFO", $"High frequency of low-memory warnings. Recommending aggressive threshold: {threshold}%");
            }
            else if (warningsCount > 0)
            {
                threshold = 80;
                AppLogger.Log("INFO", $"Low-memory warnings detected. Recommending threshold: {threshold}%");
            }
            else
            {
                threshold = defaultThreshold;
                AppLogger.Log("INFO", $"System appears stable. Recommending default threshold: {threshold}%");
            }

            var heavyAppsList = heavyAppsDict
                .OrderByDescending(kvp => kvp.Value)
                .Take(5)
                .Select(kvp => new HeavyAppInfo
                {
                    AppName = kvp.Key,
                    TotalMB = Math.Round(kvp.Value / (1024.0 * 1024.0), 2)
                })
                .ToList();

            return new AnalysisResult
            {
                RecommendedThreshold = threshold,
                WarningsCount = warningsCount,
                TotalMemoryGB = totalMemoryGB,
                CurrentUsagePercent = currentUsagePercent,
                HeavyApps = heavyAppsList
            };
        }
    }
}
