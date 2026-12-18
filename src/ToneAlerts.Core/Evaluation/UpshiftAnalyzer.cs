using System;
using System.Collections.Generic;
using ToneAlerts.Core.Data;
using ToneAlerts.Core.Settings;

namespace ToneAlerts.Core.Evaluation
{
    public sealed class GearUpshiftRecommendation
    {
        public int Gear { get; set; }

        // Upshift metrics
        public int SampleCount { get; set; }
        public int LimiterHitCount { get; set; }
        public double LimiterHitRate { get; set; }
        public double AverageShiftRpm { get; set; }
        public double DeltaFromRedlineRpm { get; set; }
        public double MedianReactionMs { get; set; }
        public double MedianClimbRateRpmPerSec { get; set; }
        public int SuggestedUpshiftRpm { get; set; }
        public int SuggestedUpshiftOffsetRpm { get; set; }
        public bool HasUpshiftSuggestion => SuggestedUpshiftRpm > 0;

        // Downshift metrics
        public int DownshiftSampleCount { get; set; }
        public double AverageDownshiftRpm { get; set; }
        public double MedianDownshiftReactionMs { get; set; }
        public double MedianDropRateRpmPerSec { get; set; }
        public int SuggestedDownshiftRpm { get; set; }
        public int SuggestedDownshiftOffsetRpm { get; set; }
        public bool HasDownshiftSuggestion => SuggestedDownshiftRpm > 0;

        public bool HasSuggestion => HasUpshiftSuggestion || HasDownshiftSuggestion;
    }

    public sealed class CarUpshiftAnalysisSummary
    {
        public int TotalUpshifts { get; set; }
        public int TotalDownshifts { get; set; }
        public int TotalShifts => TotalUpshifts + TotalDownshifts;
        public int TotalLimiterHits { get; set; }
        public double LimiterHitPercent => TotalUpshifts > 0 ? (100.0 * TotalLimiterHits / TotalUpshifts) : 0.0;
        public double OverallMedianReactionMs { get; set; }
        public double OverallMedianDownshiftReactionMs { get; set; }
        public double OverallAverageDeltaFromRedlineRpm { get; set; }
        public int? SuggestedOverallUpshiftOffsetRpm { get; set; }

        public bool HasAnyReactionData => OverallMedianReactionMs > 0;
        public bool HasAnyDownshiftReactionData => OverallMedianDownshiftReactionMs > 0;
        public bool HasOverallUpshiftOffsetSuggestion => SuggestedOverallUpshiftOffsetRpm.HasValue;
        public bool HasAnySuggestions
        {
            get
            {
                foreach (var kv in PerGear)
                {
                    if (kv.Value != null && kv.Value.HasSuggestion)
                    {
                        return true;
                    }
                }
                return false;
            }
        }
        public Dictionary<int, GearUpshiftRecommendation> PerGear { get; } = new Dictionary<int, GearUpshiftRecommendation>();
    }

    /// <summary>
    /// Tracks real-time driver upshift and downshift behavior:
    /// - Upshift: reaction time from first upshift beep to gear change, peak RPM, rev-limiter contact,
    ///   pre-limiter RPM climb rate, per-gear optimal upshift RPM/offset, and overall upshift offset.
    /// - Downshift: reaction time from first downshift beep to gear change, shift RPM, braking RPM drop rate,
    ///   and per-gear optimal downshift RPM/offset (clamped safely below lower-gear redline).
    /// </summary>
    public sealed class UpshiftAnalyzer
    {
        private const int MaxHistoryPoints = 32;

        private RpmRingBuffer _climbHistory = new RpmRingBuffer(MaxHistoryPoints);
        private RpmRingBuffer _dropHistory = new RpmRingBuffer(MaxHistoryPoints);

        private int _activeGear;
        private double _lastRpmsInGear;
        private DateTime _neutralTransitStartUtc = DateTime.MinValue;

        // Upshift pull tracking
        private double _peakRpmInPull;
        private DateTime _lastHighThrottleUtc = DateTime.MinValue;
        private double _lastCleanClimbRateRpmPerSec;
        private bool _upshiftBeepFiredInGear;
        private DateTime _upshiftBeepUtc = DateTime.MinValue;
        private double _upshiftBeepClimbRate;
        private bool _limiterHitInPull;
        private DateTime _limiterFlatStartUtc = DateTime.MinValue;
        private double _limiterFlatRefRpm;

