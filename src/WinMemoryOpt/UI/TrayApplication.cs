using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Globalization;
using System.Windows.Forms;
using WinMemoryOpt.Core;
using WinMemoryOpt.Resources;
using System.Diagnostics;

namespace WinMemoryOpt.UI
{
    public class TrayApplicationContext : ApplicationContext
    {
        private NotifyIcon _notifyIcon;
        private ContextMenuStrip _contextMenu;
        private Timer _uiTimer;
        private Timer? _focusTimer;
        private MemoryOptimizer _optimizer;
        private AppConfig _config;
        private int _triggerCount;
        private bool _monitoringActive;
        private bool _focusModeActive;
        private List<int> _suppressedPids;
        private DateTime? _lastTriggerTime;
        private DateTime _nextAutomaticAction = DateTime.MinValue;
        private IntPtr _lastIconHandle = IntPtr.Zero;

        private ToolStripMenuItem _monitorItem = null!;
        private ToolStripMenuItem _bootItem = null!;
        private ToolStripMenuItem _focusItem = null!;

        public TrayApplicationContext(AppConfig config)
        {
            _config = config;
            _optimizer = new MemoryOptimizer(_config);
            _triggerCount = 0;
            _monitoringActive = true;
            _focusModeActive = false;
            _suppressedPids = new List<int>();

            if (CultureInfo.CurrentUICulture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            {
                CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            }
            else if (CultureInfo.CurrentCulture.Name.StartsWith("zh-", StringComparison.OrdinalIgnoreCase))
            {
                CultureInfo.CurrentUICulture = new CultureInfo("zh-TW");
            }
            else
            {
                CultureInfo.CurrentUICulture = new CultureInfo("en-US");
            }

            AppLogger.Log("INFO", string.Format(GetString("LogStart"), _optimizer.Threshold, _optimizer.Mode));

            _notifyIcon = new NotifyIcon();
            
            _contextMenu = new ContextMenuStrip();
            BuildContextMenu();
            _notifyIcon.ContextMenuStrip = _contextMenu;
            _notifyIcon.DoubleClick += NotifyIcon_DoubleClick;

            // Generate the first dynamic icon immediately to guarantee a valid HICON exists
            UpdateDynamicIcon(0); 
            _notifyIcon.Visible = true;

            _uiTimer = new Timer();
            _uiTimer.Interval = _config.PollIntervalSeconds * 1000;
            _uiTimer.Tick += UiTimer_Tick;

            UpdateTooltip();
            _uiTimer.Start();
        }

        private string GetString(string key)
        {
            return Strings.ResourceManager.GetString(key) ?? key;
        }

        private void BuildContextMenu()
        {
            ToolStripMenuItem infoItem = new ToolStripMenuItem(GetString("MenuTitle")) { Enabled = false };
            _contextMenu.Items.Add(infoItem);
            _contextMenu.Items.Add(new ToolStripSeparator());

            _monitorItem = new ToolStripMenuItem(GetString("MenuAutoMonitor"));
            _monitorItem.Checked = _monitoringActive;
            _monitorItem.Click += (s, e) => {
                _monitoringActive = !_monitoringActive;
                _monitorItem.Checked = _monitoringActive;
                if (_monitoringActive)
                {
                    AppLogger.Log("INFO", GetString("LogWmiResume"));
                    MessageBox.Show(new Form { TopMost = true }, GetString("BalloonMonitorEnabledText"), GetString("BalloonMonitorEnabled"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    AppLogger.Log("INFO", GetString("LogWmiPause"));
                    MessageBox.Show(new Form { TopMost = true }, GetString("BalloonMonitorDisabledText"), GetString("BalloonMonitorDisabled"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                UpdateTooltip();
            };
            _contextMenu.Items.Add(_monitorItem);

            _bootItem = new ToolStripMenuItem(GetString("MenuStartOnBoot"));
            _bootItem.Checked = MemoryOptimizer.IsStartOnBoot();
            _bootItem.Click += (s, e) => {
                bool targetState = !_bootItem.Checked;
                bool actionSuccess = MemoryOptimizer.SetStartOnBoot(targetState);
                
                // 重新查詢真實狀態，確保勾勾與系統狀態一致
                bool actualState = MemoryOptimizer.IsStartOnBoot();
                _bootItem.Checked = actualState;

                if (actionSuccess && actualState == targetState)
                {
                    MessageBox.Show(new Form { TopMost = true }, GetString(targetState ? "BalloonBootEnabledText" : "BalloonBootDisabledText"), GetString("BalloonBootEnabled"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(new Form { TopMost = true }, GetString("BalloonBootDisabledText"), GetString("BalloonBootDisabled"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            _contextMenu.Items.Add(_bootItem);

            ToolStripMenuItem settingsItem = new ToolStripMenuItem(GetString("MenuSettings"));
            settingsItem.Click += (s, e) => {
                using (SettingsForm settingsForm = new SettingsForm(_optimizer.Threshold, _optimizer.Mode))
                {
                    if (settingsForm.ShowDialog() == DialogResult.OK)
                    {
                        _optimizer.Threshold = settingsForm.SelectedThreshold;
                        _optimizer.Mode = settingsForm.SelectedMode;
                        _config.Threshold = _optimizer.Threshold;
                        _config.Mode = _optimizer.Mode;
                        _config.Save();

                        AppLogger.Log("INFO", $"Configuration updated via UI. Threshold: {_optimizer.Threshold}%, Mode: {_optimizer.Mode}");
                        _notifyIcon.ShowBalloonTip(3000, GetString("SettingsTitle"), string.Format(GetString("BalloonReinitText"), _optimizer.Threshold, 0), ToolTipIcon.Info);
                        UpdateTooltip();
                    }
                }
            };
            _contextMenu.Items.Add(settingsItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem reinitItem = new ToolStripMenuItem(GetString("MenuReinit"));
            reinitItem.Click += (s, e) => {
                AppLogger.Log("INFO", "User clicked Reinitialize.");
                AnalysisResult analysis = EventLogAnalyzer.Analyze(_config.EventLogDays, _config.Threshold);
                _optimizer.Threshold = analysis.RecommendedThreshold;
                _config.Threshold = _optimizer.Threshold;
                _config.Save();

                AppLogger.Log("INFO", $"Reinitialized. New Threshold set to: {_optimizer.Threshold}%");
                MessageBox.Show(new Form { TopMost = true }, string.Format(GetString("BalloonReinitText"), _optimizer.Threshold, analysis.WarningsCount), GetString("BalloonReinitTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                UpdateTooltip();
            };
            _contextMenu.Items.Add(reinitItem);

            ToolStripMenuItem trimItem = new ToolStripMenuItem(GetString("MenuTrim"));
            trimItem.Click += (s, e) => {
                using (ProcessTrimmerForm trimmerForm = new ProcessTrimmerForm())
                {
                    trimmerForm.ShowDialog();
                }
            };
            _contextMenu.Items.Add(trimItem);

            _focusItem = new ToolStripMenuItem(GetString("MenuFocusMode"));
            _focusItem.Click += (s, e) => {
                ToggleFocusMode();
            };
            _contextMenu.Items.Add(_focusItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem releaseItem = new ToolStripMenuItem(GetString("MenuManual"));
            releaseItem.Click += (s, e) => {
                MemoryReleaseResult res = _optimizer.InvokeMemoryRelease(_optimizer.Mode);
                if (res.Success)
                {
                    _triggerCount++;
                    MessageBox.Show(new Form { TopMost = true }, string.Format(GetString("BalloonReleaseText"), res.ReclaimedMB, res.UsageBefore, res.UsageAfter), GetString("BalloonReleaseTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(new Form { TopMost = true }, string.Format(GetString("BalloonReleaseFailText"), res.Details), GetString("BalloonReleaseFail"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                UpdateTooltip();
            };
            _contextMenu.Items.Add(releaseItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem logItem = new ToolStripMenuItem(GetString("MenuLogs"));
            logItem.Click += (s, e) => {
                if (System.IO.File.Exists(AppLogger.LogPath))
                {
                    Process.Start("notepad.exe", AppLogger.LogPath);
                }
            };
            _contextMenu.Items.Add(logItem);

            ToolStripMenuItem configItem = new ToolStripMenuItem(GetString("MenuConfig"));
            configItem.Click += (s, e) => {
                if (System.IO.File.Exists(AppConfig.ConfigPath))
                {
                    Process.Start("notepad.exe", AppConfig.ConfigPath);
                }
            };
            _contextMenu.Items.Add(configItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem exitItem = new ToolStripMenuItem(GetString("MenuExit"));
            exitItem.Click += (s, e) => {
                AppLogger.Log("INFO", GetString("LogExit"));
                _uiTimer.Stop();
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                }
                ExitThread();
            };
            _contextMenu.Items.Add(exitItem);
        }

        private void ToggleFocusMode()
        {
            if (_focusModeActive)
            {
                int restoredCount = 0;
                foreach (int targetPid in _suppressedPids)
                {
                    if (MemoryHelper.SetEfficiencyMode(targetPid, false))
                    {
                        restoredCount++;
                    }
                }
                _suppressedPids.Clear();
                _focusModeActive = false;
                _focusItem.Text = GetString("MenuFocusMode");
                AppLogger.Log("INFO", $"Focus Mode Disabled. Restored {restoredCount} apps.");
                
                string msg = string.Format(GetString("FocusDisabledText"), restoredCount);
                MessageBox.Show(new Form { TopMost = true }, msg, GetString("FocusDisabled"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            else
            {
                AppLogger.Log("INFO", "Focus Mode countdown started.");

                DialogResult dr = MessageBox.Show(
                    new Form { TopMost = true },
                    GetString("FocusStartingText") + "\n\n" + (CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "點擊「確定」開始 5 秒倒數並切換視窗。" : "Click OK to start 5s countdown."), 
                    GetString("FocusStarting"), 
                    MessageBoxButtons.OKCancel, 
                    MessageBoxIcon.Information);

                if (dr != DialogResult.OK) return;

                _focusTimer = new Timer { Interval = 5000 };
                _focusTimer.Tick += (fs, fe) =>
                {
                    if (fs is Timer t)
                    {
                        t.Stop();
                        t.Dispose();
                    }
                    if (_focusTimer == fs) _focusTimer = null;

                    int fgPid = MemoryHelper.GetForegroundProcessId();
                    string fgProcessName = "Unknown";
                    try 
                    {
                        using (var p = Process.GetProcessById(fgPid))
                        {
                            fgProcessName = p.ProcessName;
                        }
                    } 
                    catch { }

                    List<ProcessInfo> heavyApps = MemoryOptimizer.GetHeavyProcesses(10, 150);
                    int suppressedCount = 0;
                    _suppressedPids.Clear();
                    int currentPid;
                    using (var curr = Process.GetCurrentProcess()) { currentPid = curr.Id; }

                    foreach (ProcessInfo app in heavyApps)
                    {
                        if (app.Id != fgPid && app.Id != currentPid)
                        {
                            MemoryHelper.PurgeProcessWorkingSetById(app.Id);
                            if (MemoryHelper.SetEfficiencyMode(app.Id, true))
                            {
                                _suppressedPids.Add(app.Id);
                                suppressedCount++;
                            }
                        }
                    }

                    _focusModeActive = true;
                    _focusItem.Text = GetString("MenuFocusModeOff");
                    AppLogger.Log("INFO", $"Focus Mode Activated! Suppressed {suppressedCount} apps. Protected Foreground PID: {fgPid} ({fgProcessName})");
                    
                    string activeMsg = string.Format(GetString("FocusEnabledText"), suppressedCount);
                    activeMsg += $"\n\nForeground App: {fgProcessName} (PID: {fgPid})";
                    MessageBox.Show(new Form { TopMost = true }, activeMsg, GetString("FocusEnabled"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                };
                _focusTimer.Start();
            }
        }

        private void NotifyIcon_DoubleClick(object sender, EventArgs e)
        {
            var stats = MemoryOptimizer.GetMemoryStats();
            var vmStats = MemoryOptimizer.GetVirtualMemoryStats();
            double currentUsage = MemoryOptimizer.GetCurrentMemoryUsagePercent();
            double vmUsage = vmStats.TotalGB > 0 ? Math.Round(((vmStats.TotalGB - vmStats.FreeGB) / vmStats.TotalGB) * 100, 1) : 0;

            string statusStr = _monitoringActive ? GetString("StateActive") : GetString("StatePaused");
            string msg = string.Format(GetString("StatsText"),
                _optimizer.Threshold, currentUsage, stats.FreeGB, stats.TotalGB,
                vmUsage, vmStats.FreeGB, vmStats.TotalGB,
                _triggerCount, _optimizer.Mode, statusStr);

            MessageBox.Show(new Form { TopMost = true }, msg, GetString("StatsTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void UiTimer_Tick(object sender, EventArgs e)
        {
            UpdateTooltip();

            if (_monitoringActive)
            {
                DateTime now = DateTime.Now;
                if (now >= _nextAutomaticAction && (!_lastTriggerTime.HasValue || (now - _lastTriggerTime.Value).TotalSeconds >= 30))
                {
                    double currentUsagePercent = MemoryOptimizer.GetCurrentMemoryUsagePercent();
                    if (currentUsagePercent >= _optimizer.Threshold)
                    {
                        _lastTriggerTime = now;
                        DecisionResult res = _optimizer.InvokeDecisionEngine();
                        _nextAutomaticAction = now.Add(res.Success ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(5));
                        if (res.Success)
                        {
                            _triggerCount++;
                            // Silent auto release without balloon tip to prevent focus stealing or annoyance
                            AppLogger.Log("INFO", string.Format(GetString("BalloonWmiText"), _optimizer.Threshold, res.ReclaimedMB));
                        }
                    }
                }
            }
        }

        private void UpdateTooltip()
        {
            double currentUsage = MemoryOptimizer.GetCurrentMemoryUsagePercent();
            var vmStats = MemoryOptimizer.GetVirtualMemoryStats();
            double vmUsage = vmStats.TotalGB > 0 ? Math.Round(((vmStats.TotalGB - vmStats.FreeGB) / vmStats.TotalGB) * 100, 1) : 0;

            string text;
            if (!_monitoringActive)
            {
                text = string.Format(GetString("TooltipPaused"), currentUsage, vmUsage);
            }
            else
            {
                text = string.Format(GetString("TooltipUsage"), currentUsage, vmUsage, _optimizer.Threshold, _triggerCount);
            }

            if (text.Length > 63)
            {
                text = string.Format(GetString("TooltipUsageCompact"), currentUsage, vmUsage, _optimizer.Threshold, _triggerCount);
            }

            _notifyIcon.Text = text.Substring(0, Math.Min(63, text.Length));
            UpdateDynamicIcon((int)currentUsage);
        }

        private void UpdateDynamicIcon(int percentage)
        {
            try
            {
                using (Bitmap bmp = new Bitmap(32, 32))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

                        Color color;
                        if (!_monitoringActive) color = Color.FromArgb(127, 140, 141);
                        else if (percentage < 70) color = Color.FromArgb(46, 204, 113);
                        else if (percentage < 85) color = Color.FromArgb(230, 126, 34);
                        else color = Color.FromArgb(231, 76, 60);

                        using (SolidBrush brush = new SolidBrush(color))
                        {
                            g.FillEllipse(brush, 1, 1, 29, 29);
                        }

                        using (Pen pen = new Pen(Color.White, 1.5f))
                        {
                            g.DrawEllipse(pen, 1, 1, 29, 29);
                        }

                        string text = percentage.ToString();
                        float fontSize = text.Length >= 3 ? 7.0f : (text.Length == 2 ? 8.0f : 9.5f);

                        using (Font font = new Font("Segoe UI", fontSize, FontStyle.Bold))
                        using (SolidBrush textBrush = new SolidBrush(Color.White))
                        {
                            SizeF textSize = g.MeasureString(text, font);
                            float x = (32f - textSize.Width) / 2f;
                            float y = (32f - textSize.Height) / 2f + 0.5f;

                            g.DrawString(text, font, textBrush, x, y);
                        }

                        IntPtr hIcon = bmp.GetHicon();
                        Icon icon = Icon.FromHandle(hIcon);

                        Icon oldIcon = _notifyIcon.Icon;
                        _notifyIcon.Icon = icon;

                        if (oldIcon != null)
                        {
                            oldIcon.Dispose();
                        }

                        if (_lastIconHandle != IntPtr.Zero)
                        {
                            MemoryHelper.DestroyIconHandle(_lastIconHandle);
                        }
                        
                        _lastIconHandle = hIcon;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Log("ERROR", "Failed to update dynamic icon: " + ex.Message);
            }
        }
    }
}
