using System;

namespace WinMemoryOpt.Core
{
    // Pure policy: the caller supplies monotonic elapsed time and valid samples.
    public enum PressureState { Normal, Sustained, Operating, Observing, Stopped, Recovering }
    public enum OperationOutcome { Success, Failure, NotExecuted, MeasurementUnavailable, CommitPressure }

    public sealed class PressurePolicy
    {
        public const int MaximumRounds = 2;
        public const int MaximumTargetsPerRound = 5;
        public const int MaximumCallsPerTarget = 2;
        public static readonly TimeSpan PressureDuration = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan ObservationDuration = TimeSpan.FromMinutes(2);
        public static readonly TimeSpan RecoveryDuration = TimeSpan.FromSeconds(30);
        public static readonly TimeSpan GlobalCooldown = TimeSpan.FromMinutes(5);
        public const double MinimumImprovementMB = 32;
        public const double CommitStopPercent = 90;
        public static readonly TimeSpan MaximumSampleGap = TimeSpan.FromSeconds(15);
        private readonly PressurePolicyOptions _options;
        private double _trigger;
        private double _recovery;
        private TimeSpan? _since;
        private TimeSpan? _lastAction;
        private TimeSpan? _lastSample;
        private double _before;
        private double _beforeUsage;
        private double? _observationMinimumImprovement;
        private int _rounds;
        private bool _explicitRequest;
        private bool _resumeAfterRecovery;
        private bool _stoppedByCommit;
        private double CommitRecoveryPercent => Math.Max(0, _options.CommitStopPercent - 5.0);
        public PressureState State { get; private set; } = PressureState.Normal;
        public string Reason { get; private set; } = "";
        public int Rounds => _rounds;
        public string EventId { get; private set; } = "";
        public void ResumeEvent(int rounds, string eventId, TimeSpan now)
        {
            if (rounds < 0 || rounds > _options.MaxRounds) { RestoreConservatively(now); return; }
            _rounds = rounds;
            EventId = eventId;
            _stoppedByCommit = false;
            State = PressureState.Normal;
            Reason = "";
            _since = null;
            if (rounds > 0) _lastAction = now;
        }
        public double? MinimumObservedImprovementMB => _observationMinimumImprovement;
        public void ChangeThreshold(double trigger)
        {
            if (double.IsNaN(trigger) || double.IsInfinity(trigger) || trigger < 1 || trigger > 100) throw new ArgumentOutOfRangeException(nameof(trigger));
            _trigger = trigger;
            _recovery = Math.Max(trigger * 0.5, trigger - 10);
            Reset();
            _lastAction = null;
            _lastSample = null;
            _explicitRequest = true;
        }

        public string DescribeWait(TimeSpan now)
        {
            if (State == PressureState.Normal) return $"待命：RAM 達 {_trigger:F0}% 時自動清理";
            double cooldown = _lastAction.HasValue ? Math.Max(0, _options.CooldownSeconds - (now - _lastAction.Value).TotalSeconds) : 0;
            if (State == PressureState.Recovering)
                return $"恢復待命：剩餘 {Math.Ceiling(Math.Max(0, 30 - (now - _since!.Value).TotalSeconds)):F0} 秒";
            if (State == PressureState.Stopped)
                return _stoppedByCommit
                    ? $"自動操作已暫停（高 Commit）；低於 {_trigger:F0}% RAM 且 Commit 降溫後自動恢復"
                    : $"自動重試已停止；RAM 低於 {_trigger:F0}% 後自動恢復";
            if (cooldown > 0) return $"操作後冷卻：剩餘 {Math.Ceiling(cooldown):F0} 秒";
            if (State == PressureState.Sustained) return $"超過門檻觀察中：剩餘 {Math.Ceiling(Math.Max(0, _options.PressureSeconds - (now - _since!.Value).TotalSeconds)):F0} 秒";
            if (State == PressureState.Observing) return "正在觀察操作效果";
            return "等待持續超過 RAM 門檻";
        }