        // Downshift decel tracking
        private DateTime _lastDecelUtc = DateTime.MinValue;
        private double _lastCleanDropRateRpmPerSec;
        private bool _downshiftBeepFiredInGear;
        private DateTime _downshiftBeepUtc = DateTime.MinValue;
        private double _downshiftBeepDropRate;

        public double MinSpeedKmh { get; set; } = 20.0;
        public double MinThrottlePercent { get; set; } = 60.0;
        public double MaxBrakePercent { get; set; } = 5.0;
        public double MinReactionMs { get; set; } = 30.0;
        public double MaxReactionMs { get; set; } = 1200.0;

        public void Reset()
        {
            _climbHistory.Clear();
            _dropHistory.Clear();
            _activeGear = 0;
            _lastRpmsInGear = 0;
            _neutralTransitStartUtc = DateTime.MinValue;
            _peakRpmInPull = 0;
            _lastHighThrottleUtc = DateTime.MinValue;
            _lastCleanClimbRateRpmPerSec = 0;
            _upshiftBeepFiredInGear = false;
            _upshiftBeepUtc = DateTime.MinValue;
            _upshiftBeepClimbRate = 0;
            _limiterHitInPull = false;
            _limiterFlatStartUtc = DateTime.MinValue;
            _limiterFlatRefRpm = 0;
            _lastDecelUtc = DateTime.MinValue;
            _lastCleanDropRateRpmPerSec = 0;
            _downshiftBeepFiredInGear = false;
            _downshiftBeepUtc = DateTime.MinValue;
            _downshiftBeepDropRate = 0;
        }

