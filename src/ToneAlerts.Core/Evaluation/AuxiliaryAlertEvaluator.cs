using System;
using ToneAlerts.Core.Settings;

namespace ToneAlerts.Core.Evaluation
{
    [Flags]
    public enum AuxiliaryAlertFlags
    {
        None                = 0,
        PitLimiterActivated = 1 << 0,
        PitStopRelease      = 1 << 1,
        AbsActive           = 1 << 2,
        SectorFaster        = 1 << 3,
        SectorSlower        = 1 << 4,
        LapFaster           = 1 << 5,
        LapSlower           = 1 << 6
    }

    /// <summary>
    /// Zero-allocation telemetry evaluator for non-shift alerts:
    /// - Pit speed limiter activation (rising edge)
    /// - Pit stop release ("Go!" once service & mandatory repairs finish)
    /// - ABS activation (with debounce and optional sustained repeat)
    /// - Sector and lap time improvements / losses vs Session Best or Previous Lap
    /// </summary>
    public sealed class AuxiliaryAlertEvaluator
    {
        private const int MaxTrackedSectors = 32;
        private const double MinValidSectorSec = 1.0;
        private const double MinValidLapSec = 5.0;
        private const double PaceDeltaThresholdSec = 0.02;
        private const double PitLimiterDebounceMs = 250.0;
        private const double AbsMinDebounceMs = 80.0;

        private bool _initialized;

        // Pit limiter state
        private bool _prevPitLimiterOn;
        private DateTime _lastPitLimiterAlertUtc = DateTime.MinValue;

        // Pit stop release state
        private bool _prevPitstopActive;
        private int _prevPitServiceStatus;
        private double _prevLastPitStopDurationSec;
        private bool _sawPitServiceInStop;
        private bool _firedReleaseForCurrentStop;

        // ABS state
        private bool _absAlertedInEngagement;
        private DateTime _lastAbsAlertUtc = DateTime.MinValue;

        // Sector & lap pace state
        private int _prevCompletedLaps;
        private int _prevSectorIndex;
        private bool _lapHadPitLane;
        private bool _sawLapValidThisLap;
        private bool _currentLapInvalidated;
        private double _prevLastCompletedSectorTimeSec;
        private double _prevSector1TimeSec;
        private double _prevSector2TimeSec;
        private double _prevSector3TimeSec;
        private int _pendingCompletedSector;
        private int _pendingSectorTicksRemaining;
        private double _bestLapSec;
        private double _prevLapSec;
        private readonly double[] _bestSectorSec = new double[MaxTrackedSectors];
        private readonly double[] _prevLapSectorSec = new double[MaxTrackedSectors];

        public bool IsTrackingPitService => _sawPitServiceInStop;

        public void Reset()
        {
            _initialized = false;
            _prevPitLimiterOn = false;
            _lastPitLimiterAlertUtc = DateTime.MinValue;

            _prevPitstopActive = false;
            _prevPitServiceStatus = 0;
            _prevLastPitStopDurationSec = 0.0;
            _sawPitServiceInStop = false;
            _firedReleaseForCurrentStop = false;

            _absAlertedInEngagement = false;
            _lastAbsAlertUtc = DateTime.MinValue;

            ResetPaceTracking();
        }

        private void ResetPaceTracking()
        {
            _prevCompletedLaps = 0;
            _prevSectorIndex = 0;
            _lapHadPitLane = false;
            _sawLapValidThisLap = false;
            _currentLapInvalidated = false;
            _prevLastCompletedSectorTimeSec = 0.0;
            _prevSector1TimeSec = 0.0;
            _prevSector2TimeSec = 0.0;
            _prevSector3TimeSec = 0.0;
            _pendingCompletedSector = 0;
            _pendingSectorTicksRemaining = 0;
            _bestLapSec = 0.0;
            _prevLapSec = 0.0;
            Array.Clear(_bestSectorSec, 0, _bestSectorSec.Length);
            Array.Clear(_prevLapSectorSec, 0, _prevLapSectorSec.Length);
        }

