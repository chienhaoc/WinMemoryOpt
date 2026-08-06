using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace WinMemoryOpt.Core
{
    public class ProcessInfo
    {
        public string Name { get; set; } = "";
        public int Id { get; set; }
        public double WorkingSetMB { get; set; }
    }

    public class MemoryReleaseResult
    {
        public bool Success { get; set; }
        public double ReclaimedMB { get; set; }
        public string Details { get; set; } = "";
        public double UsageBefore { get; set; }
        public double UsageAfter { get; set; }
        public string? HeavyApps { get; set; }
    }

    public class DecisionResult
    {
        public bool Success { get; set; }
        public double ReclaimedMB { get; set; }
    }

    public class MemoryOptimizer
    {
        private int _warningsCount = 0;
        private readonly AppConfig _config;
        public int Threshold { get; set; }
        public string Mode { get; set; }

        public MemoryOptimizer(AppConfig config)
        {
            _config = config;
            Threshold = config.Threshold;
            Mode = config.Mode;
        }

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

        public static double GetCurrentMemoryUsagePercent()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats) && stats.ullTotalPhys > 0)
            {
                return Math.Round((double)(stats.ullTotalPhys - stats.ullAvailPhys) / stats.ullTotalPhys * 100.0, 2);
            }
            return 0;
        }

        public static (double FreeGB, double TotalGB) GetMemoryStats()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats))
            {
                return (
                    Math.Round(stats.ullAvailPhys / (1024.0 * 1024.0 * 1024.0), 2),
                    Math.Round(stats.ullTotalPhys / (1024.0 * 1024.0 * 1024.0), 2)
                );
            }
            return (0, 0);
        }

        public static (double FreeGB, double TotalGB) GetVirtualMemoryStats()
        {
            var stats = new MEMORYSTATUSEX();
            if (GlobalMemoryStatusEx(stats))
            {
                return (
                    Math.Round(stats.ullAvailPageFile / (1024.0 * 1024.0 * 1024.0), 2),
                    Math.Round(stats.ullTotalPageFile / (1024.0 * 1024.0 * 1024.0), 2)
                );
            }
            return (0, 0);
        }

        public static List<ProcessInfo> GetHeavyProcesses(int topCount = 3, long minWorkingSetMB = 500)
        {
            var result = new List<ProcessInfo>();
            var processes = Process.GetProcesses();
            foreach (var p in processes)
            {
                try
                {
                    double wsMB = p.WorkingSet64 / (1024.0 * 1024.0);
                    if (wsMB > minWorkingSetMB)
                    {
                        result.Add(new ProcessInfo
                        {
                            Name = p.ProcessName,
                            Id = p.Id,
                            WorkingSetMB = Math.Round(wsMB, 2)
                        });
                    }
                }
                catch
                {
                    // Ignore processes that have exited or are inaccessible
                }
                finally
                {
                    p.Dispose();
                }
            }

            return result.OrderByDescending(p => p.WorkingSetMB).Take(topCount).ToList();
        }

        public MemoryReleaseResult InvokeMemoryRelease(string? mode = null)
        {
            string execMode = mode ?? Mode;
            AppLogger.Log("INFO", $"Memory release triggered. Mode: {execMode}");
            
            var statsBefore = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(statsBefore);
            double memBeforeMB = statsBefore.ullAvailPhys / (1024.0 * 1024.0);
            double totalMemMB = statsBefore.ullTotalPhys / (1024.0 * 1024.0);

            var heavyProcs = GetHeavyProcesses(3, 500);
            string? heavyProcNames = null;
            if (heavyProcs.Count > 0)
            {
                heavyProcNames = string.Join(", ", heavyProcs.Select(p => $"{p.Name} ({p.WorkingSetMB} MB)"));
                AppLogger.Log("WARN", $"Active Response: Detected heavy applications running: {heavyProcNames}. Preparing aggressive trim.");
            }

            bool success = true;
            string details = "";

            try
            {
                switch (execMode)
                {
                    case "ProcessWorkingSet":
                        int count = MemoryHelper.PurgeWorkingSets();
                        details = $"Trimmed working sets of {count} processes.";
                        break;
                    case "SystemStandbyList":
                        uint status = MemoryHelper.PurgeStandbyList(false);
                        details = $"Purged standby list. status: 0x{status:X}";
                        break;
                    case "ModifiedPageList":
                        status = MemoryHelper.FlushModifiedPageList();
                        details = $"Flushed modified page list. status: 0x{status:X}";
                        break;
                    case "SystemWorkingSets":
                        status = MemoryHelper.PurgeSystemWorkingSets();
                        details = $"Purged system-wide working sets. status: 0x{status:X}";
                        break;
                    case "Auto":
                        int countAuto = MemoryHelper.PurgeWorkingSets();
                        uint statusStandby = MemoryHelper.PurgeStandbyList(false);
                        uint statusMod = MemoryHelper.FlushModifiedPageList();
                        details = $"Auto mode: Trimmed {countAuto} processes, Standby status: 0x{statusStandby:X}, Modified status: 0x{statusMod:X}";
                        break;
                    default:
                        AppLogger.Log("WARN", $"Unknown release mode: {execMode}. Defaulting to Auto.");
                        int countDef = MemoryHelper.PurgeWorkingSets();
                        details = $"Default mode: Trimmed {countDef} processes.";
                        break;
                }

                var statsAfter = new MEMORYSTATUSEX();
                GlobalMemoryStatusEx(statsAfter);
                double memAfterMB = statsAfter.ullAvailPhys / (1024.0 * 1024.0);
                double savedMB = Math.Round(memAfterMB - memBeforeMB, 2);
                
                double pctBefore = totalMemMB > 0 ? Math.Round(((totalMemMB - memBeforeMB) / totalMemMB) * 100, 1) : 0;
                double pctAfter = totalMemMB > 0 ? Math.Round(((totalMemMB - memAfterMB) / totalMemMB) * 100, 1) : 0;

                AppLogger.Log("SUCCESS", $"{details} Reclaimed: {savedMB} MB. Memory usage went from {pctBefore}% to {pctAfter}%.");
                
                return new MemoryReleaseResult
                {
                    Success = success,
                    ReclaimedMB = savedMB,
                    Details = details,
                    UsageBefore = pctBefore,
                    UsageAfter = pctAfter,
                    HeavyApps = heavyProcNames
                };
            }
            catch (Exception ex)
            {
                AppLogger.Log("ERROR", $"Failed to execute memory release: {ex.Message}");
                return new MemoryReleaseResult
                {
                    Success = false,
                    ReclaimedMB = 0,
                    Details = $"Error: {ex.Message}",
                    UsageBefore = 0,
                    UsageAfter = 0,
                    HeavyApps = null
                };
            }
        }

        public DecisionResult InvokeDecisionEngine()
        {
            var stats = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(stats);
            double totalMem = stats.ullTotalPhys;
            double freeMem = stats.ullAvailPhys;
            double currentUsagePercent = totalMem > 0 ? Math.Round(((totalMem - freeMem) / totalMem) * 100, 2) : 0;

            if (currentUsagePercent < 60)
            {
                AppLogger.Log("DEBUG", $"Logic -> Memory usage is below 60% ({currentUsagePercent}%). Healthy state, action aborted.");
                return new DecisionResult { Success = false, ReclaimedMB = 0 };
            }

            string defensePosture = "Standard";
            if (_warningsCount > 5) defensePosture = "Aggressive";
            else if (_warningsCount > 0) defensePosture = "Guarded";

            AppLogger.Log("INFO", $"Logic -> Triggered Optimization. Defense Posture: {defensePosture}. Current Usage: {currentUsagePercent}%");

            int fgPid = MemoryHelper.GetForegroundProcessId();
            string? fgProcName = null;
            if (fgPid > 0)
            {
                try
                {
                    using (var fgProc = Process.GetProcessById(fgPid))
                    {
                        fgProcName = fgProc.ProcessName;
                        AppLogger.Log("INFO", $"Action -> Protecting foreground app: {fgProcName} (PID: {fgPid})");
                    }
                }
                catch { }
            }

            var heavyProcs = GetHeavyProcesses(10, 200);
            var badApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "chrome", "msedge", "devenv", "Code", "Discord", "Teams" };

            foreach (var p in heavyProcs)
            {
                if (fgPid > 0 && p.Id == fgPid)
                {
                    AppLogger.Log("INFO", $"Action -> Skipped: {p.Name} (PID: {p.Id}) | Rule: Foreground App Protection");
                    continue;
                }

                if (badApps.Contains(p.Name))
                {
                    MemoryHelper.PurgeProcessWorkingSetById(p.Id);
                    AppLogger.Log("INFO", $"Action -> Suppressing: {p.Name} (PID: {p.Id}) | Rule: Matched BadAppsDB (Currently {p.WorkingSetMB} MB)");
                }
                else
                {
                    try
                    {
                        using (var proc = Process.GetProcessById(p.Id))
                        {
                            MemoryHelper.EmptyWorkingSet(proc.Handle);
                            AppLogger.Log("INFO", $"Action -> Micro-optimizing: {p.Name} (PID: {p.Id}) | Rule: WorkingSet > 200MB (Currently {p.WorkingSetMB} MB)");
                        }
                    }
                    catch { }
                }
            }

            uint statusStandby = MemoryHelper.PurgeStandbyList(false);
            AppLogger.Log("INFO", $"Action -> Purging OS Cache | Rule: Defense Posture Sweep. Standby status: 0x{statusStandby:X}");

            var statsAfter = new MEMORYSTATUSEX();
            GlobalMemoryStatusEx(statsAfter);
            double savedMB = Math.Round((statsAfter.ullAvailPhys - freeMem) / (1024.0 * 1024.0), 2);
            
            AppLogger.Log("SUCCESS", $"Decision Engine completed. Reclaimed: {savedMB} MB.");

            return new DecisionResult
            {
                Success = true,
                ReclaimedMB = savedMB
            };
        }

        public static bool IsStartOnBoot()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
                return key?.GetValue("WinMemoryOpt") != null;
            }
            catch
            {
                return false;
            }
        }

        public static bool SetStartOnBoot(bool enable)
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
                if (key == null) return false;

                if (enable)
                {
                    string path;
                    using (var curr = Process.GetCurrentProcess()) { path = curr.MainModule?.FileName ?? ""; }
                    key.SetValue("WinMemoryOpt", $"\"{path}\"");
                }
                else
                {
                    key.DeleteValue("WinMemoryOpt", false);
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        public void IncrementWarnings()
        {
            _warningsCount++;
        }
    }
}