        /// <summary>
        /// Processes a telemetry tick and shift evaluation result.
        /// Returns true if a valid upshift or downshift completed and was recorded into <paramref name="carConfig"/>.
        /// </summary>
        public bool Update(
            TelemetrySnapshot telemetry,
            ShiftEvaluationResult eval,
            CarDataProfile carProfile,
            CarShiftConfig carConfig)
        {
            if (telemetry == null || carConfig == null || !telemetry.GameRunning || telemetry.IsInPitLane)
            {
                Reset();
                return false;
            }

            DateTime now = telemetry.TimestampUtc;
            int gear = eval.ParsedGear;
            if (telemetry.SpeedKmh < MinSpeedKmh)
            {
                Reset();
                return false;
            }

            // Tolerate brief Neutral transit (<= 400ms) during H-pattern or dog-box gear changes
            if (gear < 1)
            {
                ShiftEvaluator.ParseGearFast(telemetry.Gear, out _, out _, out bool isReverse, out _);
                if (isReverse || _activeGear < 1)
                {
                    Reset();
                    return false;
                }

                if (_neutralTransitStartUtc == DateTime.MinValue)
                {
                    _neutralTransitStartUtc = now;
                }
                else if ((now - _neutralTransitStartUtc).TotalMilliseconds > 400.0)
                {
                    Reset();
                }

                return false;
            }

            DateTime effectiveShiftUtc = _neutralTransitStartUtc != DateTime.MinValue ? _neutralTransitStartUtc : now;
            _neutralTransitStartUtc = DateTime.MinValue;
            bool recordedShift = false;

            // Detect sequential gear transitions
            if (_activeGear >= 1 && gear != _activeGear)
            {
                if (gear == _activeGear + 1)
                {
                    recordedShift = TryRecordCompletedUpshift(_activeGear, effectiveShiftUtc, carProfile, carConfig, telemetry.MaxRpm);
                }
                else if (gear == _activeGear - 1 && _activeGear >= 2)
                {
                    recordedShift = TryRecordCompletedDownshift(_activeGear, effectiveShiftUtc, carConfig);
                }

                StartNewGear(gear, telemetry, now);
                return recordedShift;
            }

            if (_activeGear < 1)
            {
                StartNewGear(gear, telemetry, now);
            }

            _lastRpmsInGear = telemetry.Rpms;

            // Track deceleration / braking for downshift analysis
            bool isBrakingOrCoasting = telemetry.Brake >= MaxBrakePercent || telemetry.Throttle <= 15.0;
            if (isBrakingOrCoasting)
            {
                _lastDecelUtc = now;
                if (telemetry.Clutch <= 5.0)
                {
                    UpdateRate(ref _dropHistory, now, telemetry.Rpms, rising: false, minDt: 0.10, minRate: 100.0, ref _lastCleanDropRateRpmPerSec);
                }
            }
            else if (telemetry.Throttle >= MinThrottlePercent)
            {
                // Back on power -> reset downshift decel window
                _downshiftBeepFiredInGear = false;
                _dropHistory.Clear();
            }

            // Capture FIRST downshift beep in this gear
            if (!_downshiftBeepFiredInGear && eval.Alert == ShiftAlertType.Downshift)
            {
                _downshiftBeepFiredInGear = true;
                _downshiftBeepUtc = now;
                _downshiftBeepDropRate = _lastCleanDropRateRpmPerSec;
            }

            // Reset upshift pull state if driver gets on the brakes
            if (telemetry.Brake >= MaxBrakePercent)
            {
                _peakRpmInPull = telemetry.Rpms;
                _upshiftBeepFiredInGear = false;
                _limiterHitInPull = false;
                _limiterFlatStartUtc = DateTime.MinValue;
                _climbHistory.Clear();
                return false;
            }

            if (telemetry.Throttle >= MinThrottlePercent)
            {
                double targetRedline = GetTargetRedline(gear, carProfile, telemetry.MaxRpm);
                _lastHighThrottleUtc = now;
                if (telemetry.Rpms > _peakRpmInPull)
                {
                    _peakRpmInPull = telemetry.Rpms;
                }

                DetectLimiterContact(telemetry, targetRedline, now);

                bool belowLimiter = (telemetry.MaxRpm <= 0 || telemetry.Rpms < telemetry.MaxRpm - 80) &&
                                    (targetRedline <= 0 || telemetry.Rpms < targetRedline - 40);
                if (belowLimiter && telemetry.Clutch <= 5.0 && !_limiterHitInPull)
                {
                    UpdateRate(ref _climbHistory, now, telemetry.Rpms, rising: true, minDt: 0.12, minRate: 50.0, ref _lastCleanClimbRateRpmPerSec);
                }
            }

            // Capture FIRST upshift beep in this gear
            if (!_upshiftBeepFiredInGear && eval.Alert == ShiftAlertType.Upshift)
            {
                _upshiftBeepFiredInGear = true;
                _upshiftBeepUtc = now;
                _upshiftBeepClimbRate = _lastCleanClimbRateRpmPerSec;
            }

            return false;
        }

        private void StartNewGear(int gear, TelemetrySnapshot telemetry, DateTime now)
        {
            _activeGear = gear;
            _lastRpmsInGear = telemetry.Rpms;
            _peakRpmInPull = telemetry.Rpms;
            _lastHighThrottleUtc = telemetry.Throttle >= MinThrottlePercent ? now : DateTime.MinValue;
            _lastCleanClimbRateRpmPerSec = 0;
            _upshiftBeepFiredInGear = false;
            _upshiftBeepUtc = DateTime.MinValue;
            _upshiftBeepClimbRate = 0;
            _limiterHitInPull = false;
            _limiterFlatStartUtc = DateTime.MinValue;
            _limiterFlatRefRpm = 0;
            _climbHistory.Clear();

            _lastDecelUtc = (telemetry.Brake >= MaxBrakePercent || telemetry.Throttle <= 15.0) ? now : DateTime.MinValue;
            _lastCleanDropRateRpmPerSec = 0;
            _downshiftBeepFiredInGear = false;
            _downshiftBeepUtc = DateTime.MinValue;
            _downshiftBeepDropRate = 0;
            _dropHistory.Clear();
        }

