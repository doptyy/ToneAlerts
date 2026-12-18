using System;
using ToneAlerts.Core.Data;
using ToneAlerts.Core.Settings;

namespace ToneAlerts.Core.Evaluation
{
    public sealed class ShiftEvaluator
    {
        private int _lastGear = int.MinValue;
        private int _lastForwardGear = int.MinValue;
        private bool _wasDecelerating;
        private double _previousRpms;
        private DateTime _previousTimestampUtc = DateTime.MinValue;
        private DateTime _lastGearChangeUtc = DateTime.MinValue;

        private bool _upshiftFired;
        private DateTime _lastUpshiftBeepUtc = DateTime.MinValue;

        private bool _downshiftArmed;
        private bool _downshiftFired;
        private DateTime _lastDownshiftBeepUtc = DateTime.MinValue;

        public void Reset()
        {
            _lastGear = int.MinValue;
            _lastForwardGear = int.MinValue;
            _wasDecelerating = false;
            _previousRpms = 0;
            _previousTimestampUtc = DateTime.MinValue;
            _lastGearChangeUtc = DateTime.MinValue;
            _upshiftFired = false;
            _lastUpshiftBeepUtc = DateTime.MinValue;
            _downshiftArmed = false;
            _downshiftFired = false;
            _lastDownshiftBeepUtc = DateTime.MinValue;
        }

        public static double ComputeUpshiftRpm(
            int gearNumber,
            CarDataProfile carProfile,
            CarShiftConfig carConfig,
            double fallbackMaxRpm)
        {
            if (gearNumber < 1)
            {
                return 0;
            }

            if (carConfig != null &&
                carConfig.CustomUpshiftRpmByGear.Count > 0 &&
                carConfig.CustomUpshiftRpmByGear.TryGetValue(gearNumber, out int custom) &&
                custom > 0)
            {
                return custom;
            }

            double baseRedline = 0;
            if (carProfile != null && carProfile.TryGetGearRedline(gearNumber, out int profileRedline))
            {
                baseRedline = profileRedline;
            }
            else if (fallbackMaxRpm > 0)
            {
                baseRedline = fallbackMaxRpm;
            }

            if (baseRedline <= 0)
            {
                return 0;
            }

            int offset = carConfig?.UpshiftRpmOffset ?? 0;
            return Math.Max(500.0, baseRedline + offset);
        }

        public static double ComputeDownshiftRpm(
            int gearNumber,
            CarDataProfile carProfile,
            CarShiftConfig carConfig,
            double fallbackMaxRpm,
            bool ignoreCustomOverride = false)
        {
            if (gearNumber <= 1)
            {
                return 0;
            }

            if (!ignoreCustomOverride &&
                carConfig != null &&
                carConfig.CustomDownshiftRpmByGear.Count > 0 &&
                carConfig.CustomDownshiftRpmByGear.TryGetValue(gearNumber, out int custom) &&
                custom > 0)
            {
                return custom;
            }

            int lowerGear = gearNumber - 1;
            double lowerRedline = 0;
            if (carProfile != null && carProfile.TryGetGearRedline(lowerGear, out int lowerProfileRedline))
            {
                lowerRedline = lowerProfileRedline;
            }
            else if (carProfile != null && carProfile.TryGetGearRedline(gearNumber, out int currentProfileRedline))
            {
                lowerRedline = currentProfileRedline;
            }
            else if (fallbackMaxRpm > 0)
            {
                lowerRedline = fallbackMaxRpm;
            }

            if (lowerRedline <= 0)
            {
                return 0;
            }

            if (carConfig != null &&
                carConfig.DownshiftMode == DownshiftCalculationMode.GearRatioBased &&
                carConfig.GearRatios.Count > 1 &&
                carConfig.GearRatios.TryGetValue(gearNumber, out double ratioCurrent) &&
                carConfig.GearRatios.TryGetValue(lowerGear, out double ratioLower) &&
                ratioCurrent > 0 &&
                ratioLower > ratioCurrent)
            {
                double targetLowerGearRpm = Math.Max(500.0, lowerRedline + carConfig.DownshiftRpmMargin);
                return Math.Round(targetLowerGearRpm * (ratioCurrent / ratioLower), 0);
            }

            double pct = carConfig?.FallbackDownshiftRedlinePercent ?? 0.68;
            if (double.IsNaN(pct) || double.IsInfinity(pct))
            {
                pct = 0.68;
            }
            pct = Math.Max(0.20, Math.Min(0.95, pct));
            return Math.Round(lowerRedline * pct, 0);
        }

