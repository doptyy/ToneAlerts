using System;
using System.Collections.Generic;
using ToneAlerts.Core.Settings;

namespace ToneAlerts.Core.Evaluation
{
    /// <summary>
    /// Samples RPM / SpeedKmh per forward gear during steady-state driving
    /// to automatically populate per-car gear ratios when ratios are not manually entered.
    /// Because RPM / SpeedKmh is strictly proportional to GearRatio * FinalDrive / TireCircumference,
    /// the quotient Ratio(g) / Ratio(g-1) is exact and independent of final drive or units.
    /// Uses consecutive-sample stability gating, median/IQR outlier rejection, and physical
    /// monotonicity validation so wheelspin, clutch slip, and shift transients are rejected.
    /// </summary>
    public sealed class GearRatioLearner
    {
        private readonly Dictionary<int, GearSampleBuffer> _buffers = new Dictionary<int, GearSampleBuffer>();
        private int _lastGear = -1;
        private DateTime _gearEnteredUtc = DateTime.MinValue;

        public double MinSpeedKmh { get; set; } = 20.0;
        public double MinRpm { get; set; } = 2000.0;
        public double MaxClutchPercent { get; set; } = 5.0;
        public double MinThrottlePercent { get; set; } = 0.0;
        public double MaxThrottlePercent { get; set; } = 100.0;
        public double MaxBrakePercent { get; set; } = 1.0;
        public int GearSettleMs { get; set; } = 200;
        public int RequiredSamplesPerGear { get; set; } = 8;
        public int MinStableDurationMs { get; set; } = 380;
        public double MaxStepDeviationRatio { get; set; } = 0.02;
        public double MaxSpreadRatio { get; set; } = 0.025;

        public void Reset()
        {
            _buffers.Clear();
            _lastGear = -1;
            _gearEnteredUtc = DateTime.MinValue;
        }

        public bool Update(TelemetrySnapshot telemetry, int gearNumber, CarShiftConfig carConfig)
        {
            if (telemetry == null || carConfig == null || gearNumber < 1)
            {
                return false;
            }

            if (gearNumber != _lastGear)
            {
                _lastGear = gearNumber;
                _gearEnteredUtc = telemetry.TimestampUtc;
                if (_buffers.TryGetValue(gearNumber, out GearSampleBuffer existingBuf))
                {
                    existingBuf.LastRawRatio = 0;
                    existingBuf.LastSampleUtc = DateTime.MinValue;
                }
                return false;
            }

            // Do not overwrite ratios already defined/learned for this gear
            if (carConfig.GearRatios.TryGetValue(gearNumber, out double existing) && existing > 0)
            {
                return false;
            }

            if (telemetry.IsInPitLane ||
                telemetry.SpeedKmh < MinSpeedKmh ||
                telemetry.Rpms < MinRpm ||
                telemetry.Clutch > MaxClutchPercent ||
                telemetry.Throttle < MinThrottlePercent ||
                telemetry.Throttle > MaxThrottlePercent ||
                telemetry.Brake > MaxBrakePercent)
            {
                ResetLastRaw(gearNumber);
                return false;
            }

            if ((telemetry.TimestampUtc - _gearEnteredUtc).TotalMilliseconds < GearSettleMs)
            {
                return false;
            }

            double ratioSample = telemetry.Rpms / telemetry.SpeedKmh;
            if (double.IsNaN(ratioSample) || double.IsInfinity(ratioSample) || ratioSample <= 0)
            {
                return false;
            }

            if (!_buffers.TryGetValue(gearNumber, out GearSampleBuffer buf))
            {
                buf = new GearSampleBuffer();
                _buffers[gearNumber] = buf;
            }

            // Require consecutive sample stability to reject active wheelspin and clutch slip
            double gapMs = buf.LastSampleUtc == DateTime.MinValue
                ? double.MaxValue
                : (telemetry.TimestampUtc - buf.LastSampleUtc).TotalMilliseconds;

            double prevRaw = buf.LastRawRatio;
            buf.LastRawRatio = ratioSample;
            buf.LastSampleUtc = telemetry.TimestampUtc;

            if (prevRaw <= 0 || gapMs > 250.0 || gapMs < 0)
            {
                // Anchor tick; wait for next consecutive tick to verify stability
                buf.AccumulatedStableMs = 0;
                return false;
            }

            double stepDeviation = Math.Abs(ratioSample - prevRaw) / prevRaw;
            if (stepDeviation > MaxStepDeviationRatio)
            {
                buf.AccumulatedStableMs = 0;
                return false;
            }

            buf.Samples.Add(ratioSample);
            buf.AccumulatedStableMs += Math.Min(gapMs, 100.0);

            int maxWindow = Math.Max(RequiredSamplesPerGear * 4, 60);
            if (buf.Samples.Count > maxWindow)
            {
                buf.Samples.RemoveRange(0, buf.Samples.Count - maxWindow);
            }

            if (buf.Samples.Count < RequiredSamplesPerGear || buf.AccumulatedStableMs < MinStableDurationMs)
            {
                return false;
            }

            if (!TryComputeConsistentRatio(buf, out double learned))
            {
                return false;
            }

            if (!IsPhysicallyMonotonic(gearNumber, learned, carConfig.GearRatios))
            {
                // Physically impossible relative to existing gears; discard noisy window
                buf.Samples.Clear();
                return false;
            }

            carConfig.GearRatios[gearNumber] = Math.Round(learned, 3);
            buf.Samples.Clear();
            buf.AccumulatedStableMs = 0;
            return true;
        }