        private void DetectLimiterContact(TelemetrySnapshot telemetry, double targetRedline, DateTime now)
        {
            if (_limiterHitInPull)
            {
                return;
            }

            if (telemetry.MaxRpm > 0 &&
                telemetry.Rpms >= telemetry.MaxRpm - 35.0 &&
                telemetry.Throttle >= 70.0)
            {
                _limiterHitInPull = true;
                return;
            }

            if (targetRedline > 0 && telemetry.Rpms >= targetRedline - 15.0 && telemetry.Throttle >= 75.0)
            {
                if (_limiterFlatStartUtc == DateTime.MinValue)
                {
                    _limiterFlatStartUtc = now;
                    _limiterFlatRefRpm = telemetry.Rpms;
                }
                else
                {
                    double dtMs = (now - _limiterFlatStartUtc).TotalMilliseconds;
                    if (telemetry.Rpms > _limiterFlatRefRpm + 35.0)
                    {
                        _limiterFlatStartUtc = now;
                        _limiterFlatRefRpm = telemetry.Rpms;
                    }
                    else if (dtMs >= 65.0)
                    {
                        _limiterHitInPull = true;
                    }
                }
            }
            else
            {
                _limiterFlatStartUtc = DateTime.MinValue;
            }
        }

        private static void UpdateRate(
            ref RpmRingBuffer history,
            DateTime now,
            double rpms,
            bool rising,
            double minDt,
            double minRate,
            ref double targetRate)
        {
            history.Push(now, rpms);
            history.TrimOlderThan(now, 400.0);

            if (history.Count >= 3)
            {
                history.GetOldest(out DateTime oldestUtc, out double oldestRpms);
                double dt = (now - oldestUtc).TotalSeconds;
                double delta = rising ? (rpms - oldestRpms) : (oldestRpms - rpms);
                if (dt >= minDt && dt <= 0.6 && delta > 35.0)
                {
                    double rate = delta / dt;
                    if (rate >= minRate && rate <= 12000.0)
                    {
                        targetRate = rate;
                    }
                }
            }
        }

        private bool TryRecordCompletedUpshift(
            int fromGear,
            DateTime shiftTimeUtc,
            CarDataProfile carProfile,
            CarShiftConfig carConfig,
            double fallbackMaxRpm)
        {
            if (_lastHighThrottleUtc == DateTime.MinValue ||
                (shiftTimeUtc - _lastHighThrottleUtc).TotalMilliseconds > 350.0)
            {
                return false;
            }

            double targetRedline = GetTargetRedline(fromGear, carProfile, fallbackMaxRpm);
            double minShiftRpm = targetRedline > 0 ? Math.Max(3000.0, targetRedline * 0.78) : 3000.0;
            if (_peakRpmInPull < minShiftRpm)
            {
                return false;
            }

            double? reactionMs = null;
            if (_upshiftBeepFiredInGear)
            {
                double rx = (shiftTimeUtc - _upshiftBeepUtc).TotalMilliseconds;
                if (rx >= MinReactionMs && rx <= MaxReactionMs)
                {
                    reactionMs = rx;
                }
            }

            double climb = _upshiftBeepClimbRate > 50.0 ? _upshiftBeepClimbRate : _lastCleanClimbRateRpmPerSec;
            double? climbRate = climb > 50.0 ? climb : (double?)null;

            GearUpshiftStats stats = GetOrCreateStats(carConfig, fromGear);
            stats.RecordShift(_peakRpmInPull, _limiterHitInPull, reactionMs, climbRate);
            return true;
        }

        private bool TryRecordCompletedDownshift(
            int fromGear,
            DateTime shiftTimeUtc,
            CarShiftConfig carConfig)
        {
            if (_lastDecelUtc == DateTime.MinValue ||
                (shiftTimeUtc - _lastDecelUtc).TotalMilliseconds > 400.0)
            {
                return false;
            }

            if (_lastRpmsInGear < 1200.0)
            {
                return false;
            }

            double? reactionMs = null;
            if (_downshiftBeepFiredInGear)
            {
                double rx = (shiftTimeUtc - _downshiftBeepUtc).TotalMilliseconds;
                if (rx >= MinReactionMs && rx <= MaxReactionMs)
                {
                    reactionMs = rx;
                }
            }

            double drop = _downshiftBeepDropRate > 100.0 ? _downshiftBeepDropRate : _lastCleanDropRateRpmPerSec;
            double? dropRate = drop > 100.0 ? drop : (double?)null;

            GearUpshiftStats stats = GetOrCreateStats(carConfig, fromGear);
            stats.RecordDownshift(_lastRpmsInGear, reactionMs, dropRate);
            return true;
        }

