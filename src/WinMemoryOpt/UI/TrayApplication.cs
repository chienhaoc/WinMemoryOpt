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
        private ProcessTrimmerForm? _trimmerForm;
        private MemoryOptimizer _optimizer;
        private AppConfig _config;
        private int _triggerCount;
        private int _manualTriggerCount;
        private bool _monitoringActive;
        private bool _focusModeActive;
        private bool _exiting;
        private volatile bool _sessionEnding;
        private bool _automaticRunning;
        private System.Threading.CancellationTokenSource? _automaticCancellation;
        private System.Threading.Tasks.TaskCompletionSource<bool>? _automaticFinished;
        private System.Threading.CancellationTokenSource? _manualCancellation;
        private System.Threading.Tasks.TaskCompletionSource<bool>? _manualFinished;
        private System.Threading.CancellationTokenSource? _focusCancellation;
        private System.Threading.Tasks.TaskCompletionSource<bool>? _focusFinished;
        private readonly FocusRecovery _focusRecovery;
        private readonly Stopwatch _policyClock = Stopwatch.StartNew();
        private PressurePolicy _pressurePolicy;
        private readonly PolicyJournal _policyJournal = new PolicyJournal(PolicyJournal.DefaultPath);
        private string _journalNotice = "";
        private bool _stopBalloonShownForCurrentEpisode;
        private IntPtr _lastIconHandle = IntPtr.Zero;

        private ToolStripMenuItem _monitorItem = null!;
        private ToolStripMenuItem _statusItem = null!;
        private ToolStripMenuItem _bootItem = null!;
        private ToolStripMenuItem _focusItem = null!;

        public TrayApplicationContext(AppConfig config)
        {
            _config = config;
            _optimizer = new MemoryOptimizer(_config);
            _pressurePolicy = CreatePressurePolicy(_optimizer.Threshold, _config.Policy, _policyClock.Elapsed);
            if (!_policyJournal.TryRead(out var previousPolicy))
                _journalNotice = "The previous pressure-state record is unreadable; automatic operation requires recovery and a successful save.";
            else if (previousPolicy != null)
                _journalNotice = $"Previous pressure state: {previousPolicy.State}; reason: {previousPolicy.Reason}. Fresh recovery is required.";
            if (previousPolicy == null && string.IsNullOrEmpty(_journalNotice))
                _pressurePolicy = new PressurePolicy(_optimizer.Threshold, Math.Max(_optimizer.Threshold * 0.5, _optimizer.Threshold - 10.0), _config.Policy);
            else if (previousPolicy != null && previousPolicy.Rounds == 0 &&
                (previousPolicy.State == "Normal" || previousPolicy.State == "Sustained" || previousPolicy.Reason == "Restart or state unavailable; recovery required"))
            {
                _pressurePolicy = new PressurePolicy(_optimizer.Threshold, Math.Max(_optimizer.Threshold * 0.5, _optimizer.Threshold - 10.0), _config.Policy);
                _journalNotice = "";
            }
            else if (previousPolicy != null && (previousPolicy.State == "Normal" || previousPolicy.State == "Sustained" || previousPolicy.State == "Observing"))
            {
                _pressurePolicy.ResumeEvent(previousPolicy.Rounds, previousPolicy.EventId, _policyClock.Elapsed);
                _journalNotice = "";
            }
            _triggerCount = 0;
            _monitoringActive = config.AutomaticEnabled;
            _focusRecovery = new FocusRecovery();
            _focusModeActive = _focusRecovery.Pending > 0;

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
            Microsoft.Win32.SystemEvents.SessionEnding += OnSessionEnding;
            if (!string.IsNullOrEmpty(_config.LoadNotice))
                MessageBox.Show(_config.LoadNotice, "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (!_focusRecovery.JournalReadable || _focusRecovery.Pending > 0)
                MessageBox.Show($"Focus recovery requires attention. Pending entries: {_focusRecovery.Pending}; readable: {_focusRecovery.JournalReadable}. Use the focus menu to retry restoration; unreadable recovery data requires investigation.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void OnSessionEnding(object sender, Microsoft.Win32.SessionEndingEventArgs e)
        {
            _sessionEnding = true;
            try { _automaticCancellation?.Cancel(); } catch (ObjectDisposedException) { }
            try { _manualCancellation?.Cancel(); } catch (ObjectDisposedException) { }
            try { _focusCancellation?.Cancel(); } catch (ObjectDisposedException) { }
            _trimmerForm?.RequestStop();
            using (var lease = OperationCoordinator.TryAcquire())
            {
                if (lease != null) _focusRecovery.RestoreAll();
                if (lease == null || !_focusRecovery.JournalReadable || _focusRecovery.Pending > 0)
                    AppLogger.Log("WARN", "Session ending with unresolved focus recovery entries; recovery journal retained.");
            }
        }

        private static PressurePolicy CreatePressurePolicy(int threshold, PressurePolicyOptions options, TimeSpan now)
        {
            var policy = new PressurePolicy(threshold, Math.Max(threshold * 0.5, threshold - 10.0), options);
            // On every process start or policy change require a complete recovery interval.
            policy.RestoreConservatively(now);
            return policy;
        }

        private string GetString(string key)
        {
            return Strings.ResourceManager.GetString(key) ?? key;
        }

        private void BuildContextMenu()
        {
            ToolStripMenuItem infoItem = new ToolStripMenuItem(GetString("MenuTitle")) { Enabled = false };
            _contextMenu.Items.Add(infoItem);
            _statusItem = new ToolStripMenuItem { Enabled = false };
            _contextMenu.Items.Add(_statusItem);
            _contextMenu.Items.Add(new ToolStripSeparator());

            _monitorItem = new ToolStripMenuItem(GetString("MenuAutoMonitor"));
            _monitorItem.Checked = _monitoringActive;
            _monitorItem.Click += (s, e) => {
                if (_exiting || _sessionEnding) return;
                bool requested = !_monitoringActive;
                var gate = new AutomationGate(AutomationGate.DefaultPath);
                if (!gate.TrySet(_config, AppConfig.ConfigPath, requested))
                {
                    _config.AutomaticEnabled = false;
                    _monitoringActive = false;
                    _automaticCancellation?.Cancel();
                    _monitorItem.Checked = false;
                    MessageBox.Show("Unable to save the monitoring setting. Automatic monitoring is off for this session, but both persistent records could not be updated; the previous setting may return after restart. Fix the storage error.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    UpdateTooltip();
                    return;
                }
                _monitoringActive = requested;
                if (!requested) _automaticCancellation?.Cancel();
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

            var resetItem = new ToolStripMenuItem(CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "重置自動停止狀態" : "Reset automatic stop");
            resetItem.Click += (s, e) => {
                if (_exiting || _sessionEnding) return;
                using var lease = OperationCoordinator.TryAcquire();
                if (lease == null)
                {
                    MessageBox.Show("An operation is in progress; reset is unavailable.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                string message = zh
                    ? "重置將開始新的壓力事件。若壓力仍高，自動操作可能在持續觀察及既有冷卻結束後再次執行。要重置嗎？"
                    : "Reset starts a new pressure event. If pressure remains high, automatic operation may resume after the sustained-pressure period and existing cooldown. Reset?";
                if (MessageBox.Show(message, "WinMemoryOpt", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK || _exiting || _sessionEnding) return;
                _pressurePolicy.Reset();
                if (!PersistPressureState())
                    MessageBox.Show(zh ? "無法保存重置狀態；自動操作仍停止。" : "Reset state could not be saved; automatic operation remains stopped.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                UpdateTooltip();
            };
            _contextMenu.Items.Add(resetItem);

            _bootItem = new ToolStripMenuItem(GetString("MenuStartOnBoot"));
            _bootItem.Checked = MemoryOptimizer.IsStartOnBoot();
            _bootItem.Click += (s, e) => {
                if (_exiting || _sessionEnding) return;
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
                    MessageBox.Show("The startup setting could not be confirmed. Check permissions or cancellation and try again.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            _contextMenu.Items.Add(_bootItem);

            ToolStripMenuItem settingsItem = new ToolStripMenuItem(GetString("MenuSettings"));
            settingsItem.Click += (s, e) => {
                if (_exiting || _sessionEnding) return;
                using var lease = OperationCoordinator.TryAcquire();
                if (lease == null)
                {
                    MessageBox.Show("An operation is in progress. Try settings again after it finishes.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using (SettingsForm settingsForm = new SettingsForm(_optimizer.Threshold, _optimizer.Mode))
                {
                    if (settingsForm.ShowDialog() == DialogResult.OK && !_exiting && !_sessionEnding)
                    {
                        _optimizer.Threshold = settingsForm.SelectedThreshold;
                        _pressurePolicy.ChangeThreshold(_optimizer.Threshold);
                        _optimizer.Mode = settingsForm.SelectedMode;
                        _config.Threshold = _optimizer.Threshold;
                        _config.Mode = _optimizer.Mode;
                        bool configSaved = _config.Save();
                        bool policySaved = PersistPressureState();
                        if (!configSaved)
                            MessageBox.Show("Settings could not be saved; changes apply only to this session.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        if (!policySaved)
                            MessageBox.Show("The new pressure state could not be saved; automatic operation remains stopped.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);

                        AppLogger.Log(configSaved && policySaved ? "INFO" : "WARN", $"Configuration updated via UI. Threshold: {_optimizer.Threshold}%, Mode: {_optimizer.Mode}; configuration saved: {configSaved}; pressure state saved: {policySaved}.");
                        if (configSaved && policySaved)
                            _notifyIcon.ShowBalloonTip(3000, GetString("SettingsTitle"), CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "設定已套用；若目前超過門檻，將自動清理。" : "Settings applied; cleanup will run if usage meets the threshold.", ToolTipIcon.Info);
                        UpdateTooltip();
                    }
                }
            };
            _contextMenu.Items.Add(settingsItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem reinitItem = new ToolStripMenuItem(GetString("MenuReinit"));
            reinitItem.Click += async (s, e) => {
                if (_exiting || _sessionEnding) return;
                reinitItem.Enabled = false;
                int days = _config.EventLogDays;
                try
                {
                    AnalysisResult analysis = await System.Threading.Tasks.Task.Run(() => EventLogAnalyzer.Analyze(days));
                    if (_exiting || _sessionEnding) return;
                    bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    string message = analysis.Success
                        ? (zh ? $"近 {days} 天的資源耗盡事件：{analysis.WarningsCount}。目前門檻維持 {_optimizer.Threshold}%。" : $"Resource exhaustion events in the past {days} days: {analysis.WarningsCount}. Threshold remains {_optimizer.Threshold}%.")
                        : (zh ? "無法讀取事件記錄；結果未知。請檢查權限與日誌。" : "Event log could not be read; the result is unknown. Check permissions and the event log.");
                    MessageBox.Show(message, GetString("BalloonReinitTitle"), MessageBoxButtons.OK, analysis.Success ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                }
                finally { if (!_exiting && !_sessionEnding) reinitItem.Enabled = true; }
            };
            _contextMenu.Items.Add(reinitItem);

            ToolStripMenuItem trimItem = new ToolStripMenuItem(GetString("MenuTrim"));
            trimItem.Click += (s, e) => {
                if (_exiting || _sessionEnding || _trimmerForm != null) return;
                using (var trimmerForm = new ProcessTrimmerForm(MarkManualOperation, () => !_exiting && !_sessionEnding))
                {
                    _trimmerForm = trimmerForm;
                    try { trimmerForm.ShowDialog(); }
                    finally { _trimmerForm = null; }
                }
            };
            _contextMenu.Items.Add(trimItem);

            _focusItem = new ToolStripMenuItem(GetString(_focusModeActive ? "MenuFocusModeOff" : "MenuFocusMode"));
            _focusItem.Click += (s, e) => {
                ToggleFocusMode();
            };
            _contextMenu.Items.Add(_focusItem);

            _contextMenu.Items.Add(new ToolStripSeparator());

            ToolStripMenuItem releaseItem = new ToolStripMenuItem(GetString("MenuManual"));
            releaseItem.Click += async (s, e) => {
                if (_exiting || _sessionEnding) return;
                string mode = _optimizer.Mode;
                if (mode == "SystemStandbyList" || mode == "ModifiedPageList" || mode == "SystemWorkingSets")
                {
                    bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
                    string warning = zh
                        ? "此手動操作使用文件不足的系統範圍 NT 命令，無法排除受保護或前景程序，效果與相容性尚未確認。是否繼續？"
                        : "This manual operation uses an insufficiently documented system-wide NT command. Protected and foreground processes cannot be excluded; effects and compatibility are unverified. Continue?";
                    if (MessageBox.Show(warning, "WinMemoryOpt", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK || _exiting || _sessionEnding) return;
                }
                var lease = OperationCoordinator.TryAcquire();
                if (lease == null) return;
                MarkManualOperation();
                releaseItem.Enabled = false;
                var cancellation = new System.Threading.CancellationTokenSource();
                var finished = new System.Threading.Tasks.TaskCompletionSource<bool>();
                _manualCancellation = cancellation;
                _manualFinished = finished;
                if (_exiting || _sessionEnding) cancellation.Cancel();
                MemoryReleaseResult? result = null;
                try
                {
                    result = await System.Threading.Tasks.Task.Run(() => _optimizer.InvokeMemoryRelease(mode, cancellation.Token));
                }
                catch (Exception ex) { AppLogger.Log("ERROR", "Manual operation failed: " + ex.Message); }
                finally
                {
                    lease.Dispose();
                    cancellation.Dispose();
                    _manualCancellation = null;
                    _manualFinished = null;
                    finished.TrySetResult(true);
                    if (!_exiting) releaseItem.Enabled = true;
                }
                if (_exiting) return;
                if (result != null && result.Success)
                {
                    _manualTriggerCount++;
                    MessageBox.Show(result.Details, GetString("BalloonReleaseTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh");
                    string details = result?.Details ?? "Operation failed.";
                    if (zh && result?.Outcome == ApiOutcome.NotExecuted && details.Contains("Foreground or process snapshot changed"))
                        details = "前景視窗或程序清單在準備清理時已變動，本次未執行清理。請待視窗穩定後再試。";
                    MessageBox.Show(details, result?.Outcome == ApiOutcome.NotExecuted
                        ? (CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "未執行清理" : "Cleanup not performed")
                        : result?.Outcome == ApiOutcome.PartialSuccess ? "Partial result" : GetString("BalloonReleaseFail"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            exitItem.Click += async (s, e) => {
                if (_exiting) return;
                _exiting = true;
                _contextMenu.Enabled = false;
                AppLogger.Log("INFO", GetString("LogExit"));
                Microsoft.Win32.SystemEvents.SessionEnding -= OnSessionEnding;
                _uiTimer.Stop();
                _focusTimer?.Stop();
                _focusTimer?.Dispose();
                _focusTimer = null;
                _automaticCancellation?.Cancel();
                _manualCancellation?.Cancel();
                _focusCancellation?.Cancel();
                if (_automaticFinished != null) await _automaticFinished.Task;
                if (_manualFinished != null) await _manualFinished.Task;
                if (_focusFinished != null) await _focusFinished.Task;
                if (_trimmerForm != null) await _trimmerForm.StopAndWaitAsync();
                using (var lease = OperationCoordinator.TryAcquire())
                {
                    if (lease != null) await System.Threading.Tasks.Task.Run(() => _focusRecovery.RestoreAll());
                }
                if (!_focusRecovery.JournalReadable || _focusRecovery.Pending > 0)
                    MessageBox.Show($"Focus changes may remain: {_focusRecovery.Pending} recovery entries. The recovery file is retained for review.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (_notifyIcon != null)
                {
                    _notifyIcon.Visible = false;
                    _notifyIcon.Dispose();
                }
                ExitThread();
            };
            _contextMenu.Items.Add(exitItem);
        }

        private async System.Threading.Tasks.Task<T> RunFocusWork<T>(Func<System.Threading.CancellationToken, T> operation)
        {
            var lease = OperationCoordinator.TryAcquire();
            if (lease == null) throw new InvalidOperationException("Another operation is in progress.");
            MarkManualOperation();
            _focusItem.Enabled = false;
            var cancellation = new System.Threading.CancellationTokenSource();
            var finished = new System.Threading.Tasks.TaskCompletionSource<bool>();
            _focusCancellation = cancellation;
            _focusFinished = finished;
            if (_exiting || _sessionEnding) cancellation.Cancel();
            try { return await System.Threading.Tasks.Task.Run(() => operation(cancellation.Token)); }
            finally
            {
                lease.Dispose();
                cancellation.Dispose();
                _focusCancellation = null;
                _focusFinished = null;
                if (!_exiting) _focusItem.Enabled = true;
                finished.TrySetResult(true);
            }
        }

        private async void ToggleFocusMode()
        {
            if (_exiting || _sessionEnding || _focusFinished != null) return;
            if (_focusModeActive)
            {
                try
                {
                    int restoredCount = await RunFocusWork(token => _focusRecovery.RestoreAll());
                    if (_exiting) return;
                    _focusModeActive = _focusRecovery.Pending > 0;
                    _focusItem.Text = GetString(_focusModeActive ? "MenuFocusModeOff" : "MenuFocusMode");
                    string msg = $"Restored or no longer running: {restoredCount}. Pending recovery: {_focusRecovery.Pending}.";
                    AppLogger.Log(_focusModeActive ? "WARN" : "INFO", msg);
                    MessageBox.Show(msg, GetString("FocusDisabled"), MessageBoxButtons.OK, _focusModeActive ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    _focusModeActive = _focusRecovery.Pending > 0;
                    if (!_exiting && !_sessionEnding)
                    {
                        _focusItem.Text = GetString(_focusModeActive ? "MenuFocusModeOff" : "MenuFocusMode");
                        MessageBox.Show(ex.Message + $"\nPending recovery entries: {_focusRecovery.Pending}.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                return;
            }
            if (!_focusRecovery.JournalReadable)
            {
                MessageBox.Show("Focus recovery data cannot be read. Focus mode cannot start.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (_focusTimer != null) return;
            DialogResult dr = MessageBox.Show(GetString("FocusStartingText") + "\n\n" +
                (CultureInfo.CurrentUICulture.Name.StartsWith("zh") ? "點擊「確定」開始 5 秒倒數並切換視窗。" : "Click OK to start 5s countdown."),
                GetString("FocusStarting"), MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
            if (dr != DialogResult.OK || _exiting || _sessionEnding || _focusTimer != null) return;
            _focusTimer = new Timer { Interval = 5000 };
            _focusTimer.Tick += async (fs, fe) =>
            {
                if (fs is Timer timer) { timer.Stop(); timer.Dispose(); }
                if (_focusTimer == fs) _focusTimer = null;
                if (_exiting || _sessionEnding) return;
                int fgPid = MemoryHelper.GetForegroundProcessId();
                string fgName;
                long fgTicks;
                try
                {
                    using (var foreground = Process.GetProcessById(fgPid))
                    { fgName = foreground.ProcessName; fgTicks = foreground.StartTime.ToUniversalTime().Ticks; }
                }
                catch { MessageBox.Show("Foreground process cannot be identified; focus mode did not start.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                if (fgPid <= 0 || fgTicks <= 0 || ForegroundPolicy.IsAmbiguousHost(fgName))
                { MessageBox.Show("Foreground process cannot be identified; focus mode did not start.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                try
                {
                    BatchOutcome result = await RunFocusWork(token =>
                    {
                        int currentPid;
                        using (var current = Process.GetCurrentProcess()) currentPid = current.Id;
                        return FocusBatch.Run(MemoryOptimizer.GetHeavyProcesses(10, 150), token,
                            target => target.Id == fgPid || target.Id == currentPid ? TargetOutcome.Skipped : _focusRecovery.Apply(target, fgPid, fgName, fgTicks, token));
                    });
                    if (_exiting) return;
                    _focusModeActive = _focusRecovery.Pending > 0;
                    _focusItem.Text = GetString(_focusModeActive ? "MenuFocusModeOff" : "MenuFocusMode");
                    bool incomplete = result.Failed > 0 || result.Blocked || result.Cancelled;
                    bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh");
                    string message = zh
                        ? $"焦點操作完成：{result.Succeeded}；略過：{result.Skipped}；失敗：{result.Failed}；保護條件阻止：{result.Blocked}；已取消：{result.Cancelled}。待還原紀錄：{_focusRecovery.Pending}。"
                        : $"Focus operations completed: {result.Succeeded}; skipped: {result.Skipped}; failed: {result.Failed}; blocked: {result.Blocked}; cancelled: {result.Cancelled}. Pending recovery entries: {_focusRecovery.Pending}.";
                    AppLogger.Log(incomplete ? "WARN" : "INFO", message);
                    MessageBox.Show(message, "WinMemoryOpt", MessageBoxButtons.OK, incomplete ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
                }
                catch (Exception ex)
                {
                    _focusModeActive = _focusRecovery.Pending > 0;
                    if (!_exiting && !_sessionEnding)
                    {
                        _focusItem.Text = GetString(_focusModeActive ? "MenuFocusModeOff" : "MenuFocusMode");
                        MessageBox.Show(ex.Message + $"\nPending recovery entries: {_focusRecovery.Pending}.", "WinMemoryOpt", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
            };
            _focusTimer.Start();
        }

        private void NotifyIcon_DoubleClick(object sender, EventArgs e)
        {
            var ram = MemoryOptimizer.TryGetPhysicalSample();
            var commit = CommitMetrics.TryRead();
            string ramUsage = ram == null ? "N/A" : ram.UsagePercent.ToString("F1");
            string freeRam = ram == null ? "N/A" : ram.AvailableGB.ToString("F2");
            string totalRam = ram == null ? "N/A" : ram.TotalGB.ToString("F2");
            string commitUsage = commit == null ? "N/A" : commit.UsagePercent.ToString("F1");
            string commitUsed = commit == null ? "N/A" : (commit.CommittedMB / 1024).ToString("F2");
            string commitLimit = commit == null ? "N/A" : (commit.LimitMB / 1024).ToString("F2");

            bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            string statusStr = _monitoringActive ? GetString("StateActive") : GetString("StatePaused");
            statusStr += (string.IsNullOrEmpty(_journalNotice) ? "" : " / " + _journalNotice);
            string formattedReason = _pressurePolicy.FormatReason(zh);
            statusStr += " / " + _pressurePolicy.State + (string.IsNullOrEmpty(formattedReason) ? "" : ": " + formattedReason);
            string msg = string.Format(GetString("StatsText"),
                _optimizer.Threshold, ramUsage, freeRam, totalRam,
                commitUsage, commitUsed, commitLimit,
                _triggerCount, _optimizer.Mode, statusStr);

            msg += $"\nManual batch operations with successful API calls: {_manualTriggerCount}";
            if (AppLogger.WriteFailed) msg += "\nLog write failed; recent events may not have been recorded.";
            MessageBox.Show(new Form { TopMost = true }, msg, GetString("StatsTitle"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private async void UiTimer_Tick(object sender, EventArgs e)
        {
            UpdateTooltip();

            if (_monitoringActive && !_automaticRunning && !_exiting && !_sessionEnding)
            {
                bool valid = MemoryOptimizer.TryGetPressureSample(out double usage, out double available);
                var commit = CommitMetrics.TryRead();
                var previousState = _pressurePolicy.State;
                string previousReason = _pressurePolicy.Reason;
                bool action = _pressurePolicy.SampleWithCommit(_policyClock.Elapsed, valid ? (double?)usage : null, valid ? (double?)available : null, commit?.UsagePercent);
                if (previousState != _pressurePolicy.State || previousReason != _pressurePolicy.Reason)
                    AppLogger.Log("INFO", $"Pressure transition: {previousState} -> {_pressurePolicy.State}; event={_pressurePolicy.EventId}; reason={_pressurePolicy.Reason}; minimum observed improvement MB={(_pressurePolicy.MinimumObservedImprovementMB.HasValue ? _pressurePolicy.MinimumObservedImprovementMB.Value.ToString("F2") : "unavailable")}; RAM usage={(valid ? usage.ToString("F2") : "unavailable")}; available MB={(valid ? available.ToString("F2") : "unavailable")}; commit percent={(commit == null ? "unavailable" : commit.UsagePercent.ToString("F2"))}; rounds={_pressurePolicy.Rounds}.");
                if (!action && (previousState != _pressurePolicy.State || previousReason != _pressurePolicy.Reason) && !PersistPressureState()) return;
                if (action)
                {
                    var lease = AutomaticActionGuard.TryBegin(PersistPressureState, OperationCoordinator.TryAcquire, () =>
                    {
                        _pressurePolicy.Complete(_policyClock.Elapsed, OperationOutcome.NotExecuted);
                        PersistPressureState();
                    });
                    if (lease == null) return;
                    _automaticRunning = true;
                    var cancellation = new System.Threading.CancellationTokenSource();
                    _automaticCancellation = cancellation;
                    if (_exiting || _sessionEnding) cancellation.Cancel();
                    var finished = new System.Threading.Tasks.TaskCompletionSource<bool>();
                    _automaticFinished = finished;
                    try
                    {
                        string eventId = _pressurePolicy.EventId;
                        int round = _pressurePolicy.Rounds;
                        DecisionResult result = await System.Threading.Tasks.Task.Run(() => _optimizer.InvokeDecisionEngine(cancellation.Token, eventId, round));
                        _pressurePolicy.Complete(_policyClock.Elapsed, result.Outcome);
                        AppLogger.Log("INFO", $"Automatic event={_pressurePolicy.EventId}; round={_pressurePolicy.Rounds}; operation={result.Outcome}; next state={_pressurePolicy.State}; reason={_pressurePolicy.Reason}.");
                        if (result.ApiOutcome == OperationOutcome.Success) _triggerCount++;
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Log("ERROR", "Automatic operation failed: " + ex.Message);
                        _pressurePolicy.Complete(_policyClock.Elapsed, OperationOutcome.Failure);
                    }
                    finally
                    {
                        PersistPressureState();
                        lease.Dispose();
                        cancellation.Dispose();
                        _automaticCancellation = null;
                        _automaticRunning = false;
                        _automaticFinished = null;
                        finished.TrySetResult(true);
                    }
                }
            }

        }

        private void MarkManualOperation()
        {
            _pressurePolicy.RestoreConservatively(_policyClock.Elapsed);
            _stopBalloonShownForCurrentEpisode = true;
            PersistPressureState();
        }

        private bool PersistPressureState()
        {
            if (_policyJournal.TryWrite(_pressurePolicy))
            {
                _journalNotice = "";
                return true;
            }
            _pressurePolicy.PersistenceFailed();
            _journalNotice = "Pressure state could not be saved; automatic operation stopped.";
            AppLogger.Log("ERROR", _journalNotice);
            return false;
        }

        private void UpdateTooltip()
        {
            bool ramValid = MemoryOptimizer.TryGetPressureSample(out double currentUsage, out _);
            string ramText = ramValid ? currentUsage.ToString("F1") : "N/A";
            var commit = CommitMetrics.TryRead();
            string vmUsage = commit == null ? "N/A" : commit.UsagePercent.ToString("F1");

            bool zh = CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            _statusItem.Text = AppLogger.WriteFailed ? (zh ? "日誌寫入失敗" : "Log write failed") :
                !_monitoringActive ? (zh ? "監控已暫停" : "Monitoring paused") : zh ? _pressurePolicy.DescribeWait(_policyClock.Elapsed) : $"Auto: {_pressurePolicy.State}";
            if (_monitoringActive && _pressurePolicy.State == PressureState.Stopped && !_stopBalloonShownForCurrentEpisode)
            {
                _stopBalloonShownForCurrentEpisode = true;
                string balloonText = zh
                    ? $"自動清理已暫停（{_pressurePolicy.DescribeShortReason(true)}）；連按兩下圖示查看詳情。"
                    : $"Automatic cleanup paused ({_pressurePolicy.DescribeShortReason(false)}). Double-click the icon for details.";
                _notifyIcon.ShowBalloonTip(3000, "WinMemoryOpt", balloonText, ToolTipIcon.Warning);
            }
            else if (!_monitoringActive || _pressurePolicy.State == PressureState.Normal)
            {
                _stopBalloonShownForCurrentEpisode = false;
            }
            string text;
            if (!_monitoringActive)
            {
                text = string.Format(GetString("TooltipPaused"), ramText, vmUsage);
            }
            else
            {
                text = string.Format(GetString("TooltipUsage"), ramText, vmUsage, _optimizer.Threshold, _triggerCount);
            }

            if (text.Length > 63)
            {
                text = string.Format(GetString("TooltipUsageCompact"), ramText, vmUsage, _optimizer.Threshold, _triggerCount);
            }

            _notifyIcon.Text = text.Substring(0, Math.Min(63, text.Length));
            UpdateDynamicIcon(ramValid ? (int)currentUsage : -1);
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
                        if (!_monitoringActive || percentage < 0) color = Color.FromArgb(127, 140, 141);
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

                        string text = percentage < 0 ? "?" : percentage.ToString();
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