        private void ResetLastRaw(int gearNumber)
        {
            if (_buffers.TryGetValue(gearNumber, out GearSampleBuffer buf))
            {
                buf.LastRawRatio = 0;
                buf.LastSampleUtc = DateTime.MinValue;
                buf.AccumulatedStableMs = 0;
            }
        }

        private bool TryComputeConsistentRatio(GearSampleBuffer buf, out double result)
        {
            result = 0;
            List<double> samples = buf.Samples;
            int count = samples.Count;
            if (count < RequiredSamplesPerGear)
            {
                return false;
            }

            double[] sorted = buf.EnsureSortScratchCapacity(count);
            samples.CopyTo(0, sorted, 0, count);
            Array.Sort(sorted, 0, count);

            double median = sorted[count / 2];
            if (median <= 0)
            {
                return false;
            }

            double q25 = sorted[count / 4];
            double q75 = sorted[(count * 3) / 4];
            double iqrRatio = (q75 - q25) / median;
            if (iqrRatio > MaxSpreadRatio)
            {
                return false;
            }

            // Average inliers within +/- 2% of median
            double inlierSum = 0;
            int inlierCount = 0;
            double tol = median * 0.02;
            for (int i = 0; i < count; i++)
            {
                if (Math.Abs(sorted[i] - median) <= tol)
                {
                    inlierSum += sorted[i];
                    inlierCount++;
                }
            }

            int minInliers = (int)Math.Ceiling(RequiredSamplesPerGear * 0.75);
            if (inlierCount < minInliers)
            {
                return false;
            }

            result = inlierSum / inlierCount;
            return true;
        }

        private static bool IsPhysicallyMonotonic(int gearNumber, double candidateRatio, Dictionary<int, double> existingRatios)
        {
            if (existingRatios == null || existingRatios.Count == 0)
            {
                return true;
            }

            foreach (var kv in existingRatios)
            {
                if (kv.Value <= 0 || kv.Key == gearNumber)
                {
                    continue;
                }

                // Lower gears must have strictly higher RPM/Speed ratios than higher gears
                if (kv.Key < gearNumber && candidateRatio >= kv.Value * 0.99)
                {
                    return false;
                }

                if (kv.Key > gearNumber && candidateRatio <= kv.Value * 1.01)
                {
                    return false;
                }
            }

            return true;
        }

        private sealed class GearSampleBuffer
        {
            public readonly List<double> Samples = new List<double>(64);
            public double[] SortScratch = new double[64];
            public double LastRawRatio;
            public double AccumulatedStableMs;
            public DateTime LastSampleUtc = DateTime.MinValue;

            public double[] EnsureSortScratchCapacity(int required)
            {
                if (SortScratch.Length < required)
                {
                    SortScratch = new double[Math.Max(required, SortScratch.Length * 2)];
                }

                return SortScratch;
            }
        }
    }
}
