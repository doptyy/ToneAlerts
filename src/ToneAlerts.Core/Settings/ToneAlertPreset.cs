using System;
using Newtonsoft.Json;

namespace ToneAlerts.Core.Settings
{
    /// <summary>
    /// Portable JSON preset capturing all Tone Alerts sound configurations, alert enable
    /// flags, trigger/repeat behavior, and suppression rules while intentionally excluding
    /// machine-specific audio output devices, cache paths, refresh rate, and per-car ratios.
    /// </summary>
    public sealed class ToneAlertPreset
    {
        public const string ExpectedFormat = "ToneAlertsPreset";
        public const int CurrentSchemaVersion = 1;

        public string Format { get; set; } = string.Empty;
        public int SchemaVersion { get; set; }
        public string Name { get; set; } = string.Empty;
        public DateTime ExportedAtUtc { get; set; }

        // Volume
        public float? MasterVolume { get; set; }

        // Shift Alerts
        public bool? EnableUpshiftAlert { get; set; }
        public bool? EnableDownshiftAlert { get; set; }
        public AudioAlertConfig UpshiftAudio { get; set; }
        public AudioAlertConfig DownshiftAudio { get; set; }

        // Additional Alerts
        public bool? EnablePitLimiterAlert { get; set; }
        public bool? EnablePitReleaseAlert { get; set; }
        public bool? EnableAbsAlert { get; set; }
        public bool? EnableSectorFasterAlert { get; set; }
        public bool? EnableSectorSlowerAlert { get; set; }
        public bool? EnableLapFasterAlert { get; set; }
        public bool? EnableLapSlowerAlert { get; set; }
        public int? AbsRepeatIntervalMs { get; set; }
        public PaceComparisonMode? PaceComparisonMode { get; set; }

        public AudioAlertConfig PitLimiterAudio { get; set; }
        public AudioAlertConfig PitReleaseAudio { get; set; }
        public AudioAlertConfig AbsAudio { get; set; }
        public AudioAlertConfig SectorFasterAudio { get; set; }
        public AudioAlertConfig SectorSlowerAudio { get; set; }
        public AudioAlertConfig LapFasterAudio { get; set; }
        public AudioAlertConfig LapSlowerAudio { get; set; }

        // Trigger & Repeat Behavior
        public int? HysteresisRpm { get; set; }
        public int? PostShiftCooldownMs { get; set; }
        public bool? EnableUpshiftRepeat { get; set; }
        public bool? UseCarBlinkIntervalForUpshiftRepeat { get; set; }
        public int? UpshiftRepeatIntervalMs { get; set; }
        public bool? EnableDownshiftRepeat { get; set; }
        public int? DownshiftRepeatIntervalMs { get; set; }
        public bool? RequireDecelerationForDownshift { get; set; }
        public double? MinBrakePercentForDownshift { get; set; }
        public double? MaxThrottlePercentForDownshift { get; set; }
        public double? MinRpmDropPerSecond { get; set; }

        // Suppression Rules
        public bool? OnlyActiveInIRacing { get; set; }
        public bool? SuppressInNeutral { get; set; }
        public bool? SuppressInReverse { get; set; }
        public bool? SuppressInPitLane { get; set; }
        public bool? SuppressUpshiftInTopGear { get; set; }
        public bool? SuppressDownshiftInFirstGear { get; set; }
        public double? MinActiveSpeedKmh { get; set; }

        public static ToneAlertPreset FromSettings(PluginSettings settings, string name = null)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            settings.EnsureAudioConfigsInitialized();