        public PressurePolicy(double trigger, double recovery, PressurePolicyOptions? options = null)
        {
            if (double.IsNaN(trigger) || double.IsInfinity(trigger) || double.IsNaN(recovery) || double.IsInfinity(recovery) || trigger < 1 || trigger > 100 || recovery < 0 || recovery >= trigger)
                throw new ArgumentOutOfRangeException(nameof(trigger));
            var selected = options ?? new PressurePolicyOptions();
            if (!selected.IsValid()) throw new ArgumentOutOfRangeException(nameof(options));
            _options = selected.Copy();
            _trigger = trigger; _recovery = recovery;
        }

        // Returns true only when caller must persist the operating state before acting.
        public bool Sample(TimeSpan now, double? usagePercent, double? availableMB)
        {
            if (now < TimeSpan.Zero || (_lastSample.HasValue && now < _lastSample.Value) || !usagePercent.HasValue || !availableMB.HasValue || double.IsNaN(usagePercent.Value) || double.IsInfinity(usagePercent.Value) || usagePercent.Value < 0 || usagePercent.Value > 100 || double.IsNaN(availableMB.Value) || double.IsInfinity(availableMB.Value) || availableMB.Value < 0)
            { Stop("Invalid sample or monotonic clock"); return false; }
            if (_lastSample.HasValue && now - _lastSample.Value > MaximumSampleGap)
            {
                _lastSample = now;
                if (State == PressureState.Stopped) return false;
                if (State == PressureState.Operating) { Stop("Operation result missing"); return false; }
                if (State == PressureState.Recovering && !_resumeAfterRecovery) { State = PressureState.Stopped; _since = null; return false; }
                State = PressureState.Normal; _since = null; Reason = "";
                return false;
            }
            _lastSample = now;
            double usage = usagePercent.Value;
            if (State == PressureState.Operating) { Stop("Operation result missing"); return false; }
            if (_explicitRequest)
            {
                _explicitRequest = false;
                if (usage >= _trigger)
                {
                    EventId = Guid.NewGuid().ToString("N");
                    State = PressureState.Sustained;
                    _since = now - TimeSpan.FromSeconds(_options.PressureSeconds);
                }
            }
            if (usage < _trigger)
            {
                if (State != PressureState.Recovering && (State != PressureState.Normal || !string.IsNullOrEmpty(EventId)))
                { _resumeAfterRecovery = State != PressureState.Stopped; State = PressureState.Recovering; _since = now; }
                if (State == PressureState.Recovering && now - _since!.Value >= RecoveryDuration)
                { State = PressureState.Normal; _rounds = 0; _since = null; Reason = ""; EventId = ""; _observationMinimumImprovement = null; _stoppedByCommit = false; }
                return false;
            }
            if (State == PressureState.Recovering)
            {
                if (_resumeAfterRecovery) { State = PressureState.Sustained; _since = now; Reason = ""; }
                else { State = PressureState.Stopped; _since = null; Reason = "Recovery interrupted"; }
                return false;
            }
            if (State == PressureState.Stopped) return false;
            if (State == PressureState.Observing)
            {
                double delta = availableMB.Value - _before;
                _observationMinimumImprovement = !_observationMinimumImprovement.HasValue ? delta : Math.Min(_observationMinimumImprovement.Value, delta);
                if (usage > _beforeUsage) { Stop("Pressure worsened during observation"); return false; }
                if (now - _since!.Value < TimeSpan.FromSeconds(_options.ObservationSeconds)) return false;
                if (!_observationMinimumImprovement.HasValue || _observationMinimumImprovement.Value < _options.MinimumImprovementMB)
                { Stop("No sustained improvement"); return false; }
                if (_rounds >= _options.MaxRounds) { Stop("Event budget exhausted"); return false; }
                State = PressureState.Sustained; _since = now;
            }
            if (usage < _trigger)
            {
                if (State == PressureState.Sustained) { State = PressureState.Normal; _since = null; }
                return false;
            }
            if (State == PressureState.Normal)
            {
                if (string.IsNullOrEmpty(EventId)) { EventId = Guid.NewGuid().ToString("N"); _observationMinimumImprovement = null; }
                State = PressureState.Sustained; _since = now; return false;
            }
            if (State == PressureState.Sustained && now - _since!.Value >= TimeSpan.FromSeconds(_options.PressureSeconds) && (!_lastAction.HasValue || now - _lastAction.Value >= TimeSpan.FromSeconds(_options.CooldownSeconds)))
            {
                if (_rounds >= _options.MaxRounds) { Stop("Event budget exhausted"); return false; }
                State = PressureState.Operating; _rounds++; _lastAction = now;
                _before = availableMB.Value; _beforeUsage = usage; _observationMinimumImprovement = null;
                _since = null; return true;
            }
            return false;
        }