        public AuxiliaryAlertFlags Evaluate(TelemetrySnapshot snapshot, PluginSettings settings)
        {
            if (snapshot == null || settings == null || !snapshot.GameRunning)
            {
                return AuxiliaryAlertFlags.None;
            }

            DateTime now = snapshot.TimestampUtc;
            bool inPitArea = snapshot.IsInPitLane || snapshot.IsInPitStall;

            if (!_initialized)
            {
                _initialized = true;
                _prevPitLimiterOn = snapshot.PitLimiterOn;
                _prevPitstopActive = snapshot.PitstopActive;
                _prevPitServiceStatus = snapshot.PitServiceStatus;
                _prevLastPitStopDurationSec = snapshot.LastPitStopDurationSec;
                _sawPitServiceInStop = snapshot.IsInPitStall && (snapshot.PitstopActive || snapshot.PitServiceStatus == 1 || snapshot.PitRepairLeftSec > 0.05);
                _firedReleaseForCurrentStop = false;
                _absAlertedInEngagement = snapshot.AbsActive;
                _prevCompletedLaps = snapshot.CompletedLaps;
                _prevSectorIndex = snapshot.CurrentSectorIndex;
                _lapHadPitLane = inPitArea;
                _sawLapValidThisLap = snapshot.IsLapValid;
                _currentLapInvalidated = !snapshot.IsLapValid;
                _prevLastCompletedSectorTimeSec = snapshot.LastCompletedSectorTimeSec;
                _prevSector1TimeSec = snapshot.Sector1TimeSec;
                _prevSector2TimeSec = snapshot.Sector2TimeSec;
                _prevSector3TimeSec = snapshot.Sector3TimeSec;
                return AuxiliaryAlertFlags.None;
            }

            AuxiliaryAlertFlags alerts = AuxiliaryAlertFlags.None;

            // 1. Pit Limiter Activated (rising edge)
            if (settings.EnablePitLimiterAlert &&
                !_prevPitLimiterOn &&
                snapshot.PitLimiterOn &&
                (now - _lastPitLimiterAlertUtc).TotalMilliseconds >= PitLimiterDebounceMs)
            {
                _lastPitLimiterAlertUtc = now;
                alerts |= AuxiliaryAlertFlags.PitLimiterActivated;
            }

            // 2. Pit Stop Release ("Go!" when service & mandatory repairs finish)
            alerts |= EvaluatePitRelease(snapshot, settings, inPitArea);

            // 3. ABS Activation (respects pit/gear/min-speed suppression)
            alerts |= EvaluateAbs(snapshot, settings, now);

            // 4. Sector & Lap Pace Improvements / Losses
            alerts |= EvaluatePace(snapshot, settings, inPitArea);

            _prevPitLimiterOn = snapshot.PitLimiterOn;
            _prevPitstopActive = snapshot.PitstopActive;
            _prevPitServiceStatus = snapshot.PitServiceStatus;
            _prevLastPitStopDurationSec = snapshot.LastPitStopDurationSec;
            _prevCompletedLaps = snapshot.CompletedLaps;
            _prevSectorIndex = snapshot.CurrentSectorIndex;
            _prevLastCompletedSectorTimeSec = snapshot.LastCompletedSectorTimeSec;
            _prevSector1TimeSec = snapshot.Sector1TimeSec;
            _prevSector2TimeSec = snapshot.Sector2TimeSec;
            _prevSector3TimeSec = snapshot.Sector3TimeSec;

            return alerts;
        }

        private AuxiliaryAlertFlags EvaluatePitRelease(TelemetrySnapshot s, PluginSettings settings, bool inPitArea)
        {
            if (!inPitArea)
            {
                _sawPitServiceInStop = false;
                _firedReleaseForCurrentStop = false;
                return AuxiliaryAlertFlags.None;
            }

            bool servicingNow = s.PitstopActive || s.PitServiceStatus == 1;
            if (s.IsInPitStall && (servicingNow || s.PitRepairLeftSec > 0.05))
            {
                if (!_sawPitServiceInStop)
                {
                    _sawPitServiceInStop = true;
                    _firedReleaseForCurrentStop = false;
                }
            }

            bool released = false;
            if (_sawPitServiceInStop && !_firedReleaseForCurrentStop)
            {
                bool statusCompleted = s.PitServiceStatus == 2 && _prevPitServiceStatus != 2;
                bool serviceEnded = _prevPitstopActive && !s.PitstopActive && s.PitRepairLeftSec <= 0.05;
                if (statusCompleted || serviceEnded)
                {
                    released = true;
                }
            }
            else if (!_firedReleaseForCurrentStop &&
                     s.IsInPitStall &&
                     s.LastPitStopDurationSec > 0.5 &&
                     Math.Abs(s.LastPitStopDurationSec - _prevLastPitStopDurationSec) > 0.05)
            {
                // Fallback for sessions where SimHub's LastPitStopDuration updates on stop completion
                released = true;
            }

            if (released)
            {
                _sawPitServiceInStop = false;
                _firedReleaseForCurrentStop = true;
                return settings.EnablePitReleaseAlert ? AuxiliaryAlertFlags.PitStopRelease : AuxiliaryAlertFlags.None;
            }

            return AuxiliaryAlertFlags.None;
        }