            return new ToneAlertPreset
            {
                Format = ExpectedFormat,
                SchemaVersion = CurrentSchemaVersion,
                Name = name ?? string.Empty,
                ExportedAtUtc = DateTime.UtcNow,

                MasterVolume = settings.MasterVolume,

                EnableUpshiftAlert = settings.EnableUpshiftAlert,
                EnableDownshiftAlert = settings.EnableDownshiftAlert,
                UpshiftAudio = settings.UpshiftAudio?.Clone(),
                DownshiftAudio = settings.DownshiftAudio?.Clone(),

                EnablePitLimiterAlert = settings.EnablePitLimiterAlert,
                EnablePitReleaseAlert = settings.EnablePitReleaseAlert,
                EnableAbsAlert = settings.EnableAbsAlert,
                EnableSectorFasterAlert = settings.EnableSectorFasterAlert,
                EnableSectorSlowerAlert = settings.EnableSectorSlowerAlert,
                EnableLapFasterAlert = settings.EnableLapFasterAlert,
                EnableLapSlowerAlert = settings.EnableLapSlowerAlert,
                AbsRepeatIntervalMs = settings.AbsRepeatIntervalMs,
                PaceComparisonMode = settings.PaceComparisonMode,

                PitLimiterAudio = settings.PitLimiterAudio?.Clone(),
                PitReleaseAudio = settings.PitReleaseAudio?.Clone(),
                AbsAudio = settings.AbsAudio?.Clone(),
                SectorFasterAudio = settings.SectorFasterAudio?.Clone(),
                SectorSlowerAudio = settings.SectorSlowerAudio?.Clone(),
                LapFasterAudio = settings.LapFasterAudio?.Clone(),
                LapSlowerAudio = settings.LapSlowerAudio?.Clone(),

                HysteresisRpm = settings.HysteresisRpm,
                PostShiftCooldownMs = settings.PostShiftCooldownMs,
                EnableUpshiftRepeat = settings.EnableUpshiftRepeat,
                UseCarBlinkIntervalForUpshiftRepeat = settings.UseCarBlinkIntervalForUpshiftRepeat,
                UpshiftRepeatIntervalMs = settings.UpshiftRepeatIntervalMs,
                EnableDownshiftRepeat = settings.EnableDownshiftRepeat,
                DownshiftRepeatIntervalMs = settings.DownshiftRepeatIntervalMs,
                RequireDecelerationForDownshift = settings.RequireDecelerationForDownshift,
                MinBrakePercentForDownshift = settings.MinBrakePercentForDownshift,
                MaxThrottlePercentForDownshift = settings.MaxThrottlePercentForDownshift,
                MinRpmDropPerSecond = settings.MinRpmDropPerSecond,

                OnlyActiveInIRacing = settings.OnlyActiveInIRacing,
                SuppressInNeutral = settings.SuppressInNeutral,
                SuppressInReverse = settings.SuppressInReverse,
                SuppressInPitLane = settings.SuppressInPitLane,
                SuppressUpshiftInTopGear = settings.SuppressUpshiftInTopGear,
                SuppressDownshiftInFirstGear = settings.SuppressDownshiftInFirstGear,
                MinActiveSpeedKmh = settings.MinActiveSpeedKmh
            };
        }

        public string ToJson()
            => JsonConvert.SerializeObject(this, Formatting.Indented);

        public static bool TryFromJson(string json, out ToneAlertPreset preset, out string error)
        {
            preset = null;
            error = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Preset file is empty.";
                return false;
            }

