using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace ToneAlerts.Core.Settings
{
    public enum DownshiftCalculationMode
    {
        GearRatioBased = 0,
        RedlinePercentage = 1
    }

    public sealed class CarShiftConfig : INotifyPropertyChanged
    {
        private string _carId = string.Empty;
        private string _carName = string.Empty;
        private int _upshiftRpmOffset = -150;
        private int _downshiftRpmMargin = -600;
        private DownshiftCalculationMode _downshiftMode = DownshiftCalculationMode.GearRatioBased;
        private double _fallbackDownshiftRedlinePercent = 0.68;

        public string CarId
        {
            get => _carId;
            set { if (_carId != value) { _carId = value; OnPropertyChanged(); } }
        }

        public string CarName
        {
            get => _carName;
            set { if (_carName != value) { _carName = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// Offset added to the car JSON's per-gear redline RPM for upshift trigger.
        /// Negative values trigger before redline (e.g., -200 triggers 200 RPM early).
        /// </summary>
        public int UpshiftRpmOffset
        {
            get => _upshiftRpmOffset;
            set { if (_upshiftRpmOffset != value) { _upshiftRpmOffset = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// Offset applied to the lower gear's redline when computing safe downshift RPM
        /// via gear ratios: TriggerRpm(g) = (Redline(g-1) + DownshiftRpmMargin) * (Ratio(g) / Ratio(g-1)).
        /// Negative values add safety margin below the lower gear's redline.
        /// </summary>
        public int DownshiftRpmMargin
        {
            get => _downshiftRpmMargin;
            set { if (_downshiftRpmMargin != value) { _downshiftRpmMargin = value; OnPropertyChanged(); } }
        }

        public DownshiftCalculationMode DownshiftMode
        {
            get => _downshiftMode;
            set { if (_downshiftMode != value) { _downshiftMode = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// Fallback or fixed-percentage multiplier applied to lower gear redline
        /// when DownshiftMode is RedlinePercentage or gear ratios are unavailable.
        /// </summary>
        public double FallbackDownshiftRedlinePercent
        {
            get => _fallbackDownshiftRedlinePercent;
            set { if (_fallbackDownshiftRedlinePercent != value) { _fallbackDownshiftRedlinePercent = value; OnPropertyChanged(); } }
        }

        /// <summary>
        /// Last positive MaxRpm observed from live telemetry for this car.
        /// Used as a UI fallback for shift previews and reaction analysis when no Lovely Car Data JSON is cached.
        /// </summary>
        public double LastKnownMaxRpm { get; set; }

        /// <summary>
        /// Gear number (1..N) -> Gear ratio (or RPM/Speed ratio; higher value for lower gear).
        /// Example: { 1: 3.10, 2: 2.25, 3: 1.75, 4: 1.42, 5: 1.18, 6: 1.00 }.
        /// </summary>
        public Dictionary<int, double> GearRatios { get; set; } = new Dictionary<int, double>();

        /// <summary>
        /// Optional explicit per-gear upshift RPM overrides (0 or absent = use JSON redline + UpshiftRpmOffset).
        /// </summary>
        public Dictionary<int, int> CustomUpshiftRpmByGear { get; set; } = new Dictionary<int, int>();

        /// <summary>
        /// Optional explicit per-gear downshift RPM overrides (0 or absent = compute via gear ratios/fallback).
        /// </summary>
        public Dictionary<int, int> CustomDownshiftRpmByGear { get; set; } = new Dictionary<int, int>();

        /// <summary>
        /// Recorded upshift reaction time, shift RPM, climb rate, and rev-limiter statistics per gear.
        /// </summary>
        public Dictionary<int, GearUpshiftStats> UpshiftStatsByGear { get; set; } = new Dictionary<int, GearUpshiftStats>();

        public CarShiftConfig Clone()
        {
            var clonedStats = new Dictionary<int, GearUpshiftStats>();
            if (UpshiftStatsByGear != null)
            {
                foreach (var kv in UpshiftStatsByGear)
                {
                    if (kv.Value != null)
                    {
                        clonedStats[kv.Key] = kv.Value.Clone();
                    }
                }
            }

            return new CarShiftConfig
            {
                CarId = CarId,
                CarName = CarName,
                UpshiftRpmOffset = UpshiftRpmOffset,
                DownshiftRpmMargin = DownshiftRpmMargin,
                DownshiftMode = DownshiftMode,
                FallbackDownshiftRedlinePercent = FallbackDownshiftRedlinePercent,
                LastKnownMaxRpm = LastKnownMaxRpm,
                GearRatios = GearRatios != null ? new Dictionary<int, double>(GearRatios) : new Dictionary<int, double>(),
                CustomUpshiftRpmByGear = CustomUpshiftRpmByGear != null ? new Dictionary<int, int>(CustomUpshiftRpmByGear) : new Dictionary<int, int>(),
                CustomDownshiftRpmByGear = CustomDownshiftRpmByGear != null ? new Dictionary<int, int>(CustomDownshiftRpmByGear) : new Dictionary<int, int>(),
                UpshiftStatsByGear = clonedStats
            };
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class GearUpshiftStats
    {
        public const int MaxRollingSamples = 30;

        public int TotalUpshifts { get; set; }
        public int LimiterHits { get; set; }
        public List<double> RecentShiftRpms { get; set; } = new List<double>();
        public List<double> RecentReactionMs { get; set; } = new List<double>();
        public List<double> RecentClimbRates { get; set; } = new List<double>();
        public List<bool> RecentLimiterHits { get; set; } = new List<bool>();

        // Downshift analytics (from this gear to gear - 1)
        public int TotalDownshifts { get; set; }
        public List<double> RecentDownshiftRpms { get; set; } = new List<double>();
        public List<double> RecentDownshiftReactionMs { get; set; } = new List<double>();
        public List<double> RecentDropRates { get; set; } = new List<double>();

        public void RecordShift(double peakRpm, bool hitLimiter, double? reactionMs, double? climbRateRpmPerSec)
        {
            EnsureLists();

            TotalUpshifts++;
            if (hitLimiter)
            {
                LimiterHits++;
            }

            AppendBounded(RecentShiftRpms, System.Math.Round(peakRpm, 1));
            AppendBounded(RecentLimiterHits, hitLimiter);

            if (reactionMs.HasValue && reactionMs.Value > 0)
            {
                AppendBounded(RecentReactionMs, System.Math.Round(reactionMs.Value, 1));
            }

            if (climbRateRpmPerSec.HasValue && climbRateRpmPerSec.Value > 0)
            {
                AppendBounded(RecentClimbRates, System.Math.Round(climbRateRpmPerSec.Value, 1));
            }
        }

        public void RecordDownshift(double shiftRpm, double? reactionMs, double? dropRateRpmPerSec)
        {
            EnsureLists();

            TotalDownshifts++;
            AppendBounded(RecentDownshiftRpms, System.Math.Round(shiftRpm, 1));

            if (reactionMs.HasValue && reactionMs.Value > 0)
            {
                AppendBounded(RecentDownshiftReactionMs, System.Math.Round(reactionMs.Value, 1));
            }

            if (dropRateRpmPerSec.HasValue && dropRateRpmPerSec.Value > 0)
            {
                AppendBounded(RecentDropRates, System.Math.Round(dropRateRpmPerSec.Value, 1));
            }
        }

        public void EnsureLists()
        {
            if (RecentShiftRpms == null) RecentShiftRpms = new List<double>();
            if (RecentReactionMs == null) RecentReactionMs = new List<double>();
            if (RecentClimbRates == null) RecentClimbRates = new List<double>();
            if (RecentLimiterHits == null) RecentLimiterHits = new List<bool>();
            if (RecentDownshiftRpms == null) RecentDownshiftRpms = new List<double>();
            if (RecentDownshiftReactionMs == null) RecentDownshiftReactionMs = new List<double>();
            if (RecentDropRates == null) RecentDropRates = new List<double>();
        }

        public GearUpshiftStats Clone()
        {
            return new GearUpshiftStats
            {
                TotalUpshifts = TotalUpshifts,
                LimiterHits = LimiterHits,
                RecentShiftRpms = RecentShiftRpms != null ? new List<double>(RecentShiftRpms) : new List<double>(),
                RecentReactionMs = RecentReactionMs != null ? new List<double>(RecentReactionMs) : new List<double>(),
                RecentClimbRates = RecentClimbRates != null ? new List<double>(RecentClimbRates) : new List<double>(),
                RecentLimiterHits = RecentLimiterHits != null ? new List<bool>(RecentLimiterHits) : new List<bool>(),
                TotalDownshifts = TotalDownshifts,
                RecentDownshiftRpms = RecentDownshiftRpms != null ? new List<double>(RecentDownshiftRpms) : new List<double>(),
                RecentDownshiftReactionMs = RecentDownshiftReactionMs != null ? new List<double>(RecentDownshiftReactionMs) : new List<double>(),
                RecentDropRates = RecentDropRates != null ? new List<double>(RecentDropRates) : new List<double>()
            };
        }

        private static void AppendBounded<T>(List<T> list, T value)
        {
            list.Add(value);
            if (list.Count > MaxRollingSamples)
            {
                list.RemoveRange(0, list.Count - MaxRollingSamples);
            }
        }
    }
}
