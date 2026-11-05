using System;
namespace WinMemoryOpt.Core
{
    public sealed class PressurePolicyOptions
    {
        public int MaxRounds { get; set; } = 2;
        public int MaxTargets { get; set; } = 5;
        public int PressureSeconds { get; set; } = 30;
        public int ObservationSeconds { get; set; } = 120;
        public int RecoverySeconds { get; set; } = 30;
        public int CooldownSeconds { get; set; } = 300;
        public int MinimumImprovementMB { get; set; } = 32;
        public int CommitStopPercent { get; set; } = 90;
        public bool IsValid() => MaxRounds >= 1 && MaxRounds <= 2 && MaxTargets >= 1 && MaxTargets <= 5 &&
            PressureSeconds >= 30 && PressureSeconds <= 86400 && ObservationSeconds >= 120 && ObservationSeconds <= 86400 &&
            RecoverySeconds >= 30 && RecoverySeconds <= 86400 && CooldownSeconds >= 300 && CooldownSeconds <= 86400 &&
            MinimumImprovementMB >= 32 && MinimumImprovementMB <= 65536 && CommitStopPercent >= 50 && CommitStopPercent <= 90;
        public PressurePolicyOptions Copy() => (PressurePolicyOptions)MemberwiseClone();
    }
}
