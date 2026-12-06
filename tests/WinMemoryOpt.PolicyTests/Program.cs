using System;
using WinMemoryOpt.Core;

static class Program
{
    static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    static TimeSpan T(int seconds) => TimeSpan.FromSeconds(seconds);
    static void Main()
    {
        var options = new PressurePolicyOptions { MaxRounds = 1, MaxTargets = 2, PressureSeconds = 60, ObservationSeconds = 150, RecoverySeconds = 360, CooldownSeconds = 400, MinimumImprovementMB = 40, CommitStopPercent = 85 };
        Check(options.IsValid(), "valid conservative policy options");
        var customized = new PressurePolicy(80, 70, options);
        options.PressureSeconds = 30; // Active policy must not change with the config object.
        for (int t = 0; t < 60; t += 5) Check(!customized.Sample(T(t), 90, 100), "custom pressure duration");
        Check(customized.Sample(T(60), 90, 100), "custom pressure duration reached");
        customized.Complete(T(60), OperationOutcome.Success);
        for (int t = 65; t <= 210; t += 5) customized.Sample(T(t), 90, 145);
        Check(customized.State == PressureState.Stopped && customized.Rounds == 1, "custom round cap");
        Check(!new PressurePolicyOptions { MaxRounds = 0 }.IsValid() && !new PressurePolicyOptions { MaxTargets = 6 }.IsValid() &&
              !new PressurePolicyOptions { CooldownSeconds = 0 }.IsValid() && !new PressurePolicyOptions { CommitStopPercent = 100 }.IsValid(), "unsafe options rejected");
        var p = new PressurePolicy(80, 70);
        var changedThreshold = new PressurePolicy(80, 70);
        changedThreshold.ChangeThreshold(60);
        Check(changedThreshold.Sample(T(0), 66, 100), "explicit threshold application acts on current pressure immediately");
        changedThreshold.Complete(T(0), OperationOutcome.Failure);
        changedThreshold.ChangeThreshold(50);
        Check(changedThreshold.Sample(T(5), 66, 100), "explicit new request overrides prior automatic stop");
        changedThreshold.Complete(T(5), OperationOutcome.Failure);
        for (int t = 10; t <= 600; t += 5) Check(!changedThreshold.Sample(T(t), 66, 100), "failed explicit request cannot loop automatically");
        Check(!p.Sample(T(0), 90, 100), "first sample");
        string eventId = p.EventId;
        Check(Guid.TryParseExact(eventId, "N", out _), "event ID created");
        for (int t = 5; t < 30; t += 5) p.Sample(T(t), 90, 100);
        Check(p.Sample(T(30), 90, 100), "sustained pressure");
        p.Complete(T(30), OperationOutcome.Success);
        for (int t = 35; t < 150; t += 5) p.Sample(T(t), 90, 100);
        Check(!p.Sample(T(150), 90, 100), "no improvement");
        Check(p.State == PressureState.Stopped && p.Rounds == 1 && p.EventId == eventId, "event ID remains through stop");
        for (int i = 151; i < 3600; i += 5) Check(!p.Sample(T(i), 99, 50), "no unbounded retries");
        for (int t = 3600; t <= 3900; t += 5) p.Sample(T(t), 60, 500);
        Check(p.State == PressureState.Normal && p.EventId == "", "recovery closes event");
        p.Sample(T(3901), 90, 100); for (int t = 3906; t < 3931; t += 5) p.Sample(T(t), 90, 100); Check(p.Sample(T(3931), 90, 100), "new event");
        Check(p.EventId.Length > 0 && p.EventId != eventId, "new event gets distinct ID");
        p.Complete(T(3931), OperationOutcome.Failure);
        Check(p.State == PressureState.Stopped, "failure stops");
        var bounded = new PressurePolicy(80, 70);
        int actions = 0;
        for (int t = 0; t <= 900; t += 5)
        {
            double available = t <= 30 ? 100 : t <= 330 ? 140 : 180;
            if (bounded.Sample(T(t), 80, available))
            {
                actions++;
                bounded.Complete(T(t), OperationOutcome.Success);
            }
        }
        Check(actions == 2 && bounded.Rounds == 2 && bounded.State == PressureState.Stopped, "event round cap under prolonged pressure");
        var boundedCallsPolicy = new PressurePolicy(80, 70);
        int totalTargets = 0, totalNativeAttempts = 0, totalRounds = 0;
        for (int t = 0; t <= 900; t += 5)
        {
            double available = t <= 30 ? 100 : t <= 330 ? 140 : 180;
            if (!boundedCallsPolicy.Sample(T(t), 80, available)) continue;
            totalRounds++;
            var round = AutomaticBatch.Run(new[] { 1, 2, 3, 4, 5, 6, 7 }, PressurePolicy.MaximumTargetsPerRound, default,
                target => { totalTargets++; totalNativeAttempts++; return TargetOutcome.Succeeded; });
            boundedCallsPolicy.Complete(T(t), round.ToOperationOutcome());
        }
        Check(totalRounds == 2 && totalTargets == 10 && totalNativeAttempts == 10 && boundedCallsPolicy.State == PressureState.Stopped,
            "full event simulation enforces two rounds and five single-call targets per round");
        var transient = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5)
            if (transient.Sample(T(t), 90, 100)) transient.Complete(T(t), OperationOutcome.Success);
        for (int t = 35; t <= 145; t += 5) transient.Sample(T(t), 90, t == 100 ? 200 : 100);
        transient.Sample(T(150), 90, 100);
        Check(transient.State == PressureState.Stopped, "temporary improvement does not pass observation");
        var observation = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5)
            if (observation.Sample(T(t), 90, 100)) observation.Complete(T(t), OperationOutcome.Success);
        for (int t = 35; t < 150; t += 5) observation.Sample(T(t), 90, t == 100 ? 100 : 140);
        observation.Sample(T(150), 90, 140);
        Check(observation.State == PressureState.Stopped && observation.Reason.Contains("No sustained") && observation.MinimumObservedImprovementMB == 0, "a dip within observation is recorded and is not sustained improvement");
        var worsening = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5)
            if (worsening.Sample(T(t), 90, 100)) worsening.Complete(T(t), OperationOutcome.Success);
        worsening.Sample(T(35), 91, 140);
        Check(worsening.State == PressureState.Stopped && worsening.Reason.Contains("worsened"), "worsening pressure stops immediately");
        var q = new PressurePolicy(80, 70); q.RestoreConservatively();
        Check(!q.Sample(T(0), 99, 50), "restart protection");
        q.Reset(); Check(!q.Sample(T(1), 99, 50), "reset does not immediately operate under pressure");
        for (int t = 6; t < 301; t += 5) Check(!q.Sample(T(t), 99, 50), "reset preserves startup cooldown");
        Check(q.Sample(T(301), 99, 50), "explicit reset permits a new event after cooldown");
        var resetCooldown = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5) if (resetCooldown.Sample(T(t), 90, 100)) resetCooldown.Complete(T(t), OperationOutcome.Failure);
        resetCooldown.Reset();
        for (int t = 35; t < 330; t += 5) Check(!resetCooldown.Sample(T(t), 90, 100), "reset preserves cooldown");
        Check(resetCooldown.Sample(T(330), 90, 100), "new event starts after retained cooldown");
        var longCooldown = new PressurePolicy(80, 70, new PressurePolicyOptions { CooldownSeconds = 600 });
        longCooldown.RestoreConservatively(T(1000));
        longCooldown.Reset();
        for (int t = 1000; t < 1600; t += 5) Check(!longCooldown.Sample(T(t), 90, 100), "restart or replacement preserves full configured cooldown");
        Check(longCooldown.Sample(T(1600), 90, 100), "full configured cooldown elapsed");
        var r = new PressurePolicy(80, 70); r.Sample(T(0), 90, 100); r.Sample(T(1), null, null);
        Check(r.State == PressureState.Stopped, "invalid sample");
        var s = new PressurePolicy(80, 70); s.Sample(T(10), 90, 100); s.Sample(T(9), 90, 100);
        Check(s.State == PressureState.Stopped, "clock regression");
        var gap = new PressurePolicy(80, 70); gap.Sample(T(0), 90, 100); gap.Sample(T(31), 90, 100);
        Check(gap.State == PressureState.Normal, "sample gaps restart observation without disabling monitoring");
        using (var lease = OperationCoordinator.TryAcquire())
        {
            Check(lease != null, "first operation acquires coordinator");
            Check(OperationCoordinator.TryAcquire() == null, "overlapping operation rejected");
            lease!.Dispose();
            using var next = OperationCoordinator.TryAcquire();
            Check(next != null, "coordinator released");
            lease.Dispose();
            Check(OperationCoordinator.TryAcquire() == null, "old lease cannot release new operation");
        }
        int guardPersistenceCalls = 0, guardAcquireCalls = 0, guardBusyCalls = 0;
        using (var denied = AutomaticActionGuard.TryBegin(() => { guardPersistenceCalls++; return false; }, () => { guardAcquireCalls++; return OperationCoordinator.TryAcquire(); }, () => guardBusyCalls++))
            Check(denied == null && guardPersistenceCalls == 1 && guardAcquireCalls == 0 && guardBusyCalls == 0, "persistence failure blocks acquisition and operation");
        using (var held = OperationCoordinator.TryAcquire())
        using (var blocked = AutomaticActionGuard.TryBegin(() => { guardPersistenceCalls++; return true; }, () => { guardAcquireCalls++; return OperationCoordinator.TryAcquire(); }, () => guardBusyCalls++))
            Check(blocked == null && guardAcquireCalls == 1 && guardBusyCalls == 1, "busy coordinator rejects automatic work");
        using (var allowed = AutomaticActionGuard.TryBegin(() => { guardPersistenceCalls++; return true; }, () => { guardAcquireCalls++; return OperationCoordinator.TryAcquire(); }, () => guardBusyCalls++))
            Check(allowed != null && guardAcquireCalls == 2 && guardBusyCalls == 1, "persisted work may acquire coordinator");
        var cancel = new System.Threading.CancellationTokenSource();
        int calls = 0;
        var cancelled = AutomaticBatch.Run(new[] { 1, 2, 3 }, 3, cancel.Token, target => { calls++; cancel.Cancel(); return TargetOutcome.Succeeded; });
        Check(calls == 1 && cancelled.Cancelled && cancelled.Succeeded == 1, "cancellation stops later targets");
        calls = 0;
        var failed = AutomaticBatch.Run(new[] { 1, 2, 3 }, 3, default, target => { calls++; return TargetOutcome.Failed; });
        Check(calls == 1 && failed.Failed == 1, "failure stops later targets");
        calls = 0;
        var limited = AutomaticBatch.Run(new[] { 1, 2, 3 }, 2, default, target => { calls++; return TargetOutcome.Succeeded; });
        Check(calls == 2 && limited.Succeeded == 2, "target limit enforced");
        var skipped = AutomaticBatch.Run(new[] { 1, 2 }, 2, default, target => target == 1 ? TargetOutcome.Skipped : TargetOutcome.Succeeded);
        Check(skipped.Skipped == 1 && skipped.Succeeded == 1, "skips are distinct from failures");
        var parents = new System.Collections.Generic.Dictionary<int, int> { [1] = 0, [2] = 1, [3] = 2, [4] = 3, [5] = 2, [6] = 4 };
        int refreshCalls = 0;
        Check(ForegroundPolicy.Refresh(() => ++refreshCalls == 1 ? TargetOutcome.Blocked : TargetOutcome.Succeeded) == TargetOutcome.Succeeded && refreshCalls == 2,
            "transient foreground change refreshes protection and permits safe work");
        refreshCalls = 0;
        Check(ForegroundPolicy.Refresh(() => { refreshCalls++; return TargetOutcome.Blocked; }) == TargetOutcome.Blocked && refreshCalls == 3,
            "foreground refresh has a finite retry budget");
        var protectedPids = ForegroundPolicy.ProtectedPids(3, parents);
        Check(protectedPids.SetEquals(new[] { 1, 2, 3, 4, 6 }) && !protectedPids.Contains(5), "protect ancestors and descendants, not unrelated sibling");
        Check(ForegroundPolicy.Assess(3, "front", 4, "child", parents, true, false) == TargetOutcome.Skipped, "foreground child skipped");
        Check(ForegroundPolicy.Assess(3, "front", 5, "front", parents, true, false) == TargetOutcome.Skipped, "same image skipped");
        Check(ForegroundPolicy.Assess(3, "front", 5, "other", parents, false, false) == TargetOutcome.Blocked, "foreground change stops work");
        Check(ForegroundPolicy.Assess(3, "front", 5, "other", null, true, false) == TargetOutcome.Blocked, "missing snapshot stops work");
        Check(ForegroundPolicy.Assess(3, "front", 99, "other", parents, true, false) == TargetOutcome.Blocked, "target missing from snapshot stops work");
        Check(ForegroundPolicy.Assess(3, "front", 5, "other", parents, true, true) == TargetOutcome.Skipped, "protected target skipped");
        Check(ForegroundPolicy.Assess(3, "front", 5, "other", parents, true, false) == TargetOutcome.Succeeded, "unrelated target can be considered");
        Check(ForegroundPolicy.SameImage("chrome", "CHROME") && ForegroundPolicy.SameImage(null, "worker"), "same image and unknown identity protected");
        Check(ForegroundPolicy.IsAmbiguousHost("ApplicationFrameHost") && !ForegroundPolicy.IsAmbiguousHost("chrome"), "ambiguous host rejected");
        var allSkipped = AutomaticBatch.Run(new[] { 1 }, 1, default, target => TargetOutcome.Skipped);
        Check(allSkipped.ToOperationOutcome() == OperationOutcome.NotExecuted, "all skipped is not executed");
        Check(cancelled.ToOperationOutcome() == OperationOutcome.Failure, "partial cancellation is failure");
        Check(limited.ToOperationOutcome() == OperationOutcome.Success, "completed batch is success");
        var apiException = AutomaticBatch.Run(new[] { 1 }, 1, default, target => throw new System.ComponentModel.Win32Exception(5));
        Check(apiException.ToOperationOutcome() == OperationOutcome.Failure && apiException.NativeError == 5 && apiException.ErrorType == "Win32Exception", "native error retained");
        var notExecutedPolicy = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5) if (notExecutedPolicy.Sample(T(t), 90, 100)) notExecutedPolicy.Complete(T(t), OperationOutcome.NotExecuted);
        Check(notExecutedPolicy.State == PressureState.Sustained && notExecutedPolicy.Rounds == 0, "no eligible target waits for cooldown without disabling monitoring");
        var hysteresisRecovery = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5) if (hysteresisRecovery.Sample(T(t), 90, 100)) hysteresisRecovery.Complete(T(t), OperationOutcome.Success);
        for (int t = 35; t <= 150; t += 5) hysteresisRecovery.Sample(T(t), 79, 140);
        Check(hysteresisRecovery.State == PressureState.Normal && hysteresisRecovery.Rounds == 0 && hysteresisRecovery.EventId.Length == 0,
            "thirty seconds below user threshold closes event without ten-point margin");
        for (int t = 155; t <= 455; t += 5) hysteresisRecovery.Sample(T(t), 60, 200);
        Check(hysteresisRecovery.State == PressureState.Normal && hysteresisRecovery.Rounds == 0 && hysteresisRecovery.EventId.Length == 0,
            "sustained recovery clears event even after hysteresis returned state to normal");
        var preActionEvent = new PressurePolicy(80, 70);
        preActionEvent.Sample(T(0), 90, 100);
        string firstEvent = preActionEvent.EventId;
        preActionEvent.Sample(T(5), 75, 130);
        preActionEvent.Sample(T(10), 90, 100);
        Check(preActionEvent.EventId == firstEvent && preActionEvent.Rounds == 0, "transient pressure drop before action retains event identity");
        for (int t = 15; t <= 315; t += 5) preActionEvent.Sample(T(t), 60, 200);
        Check(preActionEvent.State == PressureState.Normal && preActionEvent.EventId == "", "sustained recovery closes event even without an action");
        var interruptedRecovery = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5)
            if (interruptedRecovery.Sample(T(t), 90, 100)) interruptedRecovery.Complete(T(t), OperationOutcome.Failure);
        string interruptedEventId = interruptedRecovery.EventId;
        for (int t = 35; t < 65; t += 5) interruptedRecovery.Sample(T(t), 79, 200);
        interruptedRecovery.Sample(T(65), 80, 150);
        Check(interruptedRecovery.State == PressureState.Stopped && interruptedRecovery.Rounds == 1 && interruptedRecovery.EventId == interruptedEventId,
            "recovery interrupted at boundary retains event and budget");
        for (int t = 70; t <= 100; t += 5) interruptedRecovery.Sample(T(t), 79, 200);
        Check(interruptedRecovery.State == PressureState.Normal && interruptedRecovery.Rounds == 0 && interruptedRecovery.EventId == "",
            "recovery restarts a full interval after interruption");
        var blockedBefore = AutomaticBatch.Run(new[] { 1, 2 }, 2, default, target => TargetOutcome.Blocked);
        var relieved = AutomaticBatch.Run(new[] { 1, 2, 3 }, 3, default, target => target == 1 ? TargetOutcome.Succeeded : TargetOutcome.PressureRelieved);
        Check(relieved.Succeeded == 1 && !relieved.Blocked && relieved.ToOperationOutcome() == OperationOutcome.Success,
            "pressure relieved after successful trim is not an API failure");
        var rebound = new PressurePolicy(70, 60);
        rebound.ChangeThreshold(70);
        Check(rebound.Sample(T(0), 72, 100), "rebound fixture operates");
        rebound.Complete(T(0), OperationOutcome.Success);
        rebound.Sample(T(5), 69, 150);
        rebound.Sample(T(10), 79, 80);
        Check(rebound.State == PressureState.Sustained && rebound.Rounds == 1, "successful event rebound keeps remaining budget");
        for (int t = 15; t < 300; t += 5) Check(!rebound.Sample(T(t), 79, 80), "rebound respects operation cooldown");
        Check(rebound.Sample(T(300), 79, 80), "rebound can execute remaining round after cooldown");
        Check(blockedBefore.Blocked && blockedBefore.Failed == 0 && blockedBefore.ToOperationOutcome() == OperationOutcome.NotExecuted, "blocked before first call is not executed");
        var blockedAfter = AutomaticBatch.Run(new[] { 1, 2 }, 2, default, target => target == 1 ? TargetOutcome.Succeeded : TargetOutcome.Blocked);
        Check(blockedAfter.Blocked && blockedAfter.Succeeded == 1 && blockedAfter.ToOperationOutcome() == OperationOutcome.Failure, "blocked after partial work stops event");
        var cancelFallback = new System.Threading.CancellationTokenSource();
        int fallbackCalls = 0;
        Check(!WorkingSetAttempt.Run(() => { cancelFallback.Cancel(); return false; }, () => { fallbackCalls++; return true; }, cancelFallback.Token) && fallbackCalls == 0, "cancellation prevents fallback after primary call");
        Check(WorkingSetAttempt.Run(() => false, () => { fallbackCalls++; return true; }, default) && fallbackCalls == 1, "fallback executes after primary failure");
        int guardedPrimary = 0, guardedFallback = 0, checks = 0;
        Check(!WorkingSetAttempt.Run(() => { guardedPrimary++; return false; }, () => { guardedFallback++; return true; }, default, () => ++checks == 1)
            && guardedPrimary == 1 && guardedFallback == 0 && checks == 2, "changed foreground between primary and fallback blocks fallback");
        Check(!WorkingSetAttempt.Run(() => { guardedPrimary++; return true; }, () => { guardedFallback++; return true; }, default, () => false)
            && guardedPrimary == 1 && guardedFallback == 0, "failed foreground preflight blocks the first call");
        Check(WorkingSetAttempt.RunDetailed(() => true, () => true, default, () => false) == TargetOutcome.Blocked,
            "preflight before any API call reports blocked");
        int detailedChecks = 0;
        Check(WorkingSetAttempt.RunDetailed(() => false, () => true, default, () => ++detailedChecks == 1) == TargetOutcome.Failed,
            "failed primary API remains a failure when fallback is blocked");
        var cancelDuringCheck = new System.Threading.CancellationTokenSource();
        Check(!WorkingSetAttempt.Run(() => { guardedPrimary++; return true; }, () => { guardedFallback++; return true; }, cancelDuringCheck.Token,
            () => { cancelDuringCheck.Cancel(); return true; }) && guardedPrimary == 1, "cancellation during initial preflight prevents primary call");
        var cancelDuringFallbackCheck = new System.Threading.CancellationTokenSource();
        int preflightCount = 0;
        Check(!WorkingSetAttempt.Run(() => { guardedPrimary++; return false; }, () => { guardedFallback++; return true; }, cancelDuringFallbackCheck.Token,
            () => { if (++preflightCount == 2) cancelDuringFallbackCheck.Cancel(); return true; }) && guardedFallback == 0, "cancellation during fallback preflight prevents fallback call");
        var cancelFocus = new System.Threading.CancellationTokenSource();
        int focusCalls = 0;
        var focusApplied = FocusBatch.Run(new[] { 1, 2, 3 }, cancelFocus.Token, target => { focusCalls++; cancelFocus.Cancel(); return TargetOutcome.Succeeded; });
        Check(focusCalls == 1 && focusApplied.Succeeded == 1 && focusApplied.Cancelled, "focus cancellation stops later targets");
        focusCalls = 0;
        focusApplied = FocusBatch.Run(new[] { 1, 2, 3, 4 }, default, target => { focusCalls++; return target == 1 ? TargetOutcome.Skipped : target == 2 ? TargetOutcome.Failed : TargetOutcome.Succeeded; });
        Check(focusCalls == 2 && focusApplied.Succeeded == 0 && focusApplied.Skipped == 1 && focusApplied.Failed == 1, "focus skips protected targets but stops after failure");
        var focusBlocked = FocusBatch.Run(new[] { 1, 2 }, default, target => TargetOutcome.Blocked);
        Check(focusBlocked.Blocked && focusBlocked.Failed == 0, "focus blocked state differs from failure");
        var focusException = FocusBatch.Run(new[] { 1, 2, 3 }, default, target => target == 1 ? TargetOutcome.Succeeded : throw new System.ComponentModel.Win32Exception(5));
        Check(focusException.Succeeded == 1 && focusException.Failed == 1 && focusException.NativeError == 5 && focusException.ErrorType == "Win32Exception",
            "focus batch preserves previous success and exception details when later target fails");
        string startupPath = @"C:\Program Files\WinMemoryOpt\WinMemoryOpt.exe";
        string startupArgs = StartupCommand.CreateArguments(startupPath);
        string expectedStartup = "/TR " + (char)34 + (char)92 + (char)34 + startupPath + (char)92 + (char)34 + (char)34;
        Check(startupArgs.Contains(expectedStartup), "scheduled task path retains inner quotes");
        bool invalidPathRejected = false;
        try { StartupCommand.CreateArguments("invalid\"path"); } catch (ArgumentException) { invalidPathRejected = true; }
        Check(invalidPathRejected, "invalid startup path rejected");
        Check(OperationResultClassifier.FromBatch(0, 0, false) == ApiOutcome.NotExecuted, "empty batch not executed");
        Check(OperationResultClassifier.FromBatch(1, 0, false) == ApiOutcome.Success, "successful batch");
        Check(OperationResultClassifier.FromBatch(1, 1, false) == ApiOutcome.PartialSuccess && OperationResultClassifier.FromBatch(1, 0, true) == ApiOutcome.PartialSuccess, "partial or interrupted batch");
        Check(OperationResultClassifier.FromBatch(0, 1, false) == ApiOutcome.Failure, "failed batch");
        Check(OperationResultClassifier.AvailableChange(100, 80) == -20, "negative measurement retained");
        Check(OperationResultClassifier.AvailableChange(null, 80) == null && OperationResultClassifier.AvailableChange(double.NaN, 80) == null, "unavailable measurement is not zero");
        Check(AutomaticPreflight.BlockReason(80, 100, 89, 80, 90, default) == null, "valid pressure preflight");
        Check(AutomaticPreflight.BlockReason(79.99, 100, 89, 80, 90, default) != null, "relieved pressure blocks stale decision");
        Check(AutomaticPreflight.BlockReason(90, 100, 90, 80, 90, default) != null, "commit pressure blocks operation");
        Check(AutomaticPreflight.BlockReason(90, 100, null, 80, 90, default) != null && AutomaticPreflight.BlockReason(null, 100, 50, 80, 90, default) != null, "missing samples block operation");
        Check(AutomaticPreflight.BlockReason(90, 100, 50, 80, 90, cancel.Token) == "Cancelled", "cancelled preflight blocks operation");
        Check(NativeStatus.IsSuccess(0), "STATUS_SUCCESS");
        Check(NativeStatus.IsSuccess(0x40000001), "informational NTSTATUS");
        Check(!NativeStatus.IsSuccess(0x80000001), "warning NTSTATUS");
        Check(!NativeStatus.IsSuccess(0xC0000022), "error NTSTATUS");
        Check(ProcessIdentity.Matches(123, 1000, 123, 1000), "same process identity");
        Check(!ProcessIdentity.Matches(123, 1000, 123, 2000), "reused PID rejected");
        Check(!ProcessIdentity.Matches(123, 1000, 124, 1000), "different PID rejected");
        Check(!ProcessIdentity.Matches(0, 1000, 0, 1000), "invalid PID rejected");
        int mutations = 0, rollbacks = 0;
        Check(FocusTransaction.Run(() => false, () => { mutations++; return true; }, () => mutations++, () => { rollbacks++; return true; }) == FocusTransactionResult.JournalFailed && mutations == 0 && rollbacks == 0, "journal failure prevents mutation");
        Check(FocusTransaction.Run(() => true, () => false, () => mutations++, () => { rollbacks++; return true; }) == FocusTransactionResult.ApplyFailedRestored && rollbacks == 1 && mutations == 0, "power failure rolled back");
        Check(FocusTransaction.Run(() => true, () => true, () => throw new Exception("priority failure"), () => { rollbacks++; return false; }) == FocusTransactionResult.ApplyFailedPending && rollbacks == 2, "partial failure retained for recovery");
        Check(FocusTransaction.Run(() => true, () => false, () => { }, () => throw new Exception("rollback")) == FocusTransactionResult.ApplyFailedPending, "rollback exception retains recovery");
        Check(FocusTransaction.Run(() => true, () => true, () => mutations++, () => false) == FocusTransactionResult.Applied && mutations == 1, "successful focus transaction");
        int discardedUnchanged = 0;
        Check(FocusTransaction.Run(() => true, () => { mutations++; return true; }, () => mutations++, () => { rollbacks++; return true; },
            default, () => false, () => { discardedUnchanged++; return true; }) == FocusTransactionResult.Aborted && mutations == 1 && rollbacks == 2 && discardedUnchanged == 1,
            "preflight block removes journal without restoring an unchanged process");
        Check(FocusTransaction.Run(() => true, () => true, () => { }, () => { rollbacks++; return true; },
            default, () => false, () => false) == FocusTransactionResult.AbortedPending && rollbacks == 2,
            "failed removal retains unchanged entry without native restoration");
        Check(FocusTransaction.Classify(FocusTransactionResult.Aborted) == TargetOutcome.Blocked &&
            FocusTransaction.Classify(FocusTransactionResult.AbortedPending) == TargetOutcome.Failed &&
            FocusTransaction.Classify(FocusTransactionResult.Applied) == TargetOutcome.Succeeded,
            "focus result distinguishes blocked operation from journal failure");
        var cancelFocusTransaction = new System.Threading.CancellationTokenSource();
        int focusPriorityCalls = 0, focusRollbackCalls = 0;
        Check(FocusTransaction.Run(() => true, () => { cancelFocusTransaction.Cancel(); return true; }, () => focusPriorityCalls++,
            () => { focusRollbackCalls++; return true; }, cancelFocusTransaction.Token) == FocusTransactionResult.ApplyFailedRestored &&
            focusPriorityCalls == 0 && focusRollbackCalls == 1, "cancellation after power change rolls back without changing priority");
        int focusPreflightCalls = 0;
        Check(FocusTransaction.Run(() => true, () => true, () => focusPriorityCalls++, () => { focusRollbackCalls++; return false; },
            default, () => ++focusPreflightCalls == 1) == FocusTransactionResult.ApplyFailedPending && focusPriorityCalls == 0 && focusRollbackCalls == 2,
            "foreground change during focus transaction retains failed rollback for recovery");
        int powerRestores = 0, priorityRestores = 0, journalRemovals = 0;
        Check(!FocusRestore.Run(() => { powerRestores++; return false; }, () => { priorityRestores++; return true; }, () => { journalRemovals++; return true; }) && powerRestores == 1 && priorityRestores == 1 && journalRemovals == 0, "partial restore keeps journal");
        Check(!FocusRestore.Run(() => throw new Exception("power"), () => { priorityRestores++; return true; }, () => { journalRemovals++; return true; }) && priorityRestores == 2 && journalRemovals == 0, "power exception does not prevent priority restore");
        Check(!FocusRestore.Run(() => { powerRestores++; return true; }, () => throw new Exception("priority"), () => { journalRemovals++; return true; }) && powerRestores == 2 && journalRemovals == 0, "priority exception retains journal after power restore");
        Check(!FocusRestore.Run(() => true, () => true, () => throw new Exception("journal")), "journal exception leaves restoration unresolved");
        Check(!FocusRestore.Run(() => true, () => true, () => { journalRemovals++; return false; }) && journalRemovals == 1, "journal write failure retains pending state");
        Check(FocusRestore.Run(() => true, () => true, () => { journalRemovals++; return true; }) && journalRemovals == 2, "successful restore retires journal");
        var physical = PhysicalMemorySample.FromBytes(8UL * 1024 * 1024 * 1024, 2UL * 1024 * 1024 * 1024);
        Check(physical != null && physical.UsagePercent == 75 && physical.TotalGB == 8 && physical.AvailableGB == 2, "physical memory sample uses one source");
        Check(PhysicalMemorySample.FromBytes(0, 0) == null && PhysicalMemorySample.FromBytes(100, 101) == null, "invalid physical samples rejected");
        Check(PhysicalMemorySample.FromBytes(ulong.MaxValue, 0)!.UsagePercent == 100 && PhysicalMemorySample.FromBytes(ulong.MaxValue, ulong.MaxValue)!.UsagePercent == 0, "physical sample handles bounds");
        var commit = CommitMetrics.FromPages(100, 200, 4096);
        Check(commit != null && commit.UsagePercent == 50 && commit.CommittedMB == 100 * 4096.0 / 1048576, "commit pages conversion");
        Check(commit!.IsValid() && !new CommitSample { CommittedMB = 95, LimitMB = 100, UsagePercent = 10 }.IsValid() &&
            !new CommitSample { CommittedMB = 1, LimitMB = 0, UsagePercent = 1 }.IsValid(), "commit validity checks apply at shared source");
        Check(CommitMetrics.FromPages(1, 0, 4096) == null && CommitMetrics.FromPages(1, 2, 0) == null, "invalid commit sample");
        Check(CommitMetrics.FromPages(ulong.MaxValue, 1, ulong.MaxValue)!.UsagePercent > 100, "commit conversion avoids overflow");
        var commitPolicy = new PressurePolicy(80, 70);
        Check(AutomaticPreflight.BlockReason(90, 100, 50, double.NaN, 90, default) != null &&
            AutomaticPreflight.BlockReason(90, 100, 50, 80, 100, default) != null,
            "invalid runtime thresholds cannot bypass automatic preflight");
        Check(!commitPolicy.SampleWithCommit(T(0), 90, 100, 90) && commitPolicy.State == PressureState.Stopped, "high commit blocks trim");
        var missingCommit = new PressurePolicy(80, 70);
        Check(!missingCommit.SampleWithCommit(T(0), 90, 100, null) && missingCommit.State == PressureState.Stopped, "missing commit blocks trim");
        var idleHighCommit = new PressurePolicy(80, 70);
        Check(!idleHighCommit.SampleWithCommit(T(0), 68, 4000, 92) && idleHighCommit.State == PressureState.Normal && idleHighCommit.EventId == "",
            "low RAM idle state does not spuriously stop on high commit");
        var commitHysteresis = new PressurePolicy(80, 70);
        Check(!commitHysteresis.SampleWithCommit(T(0), 85, 1000, 91) && commitHysteresis.State == PressureState.Stopped && commitHysteresis.EventId.Length > 0,
            "high RAM with high commit stops and starts tracked event");
        for (int t = 5; t <= 60; t += 5)
            Check(!commitHysteresis.SampleWithCommit(T(t), 68, 4000, 89) && commitHysteresis.State == PressureState.Stopped,
                "commit within hysteresis band keeps stopped state");
        for (int t = 65; t <= 85; t += 5)
            commitHysteresis.SampleWithCommit(T(t), 68, 4000, 84);
        Check(commitHysteresis.State == PressureState.Recovering, "commit below hysteresis band begins recovery");
        commitHysteresis.SampleWithCommit(T(90), 68, 4000, 86);
        Check(commitHysteresis.State == PressureState.Stopped, "commit bounce into hysteresis band interrupts recovery");
        for (int t = 95; t <= 125; t += 5)
            commitHysteresis.SampleWithCommit(T(t), 68, 4000, 84);
        Check(commitHysteresis.State == PressureState.Normal && commitHysteresis.EventId == "",
            "sustained low RAM and commit below hysteresis recovers to normal");
        var thresholdHighCommit = new PressurePolicy(80, 70);
        thresholdHighCommit.ChangeThreshold(80);
        Check(!thresholdHighCommit.SampleWithCommit(T(0), 60, 4000, 92) && thresholdHighCommit.State == PressureState.Normal && thresholdHighCommit.EventId == "",
            "ChangeThreshold followed by low RAM and high commit stays Normal");
        var postOpCommit = new PressurePolicy(80, 70);
        for (int t = 0; t <= 30; t += 5)
            if (postOpCommit.SampleWithCommit(T(t), 85, 1000, 70)) postOpCommit.Complete(T(t), OperationOutcome.CommitPressure);
        Check(postOpCommit.State == PressureState.Stopped, "post-op commit pressure stops");
        for (int t = 35; t <= 70; t += 5)
            Check(!postOpCommit.SampleWithCommit(T(t), 60, 4000, 88) && postOpCommit.State == PressureState.Stopped,
                "post-op commit stop enforces hysteresis band");
        var sleepGapCommit = new PressurePolicy(80, 70);
        sleepGapCommit.SampleWithCommit(T(0), 85, 1000, 91);
        sleepGapCommit.SampleWithCommit(T(5), 60, 4000, 84);
        Check(sleepGapCommit.State == PressureState.Recovering, "entered recovery before sleep gap");
        sleepGapCommit.SampleWithCommit(T(3600), 60, 4000, 84);
        Check(sleepGapCommit.State == PressureState.Stopped, "sample gap during stopped recovery returns to Stopped");
        var idleMissingCommit = new PressurePolicy(80, 70);
        Check(!idleMissingCommit.SampleWithCommit(T(0), 60, 4000, null) && idleMissingCommit.State == PressureState.Stopped &&
            idleMissingCommit.DescribeShortReason(true) == "無法讀取 Commit", "missing commit while idle stops conservatively with distinct short reason");
        var invalidRamHighCommit = new PressurePolicy(80, 70);
        Check(!invalidRamHighCommit.SampleWithCommit(T(0), null, 4000, 92) && invalidRamHighCommit.State == PressureState.Stopped,
            "invalid RAM with high commit stops");
        var operatingHighCommit = new PressurePolicy(80, 70);
        for (int t = 0; t < 30; t += 5) operatingHighCommit.SampleWithCommit(T(t), 85, 1000, 70);
        Check(operatingHighCommit.SampleWithCommit(T(30), 85, 1000, 70) && operatingHighCommit.State == PressureState.Operating, "entered operating");
        Check(!operatingHighCommit.SampleWithCommit(T(35), 85, 1000, 92) && operatingHighCommit.State == PressureState.Stopped &&
            operatingHighCommit.Reason == "Operation result missing", "operating state reports missing result before commit check");
        var customCommitBand = new PressurePolicy(80, 70, new PressurePolicyOptions { CommitStopPercent = 70 });
        Check(!customCommitBand.SampleWithCommit(T(0), 85, 1000, 70) && customCommitBand.State == PressureState.Stopped, "custom commit stop boundary 70");
        Check(!customCommitBand.SampleWithCommit(T(5), 60, 4000, 65) && customCommitBand.State == PressureState.Stopped, "custom commit hysteresis boundary 65 stays stopped");
        Check(!customCommitBand.SampleWithCommit(T(10), 60, 4000, 64.99) && customCommitBand.State == PressureState.Recovering, "custom commit below 65 starts recovery");
        customCommitBand.Reset();
        Check(customCommitBand.State == PressureState.Normal && !customCommitBand.SampleWithCommit(T(15), 60, 4000, 68) && customCommitBand.State == PressureState.Normal,
            "Reset clears commit stop flag");
        Check(commitHysteresis.FormatReason(true) == "" && postOpCommit.FormatReason(true).Contains("Commit"), "FormatReason returns localized text");
        Console.WriteLine("Pressure policy, coordination, status, identity, focus and commit simulations passed");
    }
}