        public ShiftEvaluationResult Evaluate(
            TelemetrySnapshot telemetry,
            CarDataProfile carProfile,
            CarShiftConfig carConfig,
            PluginSettings settings)
        {
            var result = new ShiftEvaluationResult();

            if (telemetry == null || settings == null || !telemetry.GameRunning)
            {
                Reset();
                result.UpshiftSuppressed = true;
                result.DownshiftSuppressed = true;
                return result;
            }

            if (settings.OnlyActiveInIRacing &&
                !string.Equals(telemetry.GameName, "IRacing", StringComparison.OrdinalIgnoreCase))
            {
                Reset();
                result.UpshiftSuppressed = true;
                result.DownshiftSuppressed = true;
                return result;
            }

            DateTime now = telemetry.TimestampUtc;
            ParseGearFast(telemetry.Gear, out bool isForward, out bool isNeutral, out bool isReverse, out int gearNum);

            result.ParsedGear = isForward ? gearNum : 0;
            int effectiveMaxGears = Math.Max(telemetry.MaxGears, carProfile?.MaxGearInProfile ?? 0);
            result.EffectiveMaxGears = effectiveMaxGears;

            bool isUnknownGear = !isForward && !isNeutral && !isReverse;
            int gearStateKey = isForward ? gearNum : (isReverse ? -1 : 0);
            bool gearChanged = _lastGear != gearStateKey;

            double rpmRatePerSec = 0;
            if (!gearChanged && _previousTimestampUtc != DateTime.MinValue)
            {
                double dt = (now - _previousTimestampUtc).TotalSeconds;
                if (dt > 0.001 && dt < 2.0)
                {
                    rpmRatePerSec = (telemetry.Rpms - _previousRpms) / dt;
                }
            }

            _previousRpms = telemetry.Rpms;
            _previousTimestampUtc = now;

            bool globalSuppressed =
                isUnknownGear ||
                (settings.SuppressInNeutral && isNeutral) ||
                (settings.SuppressInReverse && isReverse) ||
                (settings.SuppressInPitLane && telemetry.IsInPitLane) ||
                (isForward && telemetry.SpeedKmh < settings.MinActiveSpeedKmh);

            if (globalSuppressed)
            {
                _upshiftFired = false;
                _downshiftFired = false;
                _downshiftArmed = false;
                _lastGear = gearStateKey;
                if (isReverse)
                {
                    _lastForwardGear = int.MinValue;
                }
                result.UpshiftSuppressed = true;
                result.DownshiftSuppressed = true;
                return result;
            }

            int effectiveGearForUpshift = isForward ? gearNum : 1;
            double upshiftRpm = ComputeUpshiftRpm(effectiveGearForUpshift, carProfile, carConfig, telemetry.MaxRpm);
            double downshiftRpm = isForward
                ? ComputeDownshiftRpm(gearNum, carProfile, carConfig, telemetry.MaxRpm)
                : 0;
            result.UpshiftTriggerRpm = upshiftRpm;
            result.DownshiftTriggerRpm = downshiftRpm;

            bool isDecelerating =
                telemetry.Brake >= settings.MinBrakePercentForDownshift ||
                (telemetry.Throttle <= settings.MaxThrottlePercentForDownshift &&
                 (gearChanged ? _wasDecelerating : rpmRatePerSec <= -settings.MinRpmDropPerSecond));

            // Detect gear transitions (using _lastForwardGear so H-pattern 4 -> N -> 3 still recognizes downshift)
            if (gearChanged)
            {
                bool shiftedDown = isForward && _lastForwardGear != int.MinValue && gearNum < _lastForwardGear;
                _lastGear = gearStateKey;
                if (isForward)
                {
                    _lastForwardGear = gearNum;
                }
                _lastGearChangeUtc = now;
                _upshiftFired = false;
                _downshiftFired = false;
                _lastUpshiftBeepUtc = DateTime.MinValue;
                _lastDownshiftBeepUtc = DateTime.MinValue;

                // After a downshift while braking/decelerating, keep downshift armed
                // so sequential multi-gear braking zones work smoothly once cooldown expires.
                _downshiftArmed = shiftedDown && isDecelerating;
            }
            else if (isForward)
            {
                _lastForwardGear = gearNum;
            }

            _wasDecelerating = isDecelerating;

            bool inPostShiftCooldown = (now - _lastGearChangeUtc).TotalMilliseconds < settings.PostShiftCooldownMs;

            bool upshiftSuppressed =
                !settings.EnableUpshiftAlert ||
                upshiftRpm <= 0 ||
                (isForward && settings.SuppressUpshiftInTopGear && effectiveMaxGears > 0 && gearNum >= effectiveMaxGears);

            bool downshiftSuppressed =
                !isForward ||
                !settings.EnableDownshiftAlert ||
                downshiftRpm <= 0 ||
                (settings.SuppressDownshiftInFirstGear && gearNum <= 1);

            result.UpshiftSuppressed = upshiftSuppressed;
            result.DownshiftSuppressed = downshiftSuppressed;

            int hysteresis = Math.Max(0, settings.HysteresisRpm);

            // Keep downshift armed whenever RPM is safely above the downshift hysteresis band,
            // even on ticks where an upshift alert returns early. Require strictly > downshiftRpm
            // so HysteresisRpm == 0 cannot both re-arm and fire on the same tick at exact equality.
            if (!downshiftSuppressed && telemetry.Rpms > downshiftRpm && telemetry.Rpms >= downshiftRpm + hysteresis)
            {
                _downshiftArmed = true;
                _downshiftFired = false;
            }

            // 1. Evaluate Upshift
            if (!upshiftSuppressed)
            {
                if (telemetry.Rpms >= upshiftRpm)
                {
                    result.IsUpshiftActive = true;
                    if (!inPostShiftCooldown)
                    {
                        if (!_upshiftFired)
                        {
                            _upshiftFired = true;
                            _lastUpshiftBeepUtc = now;
                            result.Alert = ShiftAlertType.Upshift;
                            return result;
                        }

                        if (settings.EnableUpshiftRepeat)
                        {
                            int repeatMs = settings.UseCarBlinkIntervalForUpshiftRepeat &&
                                           carProfile != null &&
                                           carProfile.RedlineBlinkInterval > 0
                                ? Math.Max(50, carProfile.RedlineBlinkInterval)
                                : Math.Max(50, settings.UpshiftRepeatIntervalMs);

                            if ((now - _lastUpshiftBeepUtc).TotalMilliseconds >= repeatMs)
                            {
                                _lastUpshiftBeepUtc = now;
                                result.Alert = ShiftAlertType.Upshift;
                                return result;
                            }
                        }
                    }
                }
                else if (telemetry.Rpms <= upshiftRpm - hysteresis)
                {
                    _upshiftFired = false;
                }
            }

            // 2. Evaluate Downshift
            if (!downshiftSuppressed)
            {
                bool decelConditionMet = !settings.RequireDecelerationForDownshift || isDecelerating;

                if (telemetry.Rpms <= downshiftRpm)
                {
                    if (_downshiftArmed && decelConditionMet && !inPostShiftCooldown)
                    {
                        result.IsDownshiftActive = true;
                        if (!_downshiftFired)
                        {
                            _downshiftFired = true;
                            _lastDownshiftBeepUtc = now;
                            result.Alert = ShiftAlertType.Downshift;
                            return result;
                        }

                        if (settings.EnableDownshiftRepeat)
                        {
                            int repeatMs = Math.Max(50, settings.DownshiftRepeatIntervalMs);
                            if ((now - _lastDownshiftBeepUtc).TotalMilliseconds >= repeatMs)
                            {
                                _lastDownshiftBeepUtc = now;
                                result.Alert = ShiftAlertType.Downshift;
                                return result;
                            }
                        }
                    }
                }
            }

            return result;
        }