        private static GearUpshiftStats GetOrCreateStats(CarShiftConfig carConfig, int gear)
        {
            if (carConfig.UpshiftStatsByGear == null)
            {
                carConfig.UpshiftStatsByGear = new Dictionary<int, GearUpshiftStats>();
            }

            if (!carConfig.UpshiftStatsByGear.TryGetValue(gear, out GearUpshiftStats stats) || stats == null)
            {
                stats = new GearUpshiftStats();
                carConfig.UpshiftStatsByGear[gear] = stats;
            }

            return stats;
        }

        private static double GetTargetRedline(int gear, CarDataProfile profile, double fallbackMaxRpm)
        {
            if (profile != null && profile.TryGetGearRedline(gear, out int profileRedline) && profileRedline > 0)
            {
                return profileRedline;
            }

            return fallbackMaxRpm > 0 ? fallbackMaxRpm : 0;
        }

        /// <summary>
        /// Computes overall upshift/downshift statistics, per-gear optimal offsets & RPMs (up & down),
        /// and a recommended overall upshift offset for the car.
        /// </summary>
        public static CarUpshiftAnalysisSummary ComputeSummary(
            CarDataProfile carProfile,
            CarShiftConfig carConfig,
            int maxGear,
            double fallbackMaxRpm = 0)
        {
            var summary = new CarUpshiftAnalysisSummary();
            if (carConfig?.UpshiftStatsByGear == null || carConfig.UpshiftStatsByGear.Count == 0)
            {
                return summary;
            }

            var allUpReactions = new List<double>();
            var allDownReactions = new List<double>();
            double weightedDeltaSum = 0;
            int weightedDeltaCount = 0;

            foreach (var kv in carConfig.UpshiftStatsByGear)
            {
                GearUpshiftStats st = kv.Value;
                if (st == null)
                {
                    continue;
                }

                st.EnsureLists();
                summary.TotalUpshifts += st.TotalUpshifts;
                summary.TotalDownshifts += st.TotalDownshifts;
                summary.TotalLimiterHits += st.LimiterHits;
                allUpReactions.AddRange(st.RecentReactionMs);
                allDownReactions.AddRange(st.RecentDownshiftReactionMs);

                double redline = GetTargetRedline(kv.Key, carProfile, fallbackMaxRpm);
                if (redline > 0 && st.RecentShiftRpms.Count > 0)
                {
                    foreach (double rpm in st.RecentShiftRpms)
                    {
                        weightedDeltaSum += (rpm - redline);
                        weightedDeltaCount++;
                    }
                }
            }

            summary.OverallMedianReactionMs = ComputeMedian(allUpReactions);
            summary.OverallMedianDownshiftReactionMs = ComputeMedian(allDownReactions);
            summary.OverallAverageDeltaFromRedlineRpm = weightedDeltaCount > 0
                ? weightedDeltaSum / weightedDeltaCount
                : 0.0;

            int effectiveMaxGear = Math.Max(maxGear, carProfile?.MaxGearInProfile ?? 0);
            foreach (int g in carConfig.UpshiftStatsByGear.Keys)
            {
                if (g > effectiveMaxGear)
                {
                    effectiveMaxGear = g;
                }
            }

            var perGearUpOffsets = new List<double>();

            for (int g = 1; g <= effectiveMaxGear; g++)
            {
                carConfig.UpshiftStatsByGear.TryGetValue(g, out GearUpshiftStats st);
                if (st == null || (st.TotalUpshifts <= 0 && st.TotalDownshifts <= 0))
                {
                    continue;
                }

                st.EnsureLists();
                double targetRedline = GetTargetRedline(g, carProfile, fallbackMaxRpm);

                var rec = new GearUpshiftRecommendation
                {
                    Gear = g,
                    SampleCount = st.TotalUpshifts,
                    LimiterHitCount = st.LimiterHits,
                    DownshiftSampleCount = st.TotalDownshifts
                };

                // 1. Upshift analysis & optimal offset (all gears except top gear)
                if (g < effectiveMaxGear && st.TotalUpshifts > 0)
                {
                    double avgShiftRpm = ComputeAverage(st.RecentShiftRpms);
                    double gearMedianRx = ComputeMedian(st.RecentReactionMs);
                    double gearClimbRate = ComputeMedian(st.RecentClimbRates);
                    double recentLimiterRate = st.RecentLimiterHits.Count > 0
                        ? (double)CountTrue(st.RecentLimiterHits) / st.RecentLimiterHits.Count
                        : (double)st.LimiterHits / st.TotalUpshifts;

                    rec.LimiterHitRate = recentLimiterRate;
                    rec.AverageShiftRpm = Math.Round(avgShiftRpm, 0);
                    rec.DeltaFromRedlineRpm = targetRedline > 0 && avgShiftRpm > 0 ? Math.Round(avgShiftRpm - targetRedline, 0) : 0;
                    rec.MedianReactionMs = Math.Round(gearMedianRx, 0);
                    rec.MedianClimbRateRpmPerSec = Math.Round(gearClimbRate, 0);

                    if (targetRedline > 0)
                    {
                        double effectiveRxMs = st.RecentReactionMs.Count >= 2
                            ? gearMedianRx
                            : (summary.OverallMedianReactionMs > 0 ? summary.OverallMedianReactionMs : gearMedianRx);

                        double suggested = 0;
                        if (gearClimbRate > 50.0 && effectiveRxMs > 0)
                        {
                            double leadRpm = gearClimbRate * (effectiveRxMs / 1000.0);
                            if (recentLimiterRate >= 0.20)
                            {
                                leadRpm += Math.Min(120.0, gearClimbRate * 0.04);
                            }

                            double maxLead = Math.Min(1200.0, targetRedline * 0.22);
                            leadRpm = Math.Max(30.0, Math.Min(maxLead, leadRpm));
                            suggested = targetRedline - leadRpm;
                        }
                        else if (gearClimbRate > 50.0 && st.LimiterHits > 0)
                        {
                            double leadRpm = Math.Max(60.0, Math.Min(1000.0, gearClimbRate * 0.18));
                            suggested = targetRedline - leadRpm;
                        }
                        else if (st.RecentShiftRpms.Count >= 2 && avgShiftRpm > 0)
                        {
                            double currentTrigger = ShiftEvaluator.ComputeUpshiftRpm(g, carProfile, carConfig, fallbackMaxRpm);
                            if (currentTrigger > 0)
                            {
                                double delta = avgShiftRpm - targetRedline;
                                suggested = Math.Max(targetRedline * 0.78, Math.Min(targetRedline - 30.0, currentTrigger - delta));
                            }
                        }

                        if (suggested > 0)
                        {
                            int roundedUp = (int)(Math.Round(suggested / 10.0) * 10.0);
                            rec.SuggestedUpshiftRpm = roundedUp;
                            rec.SuggestedUpshiftOffsetRpm = (int)Math.Round(roundedUp - targetRedline);
                            perGearUpOffsets.Add(rec.SuggestedUpshiftOffsetRpm);
                        }
                    }
                }

                // 2. Downshift analysis & optimal offset (gears 2 .. topGear)
                if (g >= 2 && st.TotalDownshifts > 0)
                {
                    double avgDownRpm = ComputeAverage(st.RecentDownshiftRpms);
                    double gearDownRx = ComputeMedian(st.RecentDownshiftReactionMs);
                    double gearDropRate = ComputeMedian(st.RecentDropRates);

                    rec.AverageDownshiftRpm = Math.Round(avgDownRpm, 0);
                    rec.MedianDownshiftReactionMs = Math.Round(gearDownRx, 0);
                    rec.MedianDropRateRpmPerSec = Math.Round(gearDropRate, 0);

                    double baseDownshiftRpm = ShiftEvaluator.ComputeDownshiftRpm(g, carProfile, carConfig, fallbackMaxRpm, ignoreCustomOverride: true);
                    if (baseDownshiftRpm > 0 && gearDropRate > 100.0)
                    {
                        double effectiveDownRxMs = st.RecentDownshiftReactionMs.Count >= 2
                            ? gearDownRx
                            : (summary.OverallMedianDownshiftReactionMs > 0
                                ? summary.OverallMedianDownshiftReactionMs
                                : (gearDownRx > 0 ? gearDownRx : summary.OverallMedianReactionMs));

                        if (effectiveDownRxMs > 0)
                        {
                            double leadRpm = gearDropRate * (effectiveDownRxMs / 1000.0);
                            double maxLead = Math.Min(900.0, baseDownshiftRpm * 0.18);
                            leadRpm = Math.Max(20.0, Math.Min(maxLead, leadRpm));

                            double suggestedDown = baseDownshiftRpm + leadRpm;

                            // Safety ceiling: even with 0ms instantaneous reaction, stay below lower-gear redline
                            double lowerRedline = GetTargetRedline(g - 1, carProfile, fallbackMaxRpm);
                            if (lowerRedline > 0 &&
                                carConfig.GearRatios.TryGetValue(g, out double rCurr) &&
                                carConfig.GearRatios.TryGetValue(g - 1, out double rLower) &&
                                rCurr > 0 && rLower > rCurr)
                            {
                                double safeHardCeiling = (lowerRedline - 100.0) * (rCurr / rLower);
                                suggestedDown = Math.Min(suggestedDown, safeHardCeiling);
                            }

                            // Never cross near the upshift threshold
                            double upThreshold = rec.HasUpshiftSuggestion
                                ? rec.SuggestedUpshiftRpm
                                : ShiftEvaluator.ComputeUpshiftRpm(g, carProfile, carConfig, fallbackMaxRpm);
                            if (upThreshold > 0)
                            {
                                suggestedDown = Math.Min(suggestedDown, upThreshold - 400.0);
                            }

                            if (suggestedDown > baseDownshiftRpm + 15.0)
                            {
                                int roundedDown = (int)(Math.Round(suggestedDown / 10.0) * 10.0);
                                rec.SuggestedDownshiftRpm = roundedDown;
                                rec.SuggestedDownshiftOffsetRpm = (int)Math.Round(roundedDown - baseDownshiftRpm);
                            }
                        }
                    }
                }

                summary.PerGear[g] = rec;
            }

            if (perGearUpOffsets.Count > 0)
            {
                double overall = ComputeMedian(perGearUpOffsets);
                summary.SuggestedOverallUpshiftOffsetRpm = (int)(Math.Round(overall / 10.0) * 10.0);
            }

            return summary;
        }