        public bool SampleWithCommit(TimeSpan now, double? usagePercent, double? availableMB, double? commitPercent)
        {
            if (now < TimeSpan.Zero || (_lastSample.HasValue && now < _lastSample.Value))
            { Stop("Invalid sample or monotonic clock"); return false; }
            if (State == PressureState.Operating)
            { _lastSample = now; Stop("Operation result missing"); return false; }
            if (!commitPercent.HasValue || double.IsNaN(commitPercent.Value) || double.IsInfinity(commitPercent.Value) || commitPercent.Value < 0)
            { _lastSample = now; _stoppedByCommit = true; Stop("System commit sample unavailable"); return false; }
            if (commitPercent.Value >= _options.CommitStopPercent)
            {
                bool ramValid = usagePercent.HasValue && availableMB.HasValue &&
                    !double.IsNaN(usagePercent.Value) && !double.IsInfinity(usagePercent.Value) && usagePercent.Value >= 0 && usagePercent.Value <= 100 &&
                    !double.IsNaN(availableMB.Value) && !double.IsInfinity(availableMB.Value) && availableMB.Value >= 0;
                if (State == PressureState.Normal && string.IsNullOrEmpty(EventId) && ramValid && usagePercent!.Value < _trigger)
                {
                    _explicitRequest = false;
                    _lastSample = now;
                    return false;
                }
                _explicitRequest = false;
                if (string.IsNullOrEmpty(EventId)) EventId = Guid.NewGuid().ToString("N");
                _stoppedByCommit = true;
                _lastSample = now;
                Stop("High system commit pressure; working set trim cannot resolve commit exhaustion");
                return false;
            }
            if (_stoppedByCommit && commitPercent.Value >= CommitRecoveryPercent)
            {
                _lastSample = now;
                if (State != PressureState.Stopped)
                    Stop("High system commit pressure; working set trim cannot resolve commit exhaustion");
                return false;
            }
            return Sample(now, usagePercent, availableMB);
        }

        public string DescribeShortReason(bool zh)
        {
            if (Reason.Contains("System commit sample unavailable"))
                return zh ? "無法讀取 Commit" : "commit sample unavailable";
            if (Reason.Contains("High system commit pressure"))
                return zh ? "系統 Commit 過高" : "high system commit";
            if (Reason.Contains("Recovery interrupted"))
                return zh ? "恢復過程被中斷" : "recovery interrupted";
            if (Reason.Contains("Event budget exhausted"))
                return zh ? "已達單次事件上限" : "event budget exhausted";
            if (Reason.Contains("No sustained improvement"))
                return zh ? "未見持續改善" : "no sustained improvement";
            if (Reason.Contains("Pressure worsened"))
                return zh ? "壓力持續升高" : "pressure worsened";
            if (Reason.Contains("Operation failed"))
                return zh ? "操作失敗" : "operation failed";
            if (_stoppedByCommit)
                return zh ? "系統 Commit 過高" : "high system commit";
            if (string.IsNullOrEmpty(Reason))
                return zh ? "保護機制啟動" : "safety guard";
            return zh ? "保護機制啟動" : Reason;
        }