        private AuxiliaryAlertFlags EvaluateAbs(TelemetrySnapshot s, PluginSettings settings, DateTime now)
        {
            if (!s.AbsActive)
            {
                _absAlertedInEngagement = false;
                return AuxiliaryAlertFlags.None;
            }

            if (!settings.EnableAbsAlert)
            {
                return AuxiliaryAlertFlags.None;
            }

            if (settings.SuppressInPitLane && (s.IsInPitLane || s.IsInPitStall))
            {
                return AuxiliaryAlertFlags.None;
            }

            if (s.SpeedKmh < settings.MinActiveSpeedKmh)
            {
                return AuxiliaryAlertFlags.None;
            }

            ShiftEvaluator.ParseGearFast(s.Gear, out _, out bool isNeutral, out bool isReverse, out _);
            if (settings.SuppressInNeutral && isNeutral)
            {
                return AuxiliaryAlertFlags.None;
            }

            if (settings.SuppressInReverse && isReverse)
            {
                return AuxiliaryAlertFlags.None;
            }

            double elapsedMs = (now - _lastAbsAlertUtc).TotalMilliseconds;
            if (!_absAlertedInEngagement)
            {
                if (elapsedMs >= AbsMinDebounceMs)
                {
                    _absAlertedInEngagement = true;
                    _lastAbsAlertUtc = now;
                    return AuxiliaryAlertFlags.AbsActive;
                }
            }
            else if (settings.AbsRepeatIntervalMs > 0)
            {
                double repeatMs = Math.Max(60, settings.AbsRepeatIntervalMs);
                if (elapsedMs >= repeatMs)
                {
                    _lastAbsAlertUtc = now;
                    return AuxiliaryAlertFlags.AbsActive;
                }
            }

            return AuxiliaryAlertFlags.None;
        }

        private AuxiliaryAlertFlags EvaluatePace(TelemetrySnapshot s, PluginSettings settings, bool inPitArea)
        {
            // Session reset / restart detection
            if (s.CompletedLaps < _prevCompletedLaps)
            {
                ResetPaceTracking();
                _lapHadPitLane = inPitArea;
                _sawLapValidThisLap = s.IsLapValid;
                _currentLapInvalidated = false;
                return AuxiliaryAlertFlags.None;
            }

            // 1. Lap completed (crossed start/finish)
            if (s.CompletedLaps > _prevCompletedLaps)
            {
                _pendingCompletedSector = 0;
                _pendingSectorTicksRemaining = 0;
                AuxiliaryAlertFlags lapAlert = AuxiliaryAlertFlags.None;
                bool completedLapWasClean = !_lapHadPitLane && _sawLapValidThisLap && !_currentLapInvalidated && s.IsLapValid;

                // Silently record final sector baseline so start/finish plays only the lap cue
                if (_prevSectorIndex >= 1 && _prevSectorIndex < MaxTrackedSectors && completedLapWasClean)
                {
                    if (TryResolveCompletedSectorSeconds(s, _prevSectorIndex, allowUnchangedFallback: true, out double finalSectorSec) &&
                        finalSectorSec >= MinValidSectorSec)
                    {
                        _prevLapSectorSec[_prevSectorIndex] = finalSectorSec;
                        if (_bestSectorSec[_prevSectorIndex] <= 0.0 || finalSectorSec < _bestSectorSec[_prevSectorIndex])
                        {
                            _bestSectorSec[_prevSectorIndex] = finalSectorSec;
                        }
                    }
                }

                double lapSec = s.LastLapTimeSec;
                if (lapSec >= MinValidLapSec && completedLapWasClean)
                {
                    double baseline = settings.PaceComparisonMode == PaceComparisonMode.PreviousLap
                        ? _prevLapSec
                        : _bestLapSec;

                    if (baseline > 0.0)
                    {
                        double delta = lapSec - baseline;
                        if (delta <= -PaceDeltaThresholdSec && settings.EnableLapFasterAlert)
                        {
                            lapAlert |= AuxiliaryAlertFlags.LapFaster;
                        }
                        else if (delta >= PaceDeltaThresholdSec && settings.EnableLapSlowerAlert)
                        {
                            lapAlert |= AuxiliaryAlertFlags.LapSlower;
                        }
                    }

                    _prevLapSec = lapSec;
                    if (_bestLapSec <= 0.0 || lapSec < _bestLapSec)
                    {
                        _bestLapSec = lapSec;
                    }
                }

                // Start fresh flags for the newly started lap. Do not immediately latch invalidation
                // on tick 0 if IsLapValid is still false from the finished lap; wait until IsLapValid
                // has been observed true on this lap before latching any subsequent off-track.
                _lapHadPitLane = inPitArea;
                _sawLapValidThisLap = s.IsLapValid;
                _currentLapInvalidated = false;
                return lapAlert;
            }

            // Track pit-lane and lap-validity flags during the active lap
            if (inPitArea)
            {
                _lapHadPitLane = true;
            }

            if (s.IsLapValid)
            {
                _sawLapValidThisLap = true;
            }
            else if (_sawLapValidThisLap)
            {
                _currentLapInvalidated = true;
            }

            // 2. Intermediate sector completed (e.g. Sector 1 -> 2, Sector 2 -> 3)
            if (s.CurrentSectorIndex > _prevSectorIndex &&
                _prevSectorIndex >= 1 &&
                _prevSectorIndex < MaxTrackedSectors)
            {
                _pendingCompletedSector = _prevSectorIndex;
                _pendingSectorTicksRemaining = 4;
            }

            if (_pendingCompletedSector > 0)
            {
                _pendingSectorTicksRemaining--;
                bool allowFallback = _pendingSectorTicksRemaining <= 0;
                if (TryResolveCompletedSectorSeconds(s, _pendingCompletedSector, allowFallback, out double sectorSec))
                {
                    int completedSector = _pendingCompletedSector;
                    _pendingCompletedSector = 0;
                    _pendingSectorTicksRemaining = 0;

                    if (sectorSec >= MinValidSectorSec &&
                        !_lapHadPitLane &&
                        _sawLapValidThisLap &&
                        !_currentLapInvalidated &&
                        s.IsLapValid)
                    {
                        double baseline = settings.PaceComparisonMode == PaceComparisonMode.PreviousLap
                            ? _prevLapSectorSec[completedSector]
                            : _bestSectorSec[completedSector];

                        AuxiliaryAlertFlags sectorAlert = AuxiliaryAlertFlags.None;
                        if (baseline > 0.0)
                        {
                            double delta = sectorSec - baseline;
                            if (delta <= -PaceDeltaThresholdSec && settings.EnableSectorFasterAlert)
                            {
                                sectorAlert |= AuxiliaryAlertFlags.SectorFaster;
                            }
                            else if (delta >= PaceDeltaThresholdSec && settings.EnableSectorSlowerAlert)
                            {
                                sectorAlert |= AuxiliaryAlertFlags.SectorSlower;
                            }
                        }

                        _prevLapSectorSec[completedSector] = sectorSec;
                        if (_bestSectorSec[completedSector] <= 0.0 || sectorSec < _bestSectorSec[completedSector])
                        {
                            _bestSectorSec[completedSector] = sectorSec;
                        }

                        return sectorAlert;
                    }
                }
                else if (allowFallback)
                {
                    _pendingCompletedSector = 0;
                    _pendingSectorTicksRemaining = 0;
                }
            }

            return AuxiliaryAlertFlags.None;
        }

