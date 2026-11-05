using System;
using System.IO;
using WinMemoryOpt.Core;

internal sealed class FakeManualBackend : IManualOperationBackend
{
    public int BatchCalls, StandbyCalls, ModifiedCalls, SystemCalls;
    public uint Status;
    public ManualBatchResult Batch = new ManualBatchResult();
    public ManualBatchResult TrimWorkingSets(System.Threading.CancellationToken token) { BatchCalls++; return Batch; }
    public uint PurgeStandbyList() { StandbyCalls++; return Status; }
    public uint FlushModifiedPageList() { ModifiedCalls++; return Status; }
    public uint PurgeSystemWorkingSets() { SystemCalls++; return Status; }
}

internal sealed class FakeAutomaticBackend : IAutomaticTargetBackend
{
    public int ForegroundReads, CandidateReads, Attempts, Mutations;
    public ForegroundIdentity? Foreground = new ForegroundIdentity { Pid = 1, Name = "front", StartTicks = 1 };
    public System.Collections.Generic.List<ProcessInfo> Candidates = new System.Collections.Generic.List<ProcessInfo>();
    public ForegroundIdentity? GetForeground() { ForegroundReads++; return Foreground; }
    public System.Collections.Generic.List<ProcessInfo> GetCandidates(int maximum) { CandidateReads++; return Candidates; }
    public TargetOutcome Apply(ProcessInfo target, ForegroundIdentity foreground, Func<string?> preflight, System.Threading.CancellationToken cancellation)
    {
        Attempts++;
        if (target.Id == foreground.Pid || MemoryHelper.IsProtectedProcessName(target.Name)) return TargetOutcome.Skipped;
        if (preflight() != null || cancellation.IsCancellationRequested) return TargetOutcome.Blocked;
        Mutations++;
        return TargetOutcome.Succeeded;
    }
}