        internal static void ParseGearFast(
            string raw,
            out bool isForward,
            out bool isNeutral,
            out bool isReverse,
            out int gearNum)
        {
            isForward = false;
            isNeutral = false;
            isReverse = false;
            gearNum = 0;

            if (string.IsNullOrEmpty(raw))
            {
                isNeutral = true;
                return;
            }

            int start = 0;
            int end = raw.Length - 1;
            while (start <= end && char.IsWhiteSpace(raw[start])) start++;
            while (end >= start && char.IsWhiteSpace(raw[end])) end--;

            int len = end - start + 1;
            if (len <= 0)
            {
                isNeutral = true;
                return;
            }

            if (len == 1)
            {
                char c = raw[start];
                if (c >= '1' && c <= '9')
                {
                    isForward = true;
                    gearNum = c - '0';
                }
                else if (c == '0' || c == 'N' || c == 'n')
                {
                    isNeutral = true;
                }
                else if (c == 'R' || c == 'r')
                {
                    isReverse = true;
                }
                return;
            }

            if (len == 2 && raw[start] == '-' && raw[end] == '1')
            {
                isReverse = true;
                return;
            }

            int parsed = 0;
            for (int i = start; i <= end; i++)
            {
                char c = raw[i];
                if (c < '0' || c > '9')
                {
                    return;
                }
                parsed = parsed * 10 + (c - '0');
            }

            if (parsed == 0)
            {
                isNeutral = true;
            }
            else if (parsed > 0)
            {
                isForward = true;
                gearNum = parsed;
            }
        }
    }
}
