using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using ToneAlerts.Core.Data;
using Newtonsoft.Json;

namespace ToneAlerts.Core.Settings
{
    public enum PaceComparisonMode
    {
        SessionBest = 0,
        PreviousLap = 1
    }

    public enum AuxiliaryAlertKind
    {
        PitLimiterActivated = 0,
        PitStopRelease = 1,
        AbsActive = 2,
        SectorFaster = 3,
        SectorSlower = 4,
        LapFaster = 5,
        LapSlower = 6
    }

    public sealed class PluginSettings : INotifyPropertyChanged
    {
        private string _gitHubRepoOwner = "Lovely-Sim-Racing";
        private string _gitHubRepoName = "lovely-car-data";
        private string _gitHubBranch = "main";
        private string _localDataFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "SimHub",
            "PluginsData",
            "ToneAlerts",
            "lovely-car-data");
        private bool _autoFetchMissingCarFromGitHub = true;

        private string _audioOutputDeviceId = string.Empty;
        private float _masterVolume = 0.85f;

        /// <summary>
        /// Lock synchronizing access to CarConfigs and per-car dictionaries
        /// between SimHub's telemetry thread and the WPF settings UI thread.
        /// </summary>
        [JsonIgnore]
        public object SyncRoot { get; } = new object();

        // GitHub & Local Cache Settings
        public string GitHubRepoOwner
        {
            get => _gitHubRepoOwner;
            set { if (_gitHubRepoOwner != value) { _gitHubRepoOwner = value; OnPropertyChanged(); } }
        }

        public string GitHubRepoName
        {
            get => _gitHubRepoName;
            set { if (_gitHubRepoName != value) { _gitHubRepoName = value; OnPropertyChanged(); } }
        }

        public string GitHubBranch
        {
            get => _gitHubBranch;
            set { if (_gitHubBranch != value) { _gitHubBranch = value; OnPropertyChanged(); } }
        }

        public string LocalDataFolder
        {
            get => _localDataFolder;
            set { if (_localDataFolder != value) { _localDataFolder = value; OnPropertyChanged(); } }
        }

        public bool AutoFetchMissingCarFromGitHub
        {
            get => _autoFetchMissingCarFromGitHub;
            set { if (_autoFetchMissingCarFromGitHub != value) { _autoFetchMissingCarFromGitHub = value; OnPropertyChanged(); } }
        }

        // Global Shift Defaults
        public int DefaultUpshiftRpmOffset { get; set; } = -150;
        public int DefaultDownshiftRpmMargin { get; set; } = -600;
        public double DefaultFallbackDownshiftPercent { get; set; } = 0.68;
        public bool AutoLearnGearRatios { get; set; } = true;

        // Trigger, Hysteresis & Repeat Behavior
        private int _telemetryRefreshRateHz = 60;

        public int TelemetryRefreshRateHz
        {
            get => _telemetryRefreshRateHz;
            set
            {
                int normalized = (value > 0 && value <= 45) ? 30 : 60;
                if (_telemetryRefreshRateHz != normalized)
                {
                    _telemetryRefreshRateHz = normalized;
                    OnPropertyChanged();
                }
            }
        }

        public int HysteresisRpm { get; set; } = 250;
        public int PostShiftCooldownMs { get; set; } = 150;

        private bool _enableUpshiftAlert = true;
        private bool _enableUpshiftRepeat = false;
        private bool _useCarBlinkIntervalForUpshiftRepeat = true;
        private bool _enableDownshiftAlert = true;
        private bool _enableDownshiftRepeat = false;
        private bool _requireDecelerationForDownshift = true;

        private bool _enablePitLimiterAlert = true;
        private bool _enablePitReleaseAlert = true;
        private bool _enableAbsAlert = true;
        private bool _enableSectorFasterAlert = true;
        private bool _enableSectorSlowerAlert = true;
        private bool _enableLapFasterAlert = true;
        private bool _enableLapSlowerAlert = true;
        private int _absRepeatIntervalMs = 150;
        private PaceComparisonMode _paceComparisonMode = PaceComparisonMode.SessionBest;

