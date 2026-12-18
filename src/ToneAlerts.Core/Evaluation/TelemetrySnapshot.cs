using System;

namespace ToneAlerts.Core.Evaluation
{
    public sealed class TelemetrySnapshot
    {
        public bool GameRunning { get; set; }
        public string GameName { get; set; }
        public string CarId { get; set; }
        public string CarModel { get; set; }
        public string Gear { get; set; }
        public int MaxGears { get; set; }
        public double Rpms { get; set; }
        public double MaxRpm { get; set; }
        public double SpeedKmh { get; set; }
        public double Brake { get; set; }
        public double Throttle { get; set; }
        public double Clutch { get; set; }
        public bool IsInPitLane { get; set; }
        public bool IsInPitStall { get; set; }
        public bool PitLimiterOn { get; set; }
        public bool PitstopActive { get; set; }
        public int PitServiceStatus { get; set; }
        public double PitRepairLeftSec { get; set; }
        public double LastPitStopDurationSec { get; set; }
        public bool AbsActive { get; set; }

        public int CompletedLaps { get; set; }
        public int CurrentSectorIndex { get; set; }
        public double LastLapTimeSec { get; set; }
        public double LastCompletedSectorTimeSec { get; set; }
        public double Sector1TimeSec { get; set; }
        public double Sector2TimeSec { get; set; }
        public double Sector3TimeSec { get; set; }
        public bool IsLapValid { get; set; } = true;

        public DateTime TimestampUtc { get; set; } = DateTime.UtcNow;
    }

    public enum ShiftAlertType
    {
        None = 0,
        Upshift = 1,
        Downshift = 2
    }

    public struct ShiftEvaluationResult
    {
        public ShiftAlertType Alert { get; set; }
        public int ParsedGear { get; set; }
        public int EffectiveMaxGears { get; set; }
        public double UpshiftTriggerRpm { get; set; }
        public double DownshiftTriggerRpm { get; set; }
        public bool UpshiftSuppressed { get; set; }
        public bool DownshiftSuppressed { get; set; }
        public bool IsUpshiftActive { get; set; }
        public bool IsDownshiftActive { get; set; }
    }
}