            try
            {
                ToneAlertPreset parsed = JsonConvert.DeserializeObject<ToneAlertPreset>(json);
                if (parsed == null)
                {
                    error = "Preset file did not contain a valid JSON object.";
                    return false;
                }

                bool formatMatches = string.Equals(parsed.Format, ExpectedFormat, StringComparison.OrdinalIgnoreCase);
                bool hasAnySoundPayload =
                    parsed.UpshiftAudio != null ||
                    parsed.DownshiftAudio != null ||
                    parsed.PitLimiterAudio != null ||
                    parsed.PitReleaseAudio != null ||
                    parsed.AbsAudio != null ||
                    parsed.SectorFasterAudio != null ||
                    parsed.SectorSlowerAudio != null ||
                    parsed.LapFasterAudio != null ||
                    parsed.LapSlowerAudio != null;

                if (!formatMatches && !hasAnySoundPayload)
                {
                    error = "Selected file is not a valid Tone Alerts preset.";
                    return false;
                }

                preset = parsed;
                return true;
            }
            catch (JsonException ex)
            {
                error = $"Invalid preset JSON: {ex.Message}";
                return false;
            }
            catch (Exception ex)
            {
                error = $"Could not read preset: {ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Applies all present preset fields in-place onto <paramref name="settings"/>
        /// without touching machine-specific output device, cache paths, or per-car configs.
        /// </summary>
        public void ApplyTo(PluginSettings settings)
        {
            if (settings == null)
            {
                throw new ArgumentNullException(nameof(settings));
            }

            settings.EnsureAudioConfigsInitialized();

            if (MasterVolume.HasValue && !float.IsNaN(MasterVolume.Value) && !float.IsInfinity(MasterVolume.Value))
            {
                settings.MasterVolume = Math.Max(0f, Math.Min(1f, MasterVolume.Value));
            }

            if (EnableUpshiftAlert.HasValue) settings.EnableUpshiftAlert = EnableUpshiftAlert.Value;
            if (EnableDownshiftAlert.HasValue) settings.EnableDownshiftAlert = EnableDownshiftAlert.Value;
            if (UpshiftAudio != null) settings.UpshiftAudio.CopyFrom(UpshiftAudio);
            if (DownshiftAudio != null) settings.DownshiftAudio.CopyFrom(DownshiftAudio);

            if (EnablePitLimiterAlert.HasValue) settings.EnablePitLimiterAlert = EnablePitLimiterAlert.Value;
            if (EnablePitReleaseAlert.HasValue) settings.EnablePitReleaseAlert = EnablePitReleaseAlert.Value;
            if (EnableAbsAlert.HasValue) settings.EnableAbsAlert = EnableAbsAlert.Value;
            if (EnableSectorFasterAlert.HasValue) settings.EnableSectorFasterAlert = EnableSectorFasterAlert.Value;
            if (EnableSectorSlowerAlert.HasValue) settings.EnableSectorSlowerAlert = EnableSectorSlowerAlert.Value;
            if (EnableLapFasterAlert.HasValue) settings.EnableLapFasterAlert = EnableLapFasterAlert.Value;
            if (EnableLapSlowerAlert.HasValue) settings.EnableLapSlowerAlert = EnableLapSlowerAlert.Value;
            if (AbsRepeatIntervalMs.HasValue) settings.AbsRepeatIntervalMs = AbsRepeatIntervalMs.Value;
            if (PaceComparisonMode.HasValue && Enum.IsDefined(typeof(PaceComparisonMode), PaceComparisonMode.Value))
            {
                settings.PaceComparisonMode = PaceComparisonMode.Value;
            }

            if (PitLimiterAudio != null) settings.PitLimiterAudio.CopyFrom(PitLimiterAudio);
            if (PitReleaseAudio != null) settings.PitReleaseAudio.CopyFrom(PitReleaseAudio);
            if (AbsAudio != null) settings.AbsAudio.CopyFrom(AbsAudio);
            if (SectorFasterAudio != null) settings.SectorFasterAudio.CopyFrom(SectorFasterAudio);
            if (SectorSlowerAudio != null) settings.SectorSlowerAudio.CopyFrom(SectorSlowerAudio);
            if (LapFasterAudio != null) settings.LapFasterAudio.CopyFrom(LapFasterAudio);
            if (LapSlowerAudio != null) settings.LapSlowerAudio.CopyFrom(LapSlowerAudio);

            if (HysteresisRpm.HasValue) settings.HysteresisRpm = Math.Max(0, Math.Min(5000, HysteresisRpm.Value));
            if (PostShiftCooldownMs.HasValue) settings.PostShiftCooldownMs = Math.Max(0, Math.Min(5000, PostShiftCooldownMs.Value));
            if (EnableUpshiftRepeat.HasValue) settings.EnableUpshiftRepeat = EnableUpshiftRepeat.Value;
            if (UseCarBlinkIntervalForUpshiftRepeat.HasValue) settings.UseCarBlinkIntervalForUpshiftRepeat = UseCarBlinkIntervalForUpshiftRepeat.Value;
            if (UpshiftRepeatIntervalMs.HasValue) settings.UpshiftRepeatIntervalMs = Math.Max(50, Math.Min(5000, UpshiftRepeatIntervalMs.Value));
            if (EnableDownshiftRepeat.HasValue) settings.EnableDownshiftRepeat = EnableDownshiftRepeat.Value;
            if (DownshiftRepeatIntervalMs.HasValue) settings.DownshiftRepeatIntervalMs = Math.Max(50, Math.Min(5000, DownshiftRepeatIntervalMs.Value));
            if (RequireDecelerationForDownshift.HasValue) settings.RequireDecelerationForDownshift = RequireDecelerationForDownshift.Value;
            if (MinBrakePercentForDownshift.HasValue && IsFinite(MinBrakePercentForDownshift.Value))
                settings.MinBrakePercentForDownshift = Math.Max(0.0, Math.Min(100.0, MinBrakePercentForDownshift.Value));
            if (MaxThrottlePercentForDownshift.HasValue && IsFinite(MaxThrottlePercentForDownshift.Value))
                settings.MaxThrottlePercentForDownshift = Math.Max(0.0, Math.Min(100.0, MaxThrottlePercentForDownshift.Value));
            if (MinRpmDropPerSecond.HasValue && IsFinite(MinRpmDropPerSecond.Value))
                settings.MinRpmDropPerSecond = Math.Max(0.0, Math.Min(20000.0, MinRpmDropPerSecond.Value));

            if (OnlyActiveInIRacing.HasValue) settings.OnlyActiveInIRacing = OnlyActiveInIRacing.Value;
            if (SuppressInNeutral.HasValue) settings.SuppressInNeutral = SuppressInNeutral.Value;
            if (SuppressInReverse.HasValue) settings.SuppressInReverse = SuppressInReverse.Value;
            if (SuppressInPitLane.HasValue) settings.SuppressInPitLane = SuppressInPitLane.Value;
            if (SuppressUpshiftInTopGear.HasValue) settings.SuppressUpshiftInTopGear = SuppressUpshiftInTopGear.Value;
            if (SuppressDownshiftInFirstGear.HasValue) settings.SuppressDownshiftInFirstGear = SuppressDownshiftInFirstGear.Value;
            if (MinActiveSpeedKmh.HasValue && IsFinite(MinActiveSpeedKmh.Value))
                settings.MinActiveSpeedKmh = Math.Max(0.0, Math.Min(400.0, MinActiveSpeedKmh.Value));

            settings.NotifyAllPropertiesChanged();
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
    }
}