        private bool TryResolveCompletedSectorSeconds(
            TelemetrySnapshot s,
            int sectorIndex,
            bool allowUnchangedFallback,
            out double sectorSeconds)
        {
            sectorSeconds = 0.0;

            // Prefer explicit per-sector times when SimHub has updated them for this split
            switch (sectorIndex)
            {
                case 1:
                    if (s.Sector1TimeSec >= MinValidSectorSec && Math.Abs(s.Sector1TimeSec - _prevSector1TimeSec) > 1e-6)
                    {
                        sectorSeconds = s.Sector1TimeSec;
                        return true;
                    }
                    break;
                case 2:
                    if (s.Sector2TimeSec >= MinValidSectorSec && Math.Abs(s.Sector2TimeSec - _prevSector2TimeSec) > 1e-6)
                    {
                        sectorSeconds = s.Sector2TimeSec;
                        return true;
                    }
                    break;
                case 3:
                    if (s.Sector3TimeSec >= MinValidSectorSec && Math.Abs(s.Sector3TimeSec - _prevSector3TimeSec) > 1e-6)
                    {
                        sectorSeconds = s.Sector3TimeSec;
                        return true;
                    }
                    break;
            }

            if (s.LastCompletedSectorTimeSec >= MinValidSectorSec)
            {
                bool lastSectorUpdated = Math.Abs(s.LastCompletedSectorTimeSec - _prevLastCompletedSectorTimeSec) > 1e-6;
                bool hasPerSectorTelemetry = s.Sector1TimeSec > 0.0 || s.Sector2TimeSec > 0.0 ||
                                             _prevSector1TimeSec > 0.0 || _prevSector2TimeSec > 0.0;

                if (lastSectorUpdated || !hasPerSectorTelemetry || allowUnchangedFallback)
                {
                    sectorSeconds = s.LastCompletedSectorTimeSec;
                    return true;
                }

                // Per-sector telemetry is active, yet neither SectorNTime nor LastCompletedSectorTime
                // updated on this exact frame — wait 1-3 frames for SimHub's sector timer to commit.
                return false;
            }

            if (!allowUnchangedFallback)
            {
                return false;
            }

            switch (sectorIndex)
            {
                case 1: sectorSeconds = s.Sector1TimeSec; break;
                case 2: sectorSeconds = s.Sector2TimeSec; break;
                case 3: sectorSeconds = s.Sector3TimeSec; break;
            }

            return sectorSeconds >= MinValidSectorSec;
        }
    }
}