        public bool EnableUpshiftAlert
        {
            get => _enableUpshiftAlert;
            set { if (_enableUpshiftAlert != value) { _enableUpshiftAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableUpshiftRepeat
        {
            get => _enableUpshiftRepeat;
            set { if (_enableUpshiftRepeat != value) { _enableUpshiftRepeat = value; OnPropertyChanged(); } }
        }

        public bool UseCarBlinkIntervalForUpshiftRepeat
        {
            get => _useCarBlinkIntervalForUpshiftRepeat;
            set { if (_useCarBlinkIntervalForUpshiftRepeat != value) { _useCarBlinkIntervalForUpshiftRepeat = value; OnPropertyChanged(); } }
        }

        public int UpshiftRepeatIntervalMs { get; set; } = 250;

        public bool EnableDownshiftAlert
        {
            get => _enableDownshiftAlert;
            set { if (_enableDownshiftAlert != value) { _enableDownshiftAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableDownshiftRepeat
        {
            get => _enableDownshiftRepeat;
            set { if (_enableDownshiftRepeat != value) { _enableDownshiftRepeat = value; OnPropertyChanged(); } }
        }

        public int DownshiftRepeatIntervalMs { get; set; } = 500;

        public bool RequireDecelerationForDownshift
        {
            get => _requireDecelerationForDownshift;
            set { if (_requireDecelerationForDownshift != value) { _requireDecelerationForDownshift = value; OnPropertyChanged(); } }
        }
        public double MinBrakePercentForDownshift { get; set; } = 5.0;
        public double MaxThrottlePercentForDownshift { get; set; } = 15.0;
        public double MinRpmDropPerSecond { get; set; } = 150.0;

        // Configurable Suppression Rules
        public bool OnlyActiveInIRacing { get; set; } = true;
        public bool SuppressInNeutral { get; set; } = true;
        public bool SuppressInReverse { get; set; } = true;
        public bool SuppressInPitLane { get; set; } = true;
        public bool SuppressUpshiftInTopGear { get; set; } = true;
        public bool SuppressDownshiftInFirstGear { get; set; } = true;
        public double MinActiveSpeedKmh { get; set; } = 10.0;

        // Audio Settings
        public string AudioOutputDeviceId
        {
            get => _audioOutputDeviceId;
            set { if (_audioOutputDeviceId != value) { _audioOutputDeviceId = value; OnPropertyChanged(); } }
        }

        public float MasterVolume
        {
            get => _masterVolume;
            set { if (_masterVolume != value) { _masterVolume = value; OnPropertyChanged(); } }
        }

        public AudioAlertConfig UpshiftAudio { get; set; } = new AudioAlertConfig
        {
            FrequencyHz = 1480.0,
            DurationMs = 85,
            DefaultDurationMs = 85,
            Waveform = ToneWaveform.Sine,
            Volume = 1.0f
        };

        public AudioAlertConfig DownshiftAudio { get; set; } = new AudioAlertConfig
        {
            FrequencyHz = 660.0,
            DurationMs = 110,
            DefaultDurationMs = 110,
            Waveform = ToneWaveform.Triangle,
            Volume = 1.0f
        };

        // Additional Alert Settings
        public bool EnablePitLimiterAlert
        {
            get => _enablePitLimiterAlert;
            set { if (_enablePitLimiterAlert != value) { _enablePitLimiterAlert = value; OnPropertyChanged(); } }
        }

        public bool EnablePitReleaseAlert
        {
            get => _enablePitReleaseAlert;
            set { if (_enablePitReleaseAlert != value) { _enablePitReleaseAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableAbsAlert
        {
            get => _enableAbsAlert;
            set { if (_enableAbsAlert != value) { _enableAbsAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableSectorFasterAlert
        {
            get => _enableSectorFasterAlert;
            set { if (_enableSectorFasterAlert != value) { _enableSectorFasterAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableSectorSlowerAlert
        {
            get => _enableSectorSlowerAlert;
            set { if (_enableSectorSlowerAlert != value) { _enableSectorSlowerAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableLapFasterAlert
        {
            get => _enableLapFasterAlert;
            set { if (_enableLapFasterAlert != value) { _enableLapFasterAlert = value; OnPropertyChanged(); } }
        }

        public bool EnableLapSlowerAlert
        {
            get => _enableLapSlowerAlert;
            set { if (_enableLapSlowerAlert != value) { _enableLapSlowerAlert = value; OnPropertyChanged(); } }
        }

        public int AbsRepeatIntervalMs
        {
            get => _absRepeatIntervalMs;
            set
            {
                int normalized = value <= 0 ? 0 : Math.Max(60, Math.Min(1000, value));
                if (_absRepeatIntervalMs != normalized)
                {
                    _absRepeatIntervalMs = normalized;
                    OnPropertyChanged();
                }
            }
        }

        public PaceComparisonMode PaceComparisonMode
        {
            get => _paceComparisonMode;
            set { if (_paceComparisonMode != value) { _paceComparisonMode = value; OnPropertyChanged(); } }
        }

        public AudioAlertConfig PitLimiterAudio { get; set; } = CreateDefaultPitLimiterAudio();
        public AudioAlertConfig PitReleaseAudio { get; set; } = CreateDefaultPitReleaseAudio();
        public AudioAlertConfig AbsAudio { get; set; } = CreateDefaultAbsAudio();
        public AudioAlertConfig SectorFasterAudio { get; set; } = CreateDefaultSectorFasterAudio();
        public AudioAlertConfig SectorSlowerAudio { get; set; } = CreateDefaultSectorSlowerAudio();
        public AudioAlertConfig LapFasterAudio { get; set; } = CreateDefaultLapFasterAudio();
        public AudioAlertConfig LapSlowerAudio { get; set; } = CreateDefaultLapSlowerAudio();

        public static AudioAlertConfig CreateDefaultPitLimiterAudio() => new AudioAlertConfig
        {
            BeepCount = 2,
            BeepGapMs = 25,
            FrequencyHz = 880.0,              // A5
            Beep2FrequencyHz = 1174.6590716696303, // D6
            DurationMs = 55,
            DefaultDurationMs = 55,
            Waveform = ToneWaveform.Triangle,
            Volume = 0.85f
        };

        public static AudioAlertConfig CreateDefaultPitReleaseAudio() => new AudioAlertConfig
        {
            BeepCount = 3,
            BeepGapMs = 30,
            FrequencyHz = 587.3295358348151,  // D5
            Beep2FrequencyHz = 880.0,         // A5
            Beep3FrequencyHz = 1174.6590716696303, // D6
            DurationMs = 70,
            DefaultDurationMs = 70,
            Waveform = ToneWaveform.Sine,
            Volume = 1.0f
        };

        public static AudioAlertConfig CreateDefaultAbsAudio() => new AudioAlertConfig
        {
            BeepCount = 1,
            FrequencyHz = 329.62755691286992, // E4
            DurationMs = 45,
            DefaultDurationMs = 45,
            Waveform = ToneWaveform.Square,
            AttackMs = 2,
            DecayMs = 15,
            SustainLevel = 0.55f,
            ReleaseMs = 15,
            LowPassEnabled = true,
            LowPassHz = 1400.0,
            Volume = 0.75f
        };

        public static AudioAlertConfig CreateDefaultSectorFasterAudio() => new AudioAlertConfig
        {
            BeepCount = 2,
            BeepGapMs = 25,
            FrequencyHz = 659.25511382573985, // E5
            Beep2FrequencyHz = 987.7666025122483, // B5
            DurationMs = 65,
            DefaultDurationMs = 65,
            Waveform = ToneWaveform.Sine,
            Volume = 0.85f
        };

        public static AudioAlertConfig CreateDefaultSectorSlowerAudio() => new AudioAlertConfig
        {
            BeepCount = 2,
            BeepGapMs = 25,
            FrequencyHz = 523.2511306011972,  // C5
            Beep2FrequencyHz = 391.99543598174927, // G4
            DurationMs = 65,
            DefaultDurationMs = 65,
            Waveform = ToneWaveform.Triangle,
            Volume = 0.75f
        };

        public static AudioAlertConfig CreateDefaultLapFasterAudio() => new AudioAlertConfig
        {
            BeepCount = 3,
            BeepGapMs = 30,
            FrequencyHz = 523.2511306011972,  // C5
            Beep2FrequencyHz = 659.25511382573985, // E5
            Beep3FrequencyHz = 1046.5022612023945, // C6
            DurationMs = 75,
            DefaultDurationMs = 75,
            Waveform = ToneWaveform.Sine,
            Volume = 0.90f
        };

        public static AudioAlertConfig CreateDefaultLapSlowerAudio() => new AudioAlertConfig
        {
            BeepCount = 2,
            BeepGapMs = 30,
            FrequencyHz = 440.0,              // A4
            Beep2FrequencyHz = 329.62755691286992, // E4
            DurationMs = 80,
            DefaultDurationMs = 80,
            Waveform = ToneWaveform.Triangle,
            Volume = 0.75f
        };

        public void EnsureAudioConfigsInitialized()
        {
            if (UpshiftAudio == null) UpshiftAudio = new AudioAlertConfig { FrequencyHz = 1480.0, DurationMs = 85, Waveform = ToneWaveform.Sine, Volume = 1.0f };
            if (DownshiftAudio == null) DownshiftAudio = new AudioAlertConfig { FrequencyHz = 660.0, DurationMs = 110, Waveform = ToneWaveform.Triangle, Volume = 1.0f };
            UpshiftAudio.DefaultDurationMs = 85;
            DownshiftAudio.DefaultDurationMs = 110;

            if (PitLimiterAudio == null) PitLimiterAudio = CreateDefaultPitLimiterAudio();
            if (PitReleaseAudio == null) PitReleaseAudio = CreateDefaultPitReleaseAudio();
            if (AbsAudio == null) AbsAudio = CreateDefaultAbsAudio();
            if (SectorFasterAudio == null) SectorFasterAudio = CreateDefaultSectorFasterAudio();
            if (SectorSlowerAudio == null) SectorSlowerAudio = CreateDefaultSectorSlowerAudio();
            if (LapFasterAudio == null) LapFasterAudio = CreateDefaultLapFasterAudio();
            if (LapSlowerAudio == null) LapSlowerAudio = CreateDefaultLapSlowerAudio();

            PitLimiterAudio.DefaultDurationMs = 55;
            PitReleaseAudio.DefaultDurationMs = 70;
            AbsAudio.DefaultDurationMs = 45;
            SectorFasterAudio.DefaultDurationMs = 65;
            SectorSlowerAudio.DefaultDurationMs = 65;
            LapFasterAudio.DefaultDurationMs = 75;
            LapSlowerAudio.DefaultDurationMs = 80;
        }

        public AudioAlertConfig GetAuxiliaryAudio(AuxiliaryAlertKind kind)
        {
            switch (kind)
            {
                case AuxiliaryAlertKind.PitLimiterActivated: return PitLimiterAudio;
                case AuxiliaryAlertKind.PitStopRelease: return PitReleaseAudio;
                case AuxiliaryAlertKind.AbsActive: return AbsAudio;
                case AuxiliaryAlertKind.SectorFaster: return SectorFasterAudio;
                case AuxiliaryAlertKind.SectorSlower: return SectorSlowerAudio;
                case AuxiliaryAlertKind.LapFaster: return LapFasterAudio;
                case AuxiliaryAlertKind.LapSlower: return LapSlowerAudio;
                default: return null;
            }
        }

        public bool IsAuxiliaryAlertEnabled(AuxiliaryAlertKind kind)
        {
            switch (kind)
            {
                case AuxiliaryAlertKind.PitLimiterActivated: return EnablePitLimiterAlert;
                case AuxiliaryAlertKind.PitStopRelease: return EnablePitReleaseAlert;
                case AuxiliaryAlertKind.AbsActive: return EnableAbsAlert;
                case AuxiliaryAlertKind.SectorFaster: return EnableSectorFasterAlert;
                case AuxiliaryAlertKind.SectorSlower: return EnableSectorSlowerAlert;
                case AuxiliaryAlertKind.LapFaster: return EnableLapFasterAlert;
                case AuxiliaryAlertKind.LapSlower: return EnableLapSlowerAlert;
                default: return false;
            }
        }

        // Per-Car Configurations keyed by cleaned CarId
        public Dictionary<string, CarShiftConfig> CarConfigs { get; set; }
            = new Dictionary<string, CarShiftConfig>(StringComparer.OrdinalIgnoreCase);

        public CarShiftConfig GetOrCreateCarConfig(string carId, string carName = null)
        {
            string key = NameCleaner.Clean(carId);
            if (string.IsNullOrEmpty(key))
            {
                key = carId ?? "default";
            }

            lock (SyncRoot)
            {
                if (CarConfigs == null)
                {
                    CarConfigs = new Dictionary<string, CarShiftConfig>(StringComparer.OrdinalIgnoreCase);
                }

                if (!CarConfigs.TryGetValue(key, out CarShiftConfig cfg) || cfg == null)
                {
                    cfg = new CarShiftConfig
                    {
                        CarId = carId ?? key,
                        CarName = string.IsNullOrWhiteSpace(carName) ? (carId ?? key) : carName,
                        UpshiftRpmOffset = DefaultUpshiftRpmOffset,
                        DownshiftRpmMargin = DefaultDownshiftRpmMargin,
                        FallbackDownshiftRedlinePercent = DefaultFallbackDownshiftPercent
                    };
                    CarConfigs[key] = cfg;
                }
                else if (!string.IsNullOrWhiteSpace(carName) && string.IsNullOrWhiteSpace(cfg.CarName))
                {
                    cfg.CarName = carName;
                }

                if (cfg.GearRatios == null)
                {
                    cfg.GearRatios = new Dictionary<int, double>();
                }

                if (cfg.CustomUpshiftRpmByGear == null)
                {
                    cfg.CustomUpshiftRpmByGear = new Dictionary<int, int>();
                }

                if (cfg.CustomDownshiftRpmByGear == null)
                {
                    cfg.CustomDownshiftRpmByGear = new Dictionary<int, int>();
                }

                if (cfg.UpshiftStatsByGear == null)
                {
                    cfg.UpshiftStatsByGear = new Dictionary<int, GearUpshiftStats>();
                }

                return cfg;
            }
        }

        public List<CarShiftConfig> SnapshotCarConfigs()
        {
            lock (SyncRoot)
            {
                if (CarConfigs == null)
                {
                    return new List<CarShiftConfig>();
                }

                return new List<CarShiftConfig>(CarConfigs.Values);
            }
        }

        /// <summary>
        /// Creates a deep, detached copy of all persisted settings so JSON serialization and
        /// disk writes can execute completely outside <see cref="SyncRoot"/> without stalling
        /// SimHub's 60Hz telemetry thread.
        /// </summary>
        public PluginSettings CloneForPersistence()
        {
            lock (SyncRoot)
            {
                EnsureAudioConfigsInitialized();

                var clonedCars = new Dictionary<string, CarShiftConfig>(
                    CarConfigs != null ? CarConfigs.Count : 0,
                    StringComparer.OrdinalIgnoreCase);

                if (CarConfigs != null)
                {
                    foreach (var kv in CarConfigs)
                    {
                        if (kv.Value != null)
                        {
                            clonedCars[kv.Key] = kv.Value.Clone();
                        }
                    }
                }

                return new PluginSettings
                {
                    _gitHubRepoOwner = _gitHubRepoOwner,
                    _gitHubRepoName = _gitHubRepoName,
                    _gitHubBranch = _gitHubBranch,
                    _localDataFolder = _localDataFolder,
                    _autoFetchMissingCarFromGitHub = _autoFetchMissingCarFromGitHub,

                    DefaultUpshiftRpmOffset = DefaultUpshiftRpmOffset,
                    DefaultDownshiftRpmMargin = DefaultDownshiftRpmMargin,
                    DefaultFallbackDownshiftPercent = DefaultFallbackDownshiftPercent,
                    AutoLearnGearRatios = AutoLearnGearRatios,

                    _telemetryRefreshRateHz = _telemetryRefreshRateHz,
                    HysteresisRpm = HysteresisRpm,
                    PostShiftCooldownMs = PostShiftCooldownMs,

                    _enableUpshiftAlert = _enableUpshiftAlert,
                    _enableUpshiftRepeat = _enableUpshiftRepeat,
                    _useCarBlinkIntervalForUpshiftRepeat = _useCarBlinkIntervalForUpshiftRepeat,
                    UpshiftRepeatIntervalMs = UpshiftRepeatIntervalMs,

                    _enableDownshiftAlert = _enableDownshiftAlert,
                    _enableDownshiftRepeat = _enableDownshiftRepeat,
                    DownshiftRepeatIntervalMs = DownshiftRepeatIntervalMs,

                    _requireDecelerationForDownshift = _requireDecelerationForDownshift,
                    MinBrakePercentForDownshift = MinBrakePercentForDownshift,
                    MaxThrottlePercentForDownshift = MaxThrottlePercentForDownshift,
                    MinRpmDropPerSecond = MinRpmDropPerSecond,

                    OnlyActiveInIRacing = OnlyActiveInIRacing,
                    SuppressInNeutral = SuppressInNeutral,
                    SuppressInReverse = SuppressInReverse,
                    SuppressInPitLane = SuppressInPitLane,
                    SuppressUpshiftInTopGear = SuppressUpshiftInTopGear,
                    SuppressDownshiftInFirstGear = SuppressDownshiftInFirstGear,
                    MinActiveSpeedKmh = MinActiveSpeedKmh,

                    _audioOutputDeviceId = _audioOutputDeviceId,
                    _masterVolume = _masterVolume,
                    UpshiftAudio = UpshiftAudio?.Clone(),
                    DownshiftAudio = DownshiftAudio?.Clone(),

                    _enablePitLimiterAlert = _enablePitLimiterAlert,
                    _enablePitReleaseAlert = _enablePitReleaseAlert,
                    _enableAbsAlert = _enableAbsAlert,
                    _enableSectorFasterAlert = _enableSectorFasterAlert,
                    _enableSectorSlowerAlert = _enableSectorSlowerAlert,
                    _enableLapFasterAlert = _enableLapFasterAlert,
                    _enableLapSlowerAlert = _enableLapSlowerAlert,
                    _absRepeatIntervalMs = _absRepeatIntervalMs,
                    _paceComparisonMode = _paceComparisonMode,

                    PitLimiterAudio = PitLimiterAudio?.Clone(),
                    PitReleaseAudio = PitReleaseAudio?.Clone(),
                    AbsAudio = AbsAudio?.Clone(),
                    SectorFasterAudio = SectorFasterAudio?.Clone(),
                    SectorSlowerAudio = SectorSlowerAudio?.Clone(),
                    LapFasterAudio = LapFasterAudio?.Clone(),
                    LapSlowerAudio = LapSlowerAudio?.Clone(),

                    CarConfigs = clonedCars
                };
            }
        }

        public void NotifyAllPropertiesChanged()
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