        private static double ComputeAverage(List<double> values)
        {
            if (values == null || values.Count == 0)
            {
                return 0.0;
            }

            double sum = 0.0;
            for (int i = 0; i < values.Count; i++)
            {
                sum += values[i];
            }
            return sum / values.Count;
        }

        private static int CountTrue(List<bool> values)
        {
            int c = 0;
            for (int i = 0; i < values.Count; i++)
            {
                if (values[i]) c++;
            }
            return c;
        }

        public static double ComputeMedian(IList<double> values)
        {
            if (values == null || values.Count == 0)
            {
                return 0.0;
            }

            var sorted = new double[values.Count];
            values.CopyTo(sorted, 0);
            Array.Sort(sorted);

            int mid = sorted.Length / 2;
            return (sorted.Length % 2 == 1)
                ? sorted[mid]
                : (sorted[mid - 1] + sorted[mid]) * 0.5;
        }

        private struct RpmRingBuffer
        {
            private const int BufferMask = MaxHistoryPoints - 1;
            private readonly DateTime[] _timestamps;
            private readonly double[] _rpms;
            private int _head;
            private int _count;

            public int Count => _count;

            public RpmRingBuffer(int capacity)
            {
                _timestamps = new DateTime[MaxHistoryPoints];
                _rpms = new double[MaxHistoryPoints];
                _head = 0;
                _count = 0;
            }

            public void Clear()
            {
                _head = 0;
                _count = 0;
            }

            public void Push(DateTime ts, double rpm)
            {
                if (_count < MaxHistoryPoints)
                {
                    int idx = (_head + _count) & BufferMask;
                    _timestamps[idx] = ts;
                    _rpms[idx] = rpm;
                    _count++;
                }
                else
                {
                    _timestamps[_head] = ts;
                    _rpms[_head] = rpm;
                    _head = (_head + 1) & BufferMask;
                }
            }

            public void TrimOlderThan(DateTime now, double maxAgeMs)
            {
                while (_count > 2 && (now - _timestamps[_head]).TotalMilliseconds > maxAgeMs)
                {
                    _head = (_head + 1) & BufferMask;
                    _count--;
                }
            }

            public void GetOldest(out DateTime ts, out double rpm)
            {
                ts = _timestamps[_head];
                rpm = _rpms[_head];
            }
        }
    }
}