        public string FormatReason(bool zh)
        {
            if (string.IsNullOrEmpty(Reason)) return "";
            if (!zh) return Reason;
            if (Reason.Contains("High system commit pressure"))
                return $"系統虛擬記憶體 (Commit) 過高（達 {_options.CommitStopPercent}% 上限），縮減工作集無法解決 Commit 耗盡，已暫停自動清理。建議關閉高耗用程式或檢查系統分頁檔設定。({Reason})";
            if (Reason.Contains("System commit sample unavailable"))
                return $"無法讀取系統 Commit 指標，已暫停自動清理。({Reason})";
            if (Reason.Contains("Event budget exhausted"))
                return $"本次高壓事件已達最大自動清理次數上限，等待 RAM 回落後自動恢復。({Reason})";
            if (Reason.Contains("No sustained improvement"))
                return $"清理後未觀察到持續的可用記憶體改善，已暫停重試。({Reason})";
            if (Reason.Contains("Pressure worsened"))
                return $"清理後記憶體壓力持續升高，已立即暫停重試。({Reason})";
            if (Reason.Contains("Operation failed"))
                return $"自動清理操作失敗，已暫停重試。({Reason})";
            if (Reason.Contains("Recovery interrupted"))
                return $"低壓恢復觀察期間記憶體再度升高，已暫停重試。({Reason})";
            if (Reason.Contains("Invalid sample or monotonic clock"))
                return $"記憶體取樣或系統時鐘異常，已暫停自動清理。({Reason})";
            if (Reason.Contains("Post-operation measurement unavailable"))
                return $"清理後無法讀取記憶體指標，已暫停重試。({Reason})";
            if (Reason.Contains("Policy state could not be saved"))
                return $"無法保存策略狀態檔案，已暫停自動清理。({Reason})";
            if (Reason.Contains("No eligible target"))
                return $"目前沒有可安全清理的背景目標，冷卻後再重試。({Reason})";
            if (Reason.Contains("Restart or state unavailable"))
                return $"程式重啟或狀態不可用，待記憶體低於門檻 30 秒後自動恢復。({Reason})";
            return Reason;
        }

        public void Complete(TimeSpan now, OperationOutcome outcome)
        {
            if (State != PressureState.Operating || !_lastSample.HasValue || now < _lastSample.Value) { Stop("Invalid operation completion"); return; }
            _lastSample = now;
            if (outcome == OperationOutcome.NotExecuted)
            {
                _rounds = Math.Max(0, _rounds - 1);
                State = PressureState.Sustained; _since = now;
                Reason = "No eligible target; retry after cooldown";
                return;
            }
            if (outcome != OperationOutcome.Success)
            {
                if (outcome == OperationOutcome.CommitPressure) _stoppedByCommit = true;
                Stop(outcome == OperationOutcome.Failure ? "Operation failed" : outcome == OperationOutcome.MeasurementUnavailable ? "Post-operation measurement unavailable" : outcome == OperationOutcome.CommitPressure ? "High system commit pressure after operation" : "Operation not executed");
                return;
            }
            State = PressureState.Observing; _since = now;
        }

        // Restart, corrupt or missing persisted state must never reset the guard silently.
        public void RestoreConservatively(TimeSpan? now = null)
        {
            // The prior monotonic origin is unknowable after restart or policy replacement.
            // Start a full cooldown at the current origin instead of shortening it.
            _lastAction = now ?? _lastSample ?? TimeSpan.Zero;
            Stop("Restart or state unavailable; recovery required");
        }
        public void PersistenceFailed() { Stop("Policy state could not be saved; recovery required"); }
        // Explicit user reset starts a new event; the last-action cooldown remains in force.
        public void Reset()
        {
            _explicitRequest = false;
            _stoppedByCommit = false;
            State = PressureState.Normal;
            Reason = "";
            _since = null;
            _rounds = 0;
            EventId = "";
            _observationMinimumImprovement = null;
        }
        private void Stop(string reason) { State = PressureState.Stopped; Reason = reason; _since = null; }
    }
}