internal static class Program
{
    private static void Check(bool result, string message) { if (!result) throw new Exception(message); }
    private static void Main()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinMemoryOpt-config-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "config.json");
        try
        {
            var fresh = AppConfig.LoadFrom(path);
            Check(!fresh.AutomaticEnabled && !File.Exists(path), "new configuration does not enable or write automatically");
            File.WriteAllText(path, "{\"Threshold\":100,\"Mode\":\"ModifiedPageList\",\"EventLogDays\":7,\"PollIntervalSeconds\":5}");
            var old = AppConfig.LoadFrom(path);
            Check(!old.AutomaticEnabled && old.Threshold == 100 && old.Mode == "ModifiedPageList" && old.LoadNotice.Length > 0, "legacy settings retained with explicit disable");
            old.AutomaticEnabled = true;
            Check(old.SaveTo(path), "atomic save");
            Check(AppConfig.LoadFrom(path).AutomaticEnabled, "enabled setting persists");
            old.AutomaticEnabled = false;
            Check(old.SaveTo(path) && !AppConfig.LoadFrom(path).AutomaticEnabled, "disabled setting persists");
            string validConfigBytes = File.ReadAllText(path);
            var invalidSave = new AppConfig { Threshold = 101 };
            Check(!invalidSave.SaveTo(path) && File.ReadAllText(path) == validConfigBytes, "invalid threshold cannot overwrite saved configuration");
            invalidSave.Threshold = 80; invalidSave.Policy.MaxTargets = 6;
            Check(!invalidSave.SaveTo(path) && File.ReadAllText(path) == validConfigBytes, "invalid policy cannot overwrite saved configuration");
            foreach (string invalid in new[] { "{", "{\"AutomaticEnabled\":\"true\"}", "{\"AutomaticEnabled\":true,\"PollIntervalSeconds\":0}", "{\"AutomaticEnabled\":true,\"Threshold\":101}", "{\"AutomaticEnabled\":true,\"Mode\":\"unknown\"}" })
            {
                File.WriteAllText(path, invalid);
                var config = AppConfig.LoadFrom(path);
                Check(!config.AutomaticEnabled && File.ReadAllText(path) == invalid, "invalid settings preserved and automatic mode disabled");
            }
            Check(!fresh.SaveTo(dir), "write failure is reported");
            File.WriteAllText(path, "{\"AutomaticEnabled\":true,\"Policy\":{\"MaxRounds\":1,\"PressureSeconds\":60}}");
            var customConfig = AppConfig.LoadFrom(path);
            Check(customConfig.AutomaticEnabled && customConfig.Policy.MaxRounds == 1 && customConfig.Policy.PressureSeconds == 60 && customConfig.Policy.CooldownSeconds == 300, "custom policy with defaults");
            foreach (string invalidPolicy in new[] { "{\"MaxRounds\":0}", "{\"MaxTargets\":6}", "{\"CooldownSeconds\":\"300\"}", "{\"CommitStopPercent\":91}" })
            {
                File.WriteAllText(path, "{\"AutomaticEnabled\":true,\"Policy\":" + invalidPolicy + "}");
                Check(!AppConfig.LoadFrom(path).AutomaticEnabled, "invalid policy disables automatic operation");
            }
            string gatePath = Path.Combine(dir, "gate.json");
            var gate = new AutomationGate(gatePath);
            var gateConfig = new AppConfig();
            Check(!gate.IsEnabled(), "missing gate disables automatic operation");
            Check(gate.TrySet(gateConfig, path, true) && gate.IsEnabled() && AppConfig.LoadFrom(path).AutomaticEnabled, "enable requires both durable records");
            Check(gate.TrySet(gateConfig, dir, false) && !gate.IsEnabled(), "gate disables when config write fails");
            Check(gate.TrySet(gateConfig, path, true), "re-enable after gate failure case");
            var brokenGate = new AutomationGate(dir);
            Check(brokenGate.TrySet(gateConfig, path, false) && !AppConfig.LoadFrom(path).AutomaticEnabled, "config disables when gate write fails");
            Check(!brokenGate.TrySet(gateConfig, path, true) && !AppConfig.LoadFrom(path).AutomaticEnabled, "enable gate failure rolls config back");
            File.WriteAllText(gatePath, "{\"Version\":1,\"Enabled\":\"true\"}");
            Check(!gate.IsEnabled(), "invalid gate fails closed");
            Check(!AppConfig.ApplyGate(new AppConfig { AutomaticEnabled = true }, gate).AutomaticEnabled, "invalid gate prevents enabled config from starting");
            Check(gate.TryWrite(true) && AppConfig.ApplyGate(new AppConfig { AutomaticEnabled = true }, gate).AutomaticEnabled, "both records permit explicit enable");
            Check(!AppConfig.ApplyGate(new AppConfig { AutomaticEnabled = false }, gate).AutomaticEnabled, "disabled config overrides enabled gate");
            var lockedEnableConfig = new AppConfig { AutomaticEnabled = false };
            Check(lockedEnableConfig.SaveTo(path) && gate.TryWrite(true), "stale enabled gate fixture");
            using (var lockedGate = new FileStream(gatePath, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!gate.TrySet(lockedEnableConfig, path, true) && !lockedEnableConfig.AutomaticEnabled && !AppConfig.LoadFrom(path).AutomaticEnabled,
                    "failed gate invalidation does not write enabled config over stale enabled gate");
            int configWrites = 0;
            var interruptedEnable = new AutomationGate(gatePath,
                enabled => !enabled && gate.TryWrite(false),
                (config, configPath) => ++configWrites == 1 && config.SaveTo(configPath));
            Check(!interruptedEnable.TrySet(lockedEnableConfig, path, true) && configWrites == 2 && AppConfig.LoadFrom(path).AutomaticEnabled &&
                !gate.IsEnabled() && !AppConfig.ApplyGate(AppConfig.LoadFrom(path), gate).AutomaticEnabled,
                "final gate and rollback failure retain durable disable across restart");
            string journalPath = Path.Combine(dir, "pressure-state.json");
            var journal = new PolicyJournal(journalPath);
            Check(journal.TryRead(out var missing) && missing == null, "missing journal");
            var policy = new PressurePolicy(80, 70);
            policy.RestoreConservatively();
            Check(journal.TryWrite(policy) && journal.TryRead(out var saved) && saved != null && saved.State == "Stopped", "journal round trip");
            var eventPolicy = new PressurePolicy(80, 70);
            eventPolicy.Sample(TimeSpan.Zero, 90, 100);
            Check(journal.TryWrite(eventPolicy) && journal.TryRead(out var eventRecord) && eventRecord != null && eventRecord.EventId == eventPolicy.EventId, "event ID persists in journal");
            foreach (string invalidJournal in new[] {
                "{\"Version\":99}",
                "{\"State\":\"Normal\",\"Reason\":\"\",\"Rounds\":0,\"RecordedUtc\":\"2026-10-28T00:00:00Z\"}",
                "{\"Version\":1,\"State\":\"Normal\",\"Reason\":\"\",\"RecordedUtc\":\"2026-10-28T00:00:00Z\"}",
                "{\"Version\":1,\"State\":\"Bogus\",\"Reason\":\"\",\"Rounds\":0,\"RecordedUtc\":\"2026-10-28T00:00:00Z\"}"
            })
            {
                File.WriteAllText(journalPath, invalidJournal);
                Check(!journal.TryRead(out _), "incomplete or invalid journal rejected");
            }
            Check(!new PolicyJournal(dir).TryWrite(policy), "journal write failure reported");
            policy.PersistenceFailed();
            Check(policy.State == PressureState.Stopped && policy.Reason.Contains("could not be saved"), "persistence failure stops operations");
            var integrationPolicy = new PressurePolicy(80, 70);
            for (int t = 0; t < 30; t += 5) integrationPolicy.Sample(TimeSpan.FromSeconds(t), 90, 100);
            Check(integrationPolicy.Sample(TimeSpan.FromSeconds(30), 90, 100), "integration action due");
            int fakeNativeCalls = 0;
            using (var rejected = AutomaticActionGuard.TryBegin(
                () => { bool savedState = new PolicyJournal(dir).TryWrite(integrationPolicy); if (!savedState) integrationPolicy.PersistenceFailed(); return savedState; },
                OperationCoordinator.TryAcquire,
                () => integrationPolicy.Complete(TimeSpan.FromSeconds(30), OperationOutcome.NotExecuted)))
            {
                if (rejected != null) fakeNativeCalls++;
            }
            Check(fakeNativeCalls == 0 && integrationPolicy.State == PressureState.Stopped, "failed journal write prevents simulated native operation");
            var query = EventLogAnalyzer.BuildQuery(new DateTime(2026, 10, 28, 12, 0, 0, DateTimeKind.Utc), 7);
            Check(query.Contains("@SystemTime>='2026-10-21T12:00:00.0000000Z'") && query.Contains("@SystemTime<='2026-10-28T12:00:00.0000000Z'") && query.Contains("EventID=2004"), "event query bounds UTC interval and uses correct event id");
            var noEvents = EventLogAnalyzer.AnalyzeFrom(() => 0);
            Check(noEvents.Success && noEvents.WarningsCount == 0, "empty event result is successful");
            var eventFailure = EventLogAnalyzer.AnalyzeFrom(() => throw new UnauthorizedAccessException("denied"));
            Check(!eventFailure.Success && eventFailure.Error.Length > 0, "event failure differs from no events");
            Check(!EventLogAnalyzer.AnalyzeFrom(() => -1).Success, "invalid event count rejected");
            string focusPath = Path.Combine(dir, "focus.json");
            var focusJournal = new FocusJournal(focusPath);
            Check(focusJournal.TryRead(out var initialFocus) && initialFocus != null && initialFocus.Count == 0, "missing focus journal");
            long realStartTicks = new DateTime(2026, 10, 28, 0, 0, 0, DateTimeKind.Utc).Ticks;
            var entries = new System.Collections.Generic.List<FocusSnapshot> { new FocusSnapshot { Pid = 123, StartUtcTicks = realStartTicks, Priority = (int)System.Diagnostics.ProcessPriorityClass.AboveNormal, ControlMask = 1, StateMask = 0 } };
            string legacyFocus = "[{\"Pid\":123,\"StartUtcTicks\":123456,\"Priority\":32768,\"ControlMask\":1,\"StateMask\":0}]";
            File.WriteAllText(focusPath, legacyFocus);
            Check(focusJournal.TryRead(out var legacy) && legacy != null && legacy.Count == 1, "legacy focus journal accepted");
            foreach (string invalidFocus in new[] {
                "[{\"Pid\":123,\"StartUtcTicks\":123456,\"Priority\":32768}]",
                "{\"Version\":2,\"Entries\":[]}",
                "{\"Version\":1,\"Entries\":[{\"Pid\":123,\"StartUtcTicks\":123456,\"Priority\":32768,\"ControlMask\":0,\"StateMask\":1}]}",
                "[{\"Pid\":123,\"StartUtcTicks\":123456,\"Priority\":32768,\"ControlMask\":1,\"StateMask\":0},{\"Pid\":123,\"StartUtcTicks\":123456,\"Priority\":64,\"ControlMask\":1,\"StateMask\":1}]",
                "[{\"Pid\":\"123\",\"StartUtcTicks\":123456,\"Priority\":32768,\"ControlMask\":1,\"StateMask\":0}]"
            })
            {
                File.WriteAllText(focusPath, invalidFocus);
                Check(!focusJournal.TryRead(out _) && File.ReadAllText(focusPath) == invalidFocus, "invalid focus record rejected and preserved");
            }
            string existingRecord = File.ReadAllText(focusPath);
            var duplicateEntries = new System.Collections.Generic.List<FocusSnapshot> { entries[0], entries[0] };
            Check(!focusJournal.TryWrite(duplicateEntries) && File.ReadAllText(focusPath) == existingRecord, "duplicate focus identity cannot overwrite journal");
            int fakeChanges = 0;
            var transaction = FocusTransaction.Run(() => focusJournal.TryWrite(entries), () => { fakeChanges++; return true; }, () => throw new InvalidOperationException("priority"), () => false);
            Check(transaction == FocusTransactionResult.ApplyFailedPending && fakeChanges == 1, "partial failure retained");
            Check(new FocusJournal(focusPath).TryRead(out var reopened) && reopened != null && reopened.Count == 1 && reopened[0].Priority == (int)System.Diagnostics.ProcessPriorityClass.AboveNormal && reopened[0].StartUtcTicks == realStartTicks, "focus state survives restart");
            int restorePriorityCalls = 0;
            Check(!FocusRestore.Run(() => false, () => { restorePriorityCalls++; return true; }, () => focusJournal.TryWrite(new System.Collections.Generic.List<FocusSnapshot>())) && restorePriorityCalls == 1, "partial restore leaves journal");
            Check(focusJournal.TryRead(out var stillPending) && stillPending != null && stillPending.Count == 1, "pending record survives partial restore");
            Check(FocusRestore.Run(() => true, () => true, () => focusJournal.TryWrite(new System.Collections.Generic.List<FocusSnapshot>())), "complete restore commits removal");
            Check(focusJournal.TryRead(out var cleared) && cleared != null && cleared.Count == 0, "completed restore clears record");
            var recoveryEntries = new System.Collections.Generic.List<FocusSnapshot>();
            foreach (int pid in new[] { 201, 202, 203, 204 })
                recoveryEntries.Add(new FocusSnapshot { Pid = pid, StartUtcTicks = realStartTicks, Priority = (int)System.Diagnostics.ProcessPriorityClass.AboveNormal, ControlMask = 1, StateMask = 0 });
            Check(focusJournal.TryWrite(recoveryEntries), "recovery integration fixture written");
            int calls = 0;
            var recovery = new FocusRecovery(focusPath, snapshot => {
                calls++;
                if (snapshot.Pid == 201) return FocusRestoreStatus.GoneOrReused;
                if (snapshot.Pid == 202) return FocusRestoreStatus.Restored;
                if (snapshot.Pid == 203) return FocusRestoreStatus.Failed;
                throw new InvalidOperationException("simulated inaccessible process");
            }, (level, message) => { });
            Check(recovery.JournalReadable && recovery.Pending == 4 && recovery.RestoreAll() == 2 && calls == 4 && recovery.Pending == 2, "recovery removes gone or restored entries and retains failed or inaccessible entries");
            Check(focusJournal.TryRead(out var pendingRecovery) && pendingRecovery != null && pendingRecovery.Count == 2 && pendingRecovery.Exists(x => x.Pid == 203) && pendingRecovery.Exists(x => x.Pid == 204), "failed recovery survives journal restart");
            var retry = new FocusRecovery(focusPath, snapshot => FocusRestoreStatus.Restored, (level, message) => { });
            Check(retry.Pending == 2 && retry.RestoreAll() == 2 && retry.Pending == 0 && focusJournal.TryRead(out var retried) && retried != null && retried.Count == 0, "restart retries and commits pending recovery");
            Check(focusJournal.TryWrite(entries), "write failure fixture created");
            var lockedRecovery = new FocusRecovery(focusPath, snapshot => FocusRestoreStatus.Restored, (level, message) => { });
            using (var lockedJournal = new FileStream(focusPath, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(lockedRecovery.RestoreAll() == 0 && lockedRecovery.Pending == 1, "journal replacement failure retains restored entry in memory");
            Check(focusJournal.TryRead(out var lockedPending) && lockedPending != null && lockedPending.Count == 1, "journal replacement failure retains durable entry");
            Check(lockedRecovery.RestoreAll() == 1 && lockedRecovery.Pending == 0 && focusJournal.TryRead(out var unlocked) && unlocked != null && unlocked.Count == 0, "restoration retries after journal becomes writable");
            Check(focusJournal.TryWrite(entries), "unknown restoration status fixture created");
            var unknownRecovery = new FocusRecovery(focusPath, snapshot => (FocusRestoreStatus)999, (level, message) => { });
            Check(unknownRecovery.RestoreAll() == 0 && unknownRecovery.Pending == 1 && focusJournal.TryRead(out var unknownPending) && unknownPending != null && unknownPending.Count == 1,
                "unknown restoration status retains durable recovery entry");
            File.WriteAllText(focusPath, "{");
            calls = 0;
            var corruptRecovery = new FocusRecovery(focusPath, snapshot => { calls++; return FocusRestoreStatus.Restored; }, (level, message) => { });
            Check(!corruptRecovery.JournalReadable && corruptRecovery.RestoreAll() == 0 && calls == 0 && File.ReadAllText(focusPath) == "{", "corrupt recovery journal blocks restore and remains unchanged");
            var badFocus = new FocusJournal(dir);
            fakeChanges = 0;
            Check(FocusTransaction.Run(() => badFocus.TryWrite(entries), () => { fakeChanges++; return true; }, () => fakeChanges++, () => true) == FocusTransactionResult.JournalFailed && fakeChanges == 0, "journal failure blocks focus changes");
            File.WriteAllText(focusPath, "{");
            Check(!focusJournal.TryRead(out _), "corrupt focus journal rejected");
            var fakeApi = new FakeManualBackend { Status = 0xC0000022 };
            var samples = new System.Collections.Generic.Queue<PhysicalMemorySample?>();
            samples.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 50 * 1048576UL));
            samples.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 40 * 1048576UL));
            string manualLog = "";
            var optimizer = new MemoryOptimizer(new AppConfig(), fakeApi, () => samples.Dequeue(), (level, message) => manualLog = message);
            var deniedNt = optimizer.InvokeMemoryRelease("SystemStandbyList");
            Check(fakeApi.StandbyCalls == 1 && fakeApi.ModifiedCalls == 0 && fakeApi.SystemCalls == 0 && fakeApi.BatchCalls == 0, "only requested manual API invoked");
            Check(deniedNt.Outcome == ApiOutcome.Failure && deniedNt.AvailableChangeMB == -10 && deniedNt.Details.Contains("C0000022"), "NT failure and negative measurement preserved");
            Check(manualLog.Contains("Manual mode=SystemStandbyList") && manualLog.Contains("RAM before: available bytes=52428800") &&
                manualLog.Contains("RAM after: available bytes=41943040") && manualLog.Contains("C0000022"), "manual log retains mode, raw before and after RAM, and API failure");
            var throwingSamplesBackend = new FakeManualBackend();
            int measurementWarnings = 0;
            var throwingSamplesOptimizer = new MemoryOptimizer(new AppConfig(), throwingSamplesBackend,
                () => throw new InvalidOperationException("sample failure"),
                (level, message) => { if (level == "WARN" && message.Contains("measurement unavailable")) measurementWarnings++; });
            var unavailableMeasurement = throwingSamplesOptimizer.InvokeMemoryRelease("SystemStandbyList");
            Check(throwingSamplesBackend.StandbyCalls == 1 && unavailableMeasurement.Outcome == ApiOutcome.Success && unavailableMeasurement.AvailableChangeMB == null && measurementWarnings == 2 && unavailableMeasurement.Details.Contains("effect cannot be determined"), "sampler exceptions do not misreport a successful manual API as failed or measured");
            var cancelDuringMeasurement = new System.Threading.CancellationTokenSource();
            var cancelMeasurementBackend = new FakeManualBackend();
            var cancelMeasurementOptimizer = new MemoryOptimizer(new AppConfig(), cancelMeasurementBackend,
                () => { cancelDuringMeasurement.Cancel(); return null; }, (level, message) => { });
            Check(cancelMeasurementOptimizer.InvokeMemoryRelease("SystemStandbyList", cancelDuringMeasurement.Token).Outcome == ApiOutcome.NotExecuted && cancelMeasurementBackend.StandbyCalls == 0,
                "cancellation during pre-operation measurement prevents manual system API call");
            fakeApi.Batch = new ManualBatchResult { Succeeded = 1, Failed = 1 };
            samples.Enqueue(null);
            samples.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 40 * 1048576UL));
            var partialManual = optimizer.InvokeMemoryRelease("ProcessWorkingSet");
            Check(partialManual.Outcome == ApiOutcome.PartialSuccess && partialManual.AvailableChangeMB == null && partialManual.UsageBefore == null && fakeApi.BatchCalls == 1, "partial API result with unavailable measurement");
            samples.Enqueue(null); samples.Enqueue(null);
            var unknownMode = optimizer.InvokeMemoryRelease("unknown");
            Check(unknownMode.Outcome == ApiOutcome.NotExecuted && fakeApi.BatchCalls == 1 && fakeApi.StandbyCalls == 1, "unknown mode does not call backend");
            var cancelManual = new System.Threading.CancellationTokenSource(); cancelManual.Cancel();
            var cancelledManual = optimizer.InvokeMemoryRelease("ModifiedPageList", cancelManual.Token);
            Check(cancelledManual.Outcome == ApiOutcome.NotExecuted && fakeApi.ModifiedCalls == 0, "cancel before manual call");
            samples.Clear(); fakeApi.Status = 0;
            samples.Enqueue(null); samples.Enqueue(null);
            Check(optimizer.InvokeMemoryRelease("ModifiedPageList").Outcome == ApiOutcome.Success && fakeApi.ModifiedCalls == 1 && fakeApi.SystemCalls == 0, "modified list uses only its backend");
            samples.Enqueue(null); samples.Enqueue(null);
            Check(optimizer.InvokeMemoryRelease("SystemWorkingSets").Outcome == ApiOutcome.Success && fakeApi.SystemCalls == 1, "system working sets uses only its backend");
            fakeApi.Batch = new ManualBatchResult { Succeeded = 0, Failed = 0, Skipped = 3 };
            samples.Enqueue(null); samples.Enqueue(null);
            Check(optimizer.InvokeMemoryRelease("Auto").Outcome == ApiOutcome.NotExecuted, "all skipped manual targets are not success");
            var fakeAuto = new FakeAutomaticBackend();
            fakeAuto.Candidates.Add(new ProcessInfo { Id = 1, Name = "front" });
            fakeAuto.Candidates.Add(new ProcessInfo { Id = 2, Name = "svchost" });
            fakeAuto.Candidates.Add(new ProcessInfo { Id = 3, Name = "target" });
            fakeAuto.Candidates.Add(new ProcessInfo { Id = 4, Name = "next" });
            var autoRam = new System.Collections.Generic.Queue<PhysicalMemorySample?>();
            var autoCommit = new System.Collections.Generic.Queue<CommitSample?>();
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL));
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL));
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 30 * 1048576UL));
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 30 * 1048576UL));
            autoCommit.Enqueue(CommitMetrics.FromPages(50, 100, 1048576));
            autoCommit.Enqueue(CommitMetrics.FromPages(50, 100, 1048576));
            autoCommit.Enqueue(CommitMetrics.FromPages(50, 100, 1048576));
            autoCommit.Enqueue(new CommitSample { CommittedMB = 55, LimitMB = 100, UsagePercent = 55 });
            string partialAutoLog = "";
            var autoOptimizer = new MemoryOptimizer(new AppConfig(), automaticBackend: fakeAuto,
                automaticRamSampler: () => autoRam.Dequeue(), automaticCommitSampler: () => autoCommit.Dequeue(), automaticLog: (level, message) => partialAutoLog = message);
            var partialAuto = autoOptimizer.InvokeDecisionEngine(eventId: "test-event", round: 2);
            Check(fakeAuto.Attempts == 4 && fakeAuto.Mutations == 1 && partialAuto.Outcome == OperationOutcome.Failure && partialAuto.AvailableChangeMB == 20, "protected targets skipped and stale pressure stops partial batch");
            Check(partialAutoLog.Contains("event=test-event; round=2") && partialAutoLog.Contains("RAM before: available bytes=10485760") && partialAutoLog.Contains("RAM after: available bytes=31457280") && partialAutoLog.Contains("commit after: committed MB=55") && partialAutoLog.Contains("blocked=True"), "automatic log retains event, round, RAM, commit and blocked result");
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL));
            autoCommit.Enqueue(null);
            var unknownAuto = autoOptimizer.InvokeDecisionEngine();
            Check(unknownAuto.Outcome == OperationOutcome.NotExecuted && fakeAuto.Mutations == 1 && fakeAuto.CandidateReads == 1, "missing commit blocks before process enumeration");
            autoRam.Enqueue(PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL));
            autoCommit.Enqueue(CommitMetrics.FromPages(90, 100, 1048576));
            Check(autoOptimizer.InvokeDecisionEngine().Outcome == OperationOutcome.NotExecuted && fakeAuto.Mutations == 1, "commit pressure blocks backend");
            var exceptionBackend = new FakeAutomaticBackend();
            exceptionBackend.Candidates.Add(new ProcessInfo { Id = 9, Name = "target" });
            var initialException = new MemoryOptimizer(new AppConfig(), automaticBackend: exceptionBackend,
                automaticRamSampler: () => throw new InvalidOperationException("ram"),
                automaticCommitSampler: () => CommitMetrics.FromPages(50, 100, 1048576), automaticLog: (level, message) => { });
            Check(initialException.InvokeDecisionEngine().Outcome == OperationOutcome.NotExecuted && exceptionBackend.CandidateReads == 0, "initial sampling exception blocks all automatic targets");
            int ramReads = 0;
            string autoLog = "";
            var afterException = new MemoryOptimizer(new AppConfig(), automaticBackend: exceptionBackend,
                automaticRamSampler: () => { if (++ramReads == 3) throw new InvalidOperationException("after"); return PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL); },
                automaticCommitSampler: () => CommitMetrics.FromPages(50, 100, 1048576), automaticLog: (level, message) => autoLog += message);
            var unmeasuredAuto = afterException.InvokeDecisionEngine();
            Check(exceptionBackend.Mutations == 1 && unmeasuredAuto.ApiOutcome == OperationOutcome.Success && unmeasuredAuto.Outcome == OperationOutcome.MeasurementUnavailable && unmeasuredAuto.AvailableChangeMB == null && autoLog.Contains("API result: Success"), "post-operation sampling exception preserves API result and stops policy");
            int commitReads = 0;
            var highCommitAfter = new MemoryOptimizer(new AppConfig(), automaticBackend: exceptionBackend,
                automaticRamSampler: () => PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL),
                automaticCommitSampler: () => CommitMetrics.FromPages((ulong)(++commitReads == 3 ? 95 : 50), 100, 1048576), automaticLog: (level, message) => { });
            var highAfterResult = highCommitAfter.InvokeDecisionEngine();
            Check(highAfterResult.ApiOutcome == OperationOutcome.Success && highAfterResult.Outcome == OperationOutcome.CommitPressure,
                "post-operation commit pressure stops policy without changing API success");
            var invalidCommit = new MemoryOptimizer(new AppConfig(), automaticBackend: exceptionBackend,
                automaticRamSampler: () => PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL),
                automaticCommitSampler: () => new CommitSample { CommittedMB = 95, LimitMB = 100, UsagePercent = 10 }, automaticLog: (level, message) => { });
            int mutationsBeforeInvalidCommit = exceptionBackend.Mutations;
            Check(invalidCommit.InvokeDecisionEngine().Outcome == OperationOutcome.NotExecuted && exceptionBackend.Mutations == mutationsBeforeInvalidCommit,
                "inconsistent commit percentage cannot be treated as low pressure");
            var unavailablePolicy = new PressurePolicy(80, 70);
            for (int t = 0; t <= 30; t += 5) unavailablePolicy.Sample(TimeSpan.FromSeconds(t), 90, 10);
            unavailablePolicy.Complete(TimeSpan.FromSeconds(30), unmeasuredAuto.Outcome);
            Check(unavailablePolicy.State == PressureState.Stopped && unavailablePolicy.Reason.Contains("measurement unavailable"), "unavailable post-operation measurement stops policy with specific reason");
            string testLog = Path.Combine(dir, "test.log");
            var snapshotConfig = new AppConfig();
            snapshotConfig.Policy.MaxTargets = 1;
            var snapshotBackend = new FakeAutomaticBackend();
            snapshotBackend.Candidates.Add(new ProcessInfo { Id = 21, Name = "first" });
            snapshotBackend.Candidates.Add(new ProcessInfo { Id = 22, Name = "second" });
            var snapshotOptimizer = new MemoryOptimizer(snapshotConfig, automaticBackend: snapshotBackend,
                automaticRamSampler: () => { snapshotConfig.Policy.MaxTargets = 5; return PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL); },
                automaticCommitSampler: () => CommitMetrics.FromPages(50, 100, 1048576), automaticLog: (level, message) => { });
            Check(snapshotOptimizer.InvokeDecisionEngine().ApiOutcome == OperationOutcome.Success && snapshotBackend.Mutations == 1,
                "policy mutation during sampling cannot expand current batch target budget");
            MemoryOptimizer? thresholdSnapshot = null;
            var thresholdBackend = new FakeAutomaticBackend();
            thresholdBackend.Candidates.Add(new ProcessInfo { Id = 23, Name = "target" });
            thresholdSnapshot = new MemoryOptimizer(new AppConfig { Threshold = 95 }, automaticBackend: thresholdBackend,
                automaticRamSampler: () => { thresholdSnapshot!.Threshold = 1; return PhysicalMemorySample.FromBytes(100 * 1048576UL, 10 * 1048576UL); },
                automaticCommitSampler: () => CommitMetrics.FromPages(50, 100, 1048576), automaticLog: (level, message) => { });
            Check(thresholdSnapshot.InvokeDecisionEngine().Outcome == OperationOutcome.NotExecuted && thresholdBackend.Mutations == 0,
                "threshold mutation during sampling cannot lower current batch trigger");
            Check(AppLogger.TryWrite(testLog, "INFO", "test") && File.ReadAllText(testLog).Contains("test"), "log write succeeds");
            Check(!AppLogger.TryWrite(dir, "INFO", "test"), "log write failure reported");
            string firstRotation = Path.Combine(dir, "first-rotation.log");
            File.WriteAllText(firstRotation, new string('a', 2 * 1024 * 1024 + 1));
            Check(AppLogger.TryWrite(firstRotation, "INFO", "first rotated entry") &&
                new FileInfo(firstRotation + ".bak").Length == 2 * 1024 * 1024 + 1 && File.ReadAllText(firstRotation).Contains("first rotated entry"),
                "first rotation creates backup and writes a new log");
            string rotationLog = Path.Combine(dir, "rotation.log");
            File.WriteAllText(rotationLog, new string('x', 2 * 1024 * 1024 + 1));
            File.WriteAllText(rotationLog + ".bak", "previous backup");
            using (var lockedBackup = new FileStream(rotationLog + ".bak", FileMode.Open, FileAccess.Read, FileShare.None))
                Check(!AppLogger.TryWrite(rotationLog, "INFO", "new entry"), "locked rotation backup reports failure");
            Check(File.ReadAllText(rotationLog + ".bak") == "previous backup" && new FileInfo(rotationLog).Length == 2 * 1024 * 1024 + 1,
                "failed rotation preserves current and backup logs");
            Check(AppLogger.TryWrite(rotationLog, "INFO", "new entry") && File.ReadAllText(rotationLog).Contains("new entry") &&
                new FileInfo(rotationLog + ".bak").Length == 2 * 1024 * 1024 + 1, "successful rotation replaces backup and starts new log");
            Console.WriteLine("Configuration, policy and focus journal, event analysis and log tests passed");
        }
        finally { Directory.Delete(dir, true); }
    }
}
