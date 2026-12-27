using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media;
using ToneAlerts.Core.Data;
using ToneAlerts.Core.Evaluation;
using ToneAlerts.Core.Settings;
using ToneAlerts.Plugin.Audio;

namespace ToneAlerts.Plugin.UI
{
    public sealed class GearRowViewModel : INotifyPropertyChanged
    {
        private double _gearRatio;
        private int _customUpshiftRpm;
        private int _customDownshiftRpm;
        private double _computedUpshiftRpm;
        private double _computedDownshiftRpm;

        public int Gear { get; set; }
        public int JsonRedlineRpm { get; set; }

        public double GearRatio
        {
            get => _gearRatio;
            set { _gearRatio = value; OnPropertyChanged(); }
        }

        public int CustomUpshiftRpm
        {
            get => _customUpshiftRpm;
            set { _customUpshiftRpm = value; OnPropertyChanged(); }
        }

        public int CustomDownshiftRpm
        {
            get => _customDownshiftRpm;
            set { _customDownshiftRpm = value; OnPropertyChanged(); }
        }

        public double ComputedUpshiftRpm
        {
            get => _computedUpshiftRpm;
            set { _computedUpshiftRpm = value; OnPropertyChanged(); }
        }

        public double ComputedDownshiftRpm
        {
            get => _computedDownshiftRpm;
            set { _computedDownshiftRpm = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class ShiftAnalysisRowViewModel : INotifyPropertyChanged
    {
        private string _upRxDisplay = "—";
        private string _avgUpDisplay = "—";
        private string _optimalUpOffsetDisplay = "—";
        private string _downRxDisplay = "—";
        private string _optimalDownOffsetDisplay = "—";

        public int Gear { get; set; }
        public int SuggestedUpshiftRpm { get; set; }
        public int SuggestedUpshiftOffsetRpm { get; set; }
        public int SuggestedDownshiftRpm { get; set; }
        public int SuggestedDownshiftOffsetRpm { get; set; }

        public string UpRxDisplay
        {
            get => _upRxDisplay;
            set { if (_upRxDisplay != value) { _upRxDisplay = value; OnPropertyChanged(); } }
        }

        public string AvgUpDisplay
        {
            get => _avgUpDisplay;
            set { if (_avgUpDisplay != value) { _avgUpDisplay = value; OnPropertyChanged(); } }
        }

        public string OptimalUpOffsetDisplay
        {
            get => _optimalUpOffsetDisplay;
            set { if (_optimalUpOffsetDisplay != value) { _optimalUpOffsetDisplay = value; OnPropertyChanged(); } }
        }

        public string DownRxDisplay
        {
            get => _downRxDisplay;
            set { if (_downRxDisplay != value) { _downRxDisplay = value; OnPropertyChanged(); } }
        }

        public string OptimalDownOffsetDisplay
        {
            get => _optimalDownOffsetDisplay;
            set { if (_optimalDownOffsetDisplay != value) { _optimalDownOffsetDisplay = value; OnPropertyChanged(); } }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class CarOptionItem
    {
        public string CarId { get; set; }
        public string CleanKey { get; set; }
        public string DisplayName { get; set; }
        public CarDataProfile Profile { get; set; }

        public override string ToString() => DisplayName;
    }

    public sealed class DownshiftModeOption
    {
        public DownshiftCalculationMode Value { get; set; }
        public string DisplayName { get; set; }

        public override string ToString() => DisplayName;
    }

    public sealed class RefreshRateOption
    {
        public int Value { get; set; }
        public string DisplayName { get; set; }

        public override string ToString() => DisplayName;
    }

    public sealed class PaceComparisonOption
    {
        public PaceComparisonMode Value { get; set; }
        public string DisplayName { get; set; }

        public override string ToString() => DisplayName;
    }

    public sealed class AdditionalAlertItemViewModel : INotifyPropertyChanged
    {
        private readonly Func<bool> _getEnabled;
        private readonly Action<bool> _setEnabled;

        public AuxiliaryAlertKind Kind { get; }
        public string Title { get; }
        public string Description { get; }
        public Color AccentColor { get; }
        public AudioAlertConfig Config { get; }

        public bool IsEnabled
        {
            get => _getEnabled();
            set
            {
                if (_getEnabled() != value)
                {
                    _setEnabled(value);
                    OnPropertyChanged();
                }
            }
        }

        public string SummaryBadge => Config.HasCustomWav ? "WAV" : $"{Config.BeepCount}×";

        public AdditionalAlertItemViewModel(
            AuxiliaryAlertKind kind,
            string title,
            string description,
            Color accentColor,
            AudioAlertConfig config,
            Func<bool> getEnabled,
            Action<bool> setEnabled)
        {
            Kind = kind;
            Title = title;
            Description = description;
            AccentColor = accentColor;
            Config = config;
            _getEnabled = getEnabled;
            _setEnabled = setEnabled;
        }

        public void Attach()
        {
            if (Config != null)
            {
                Config.PropertyChanged -= OnConfigPropertyChanged;
                Config.PropertyChanged += OnConfigPropertyChanged;
            }
        }

        public void Detach()
        {
            if (Config != null)
            {
                Config.PropertyChanged -= OnConfigPropertyChanged;
            }
        }

        public void RefreshFromSettings()
        {
            OnPropertyChanged(nameof(IsEnabled));
            OnPropertyChanged(nameof(SummaryBadge));
        }

        private void OnConfigPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(AudioAlertConfig.BeepCount) ||
                e.PropertyName == nameof(AudioAlertConfig.WavFilePath) ||
                e.PropertyName == nameof(AudioAlertConfig.HasCustomWav))
            {
                OnPropertyChanged(nameof(SummaryBadge));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class SettingsViewModel : INotifyPropertyChanged
    {
        private readonly ToneAlertsPlugin _plugin;
        private readonly List<CarOptionItem> _allCars = new List<CarOptionItem>();

        private CarOptionItem _selectedCar;
        private CarShiftConfig _selectedCarConfig;
        private string _carSearchText = string.Empty;
        private string _carSelectionStatus = string.Empty;
        private string _syncStatus = "Idle";
        private bool _isSyncing;
        private bool _isLoadingCarConfig;
        private bool _hasManualCarSelection;
        private LiveStatusSnapshot _lastRenderedLiveStatus;
        private int _lastRenderedRpm = -1;
        private bool _isLiveTelemetryActive;
        private string _liveCarDisplay = "Waiting for iRacing...";
        private string _liveGearDisplay = "-";
        private string _liveRpmDisplay = "-";
        private string _liveUpshiftDisplay = "-";
        private string _liveDownshiftDisplay = "-";

        private string _analysisShiftsDisplay = "0 up / 0 down";
        private string _analysisReactionDisplay = "—";
        private string _analysisDownReactionDisplay = "—";
        private string _analysisLimiterDisplay = "0 (0%)";
        private string _analysisOverallOffsetDisplay = "—";
        private int? _suggestedOverallUpshiftOffsetRpm;
        private string _optimizerFeedback = string.Empty;
        private bool _hasUpshiftStats;
        private bool _hasOptimalSuggestions;
        private bool _hasOverallUpshiftOffsetSuggestion;
        private AdditionalAlertItemViewModel _selectedAdditionalAlert;
        private string _presetStatusMessage = string.Empty;

        public PluginSettings Settings => _plugin.Settings;

        public ObservableCollection<AudioDeviceInfo> AudioDevices { get; } = new ObservableCollection<AudioDeviceInfo>();
        public ObservableCollection<CarOptionItem> AvailableCars { get; } = new ObservableCollection<CarOptionItem>();
        public ObservableCollection<GearRowViewModel> GearRows { get; } = new ObservableCollection<GearRowViewModel>();
        public ObservableCollection<ShiftAnalysisRowViewModel> ShiftAnalysisRows { get; } = new ObservableCollection<ShiftAnalysisRowViewModel>();
        public IReadOnlyList<AdditionalAlertItemViewModel> AdditionalAlerts { get; }

        public Array ToneWaveforms => Enum.GetValues(typeof(ToneWaveform));
        public IReadOnlyList<DownshiftModeOption> DownshiftModes { get; } = new[]
        {
            new DownshiftModeOption { Value = DownshiftCalculationMode.GearRatioBased, DisplayName = "Gear Ratio" },
            new DownshiftModeOption { Value = DownshiftCalculationMode.RedlinePercentage, DisplayName = "Redline Percentage" }
        };

        public IReadOnlyList<RefreshRateOption> RefreshRates { get; } = new[]
        {
            new RefreshRateOption { Value = 60, DisplayName = "60 Hz (Lowest Latency)" },
            new RefreshRateOption { Value = 30, DisplayName = "30 Hz (Balanced)" }
        };

        public IReadOnlyList<PaceComparisonOption> PaceComparisonModes { get; } = new[]
        {
            new PaceComparisonOption { Value = PaceComparisonMode.SessionBest, DisplayName = "Session Best" },
            new PaceComparisonOption { Value = PaceComparisonMode.PreviousLap, DisplayName = "Previous Lap" }
        };

        public AdditionalAlertItemViewModel SelectedAdditionalAlert
        {
            get => _selectedAdditionalAlert;
            set
            {
                if (!ReferenceEquals(_selectedAdditionalAlert, value) && value != null)
                {
                    _selectedAdditionalAlert = value;
                    OnPropertyChanged();
                }
            }
        }

        public string PresetStatusMessage
        {
            get => _presetStatusMessage;
            set
            {
                string next = value ?? string.Empty;
                if (_presetStatusMessage != next)
                {
                    _presetStatusMessage = next;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasPresetStatus));
                }
            }
        }

        public bool HasPresetStatus => !string.IsNullOrEmpty(_presetStatusMessage);

        public string CarSearchText
        {
            get => _carSearchText;
            set
            {
                string next = value ?? string.Empty;
                if (_carSearchText != next)
                {
                    _carSearchText = next;
                    OnPropertyChanged();
                    ApplyCarFilter(preserveSelection: true);
                }
            }
        }

        public string CarSelectionStatus
        {
            get => _carSelectionStatus;
            private set
            {
                if (_carSelectionStatus != value)
                {
                    _carSelectionStatus = value;
                    OnPropertyChanged();
                }
            }
        }

        public CarOptionItem SelectedCar
        {
            get => _selectedCar;
            set
            {
                if (!ReferenceEquals(_selectedCar, value))
                {
                    _selectedCar = value;
                    if (!_isLoadingCarConfig && value != null)
                    {
                        _hasManualCarSelection = true;
                    }
                    OnPropertyChanged();
                    LoadSelectedCarConfig();
                }
            }
        }

        public CarShiftConfig SelectedCarConfig
        {
            get => _selectedCarConfig;
            private set
            {
                _selectedCarConfig = value;
                OnPropertyChanged();
            }
        }

        public string SyncStatus
        {
            get => _syncStatus;
            set { _syncStatus = value; OnPropertyChanged(); }
        }

        public bool IsSyncing
        {
            get => _isSyncing;
            set
            {
                if (_isSyncing != value)
                {
                    _isSyncing = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanSync));
                }
            }
        }

        public bool CanSync => !IsSyncing;

        public bool IsLiveTelemetryActive
        {
            get => _isLiveTelemetryActive;
            private set { if (_isLiveTelemetryActive != value) { _isLiveTelemetryActive = value; OnPropertyChanged(); } }
        }

        public string LiveCarDisplay
        {
            get => _liveCarDisplay;
            private set { if (_liveCarDisplay != value) { _liveCarDisplay = value; OnPropertyChanged(); } }
        }

        public string LiveGearDisplay
        {
            get => _liveGearDisplay;
            private set { if (_liveGearDisplay != value) { _liveGearDisplay = value; OnPropertyChanged(); } }
        }

        public string LiveRpmDisplay
        {
            get => _liveRpmDisplay;
            private set { if (_liveRpmDisplay != value) { _liveRpmDisplay = value; OnPropertyChanged(); } }
        }

        public string LiveUpshiftDisplay
        {
            get => _liveUpshiftDisplay;
            private set { if (_liveUpshiftDisplay != value) { _liveUpshiftDisplay = value; OnPropertyChanged(); } }
        }

        public string LiveDownshiftDisplay
        {
            get => _liveDownshiftDisplay;
            private set { if (_liveDownshiftDisplay != value) { _liveDownshiftDisplay = value; OnPropertyChanged(); } }
        }

        public string AnalysisShiftsDisplay
        {
            get => _analysisShiftsDisplay;
            private set { if (_analysisShiftsDisplay != value) { _analysisShiftsDisplay = value; OnPropertyChanged(); } }
        }

        public string AnalysisReactionDisplay
        {
            get => _analysisReactionDisplay;
            private set { if (_analysisReactionDisplay != value) { _analysisReactionDisplay = value; OnPropertyChanged(); } }
        }

        public string AnalysisDownReactionDisplay
        {
            get => _analysisDownReactionDisplay;
            private set { if (_analysisDownReactionDisplay != value) { _analysisDownReactionDisplay = value; OnPropertyChanged(); } }
        }

        public string AnalysisLimiterDisplay
        {
            get => _analysisLimiterDisplay;
            private set { if (_analysisLimiterDisplay != value) { _analysisLimiterDisplay = value; OnPropertyChanged(); } }
        }

        public string AnalysisOverallOffsetDisplay
        {
            get => _analysisOverallOffsetDisplay;
            private set { if (_analysisOverallOffsetDisplay != value) { _analysisOverallOffsetDisplay = value; OnPropertyChanged(); } }
        }

        public string OptimizerFeedback
        {
            get => _optimizerFeedback;
            private set { if (_optimizerFeedback != value) { _optimizerFeedback = value; OnPropertyChanged(); } }
        }

        public bool HasUpshiftStats
        {
            get => _hasUpshiftStats;
            private set { if (_hasUpshiftStats != value) { _hasUpshiftStats = value; OnPropertyChanged(); } }
        }

        public bool HasOptimalSuggestions
        {
            get => _hasOptimalSuggestions;
            private set { if (_hasOptimalSuggestions != value) { _hasOptimalSuggestions = value; OnPropertyChanged(); } }
        }

        public bool HasOverallUpshiftOffsetSuggestion
        {
            get => _hasOverallUpshiftOffsetSuggestion;
            private set { if (_hasOverallUpshiftOffsetSuggestion != value) { _hasOverallUpshiftOffsetSuggestion = value; OnPropertyChanged(); } }
        }

        public SettingsViewModel(ToneAlertsPlugin plugin)
        {
            _plugin = plugin;
            Settings.EnsureAudioConfigsInitialized();

            AdditionalAlerts = new[]
            {
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.PitLimiterActivated,
                    "Pit Limiter Activated",
                    "Plays once when the pit speed limiter is switched on.",
                    Color.FromRgb(0xD4, 0xA7, 0x4A),
                    Settings.PitLimiterAudio,
                    () => Settings.EnablePitLimiterAlert,
                    v => Settings.EnablePitLimiterAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.PitStopRelease,
                    "Pit Stop Release",
                    "Plays when pit service and mandatory repairs finish and the car is released.",
                    Color.FromRgb(0x3F, 0xB9, 0x50),
                    Settings.PitReleaseAudio,
                    () => Settings.EnablePitReleaseAlert,
                    v => Settings.EnablePitReleaseAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.AbsActive,
                    "ABS Activation",
                    "Plays when ABS intervenes while braking (optionally pulses at the configured repeat interval).",
                    Color.FromRgb(0xE0, 0x6C, 0x5A),
                    Settings.AbsAudio,
                    () => Settings.EnableAbsAlert,
                    v => Settings.EnableAbsAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.SectorFaster,
                    "Sector Faster",
                    "Plays at intermediate sector lines when faster than your selected pace baseline.",
                    Color.FromRgb(0x3F, 0xB9, 0x50),
                    Settings.SectorFasterAudio,
                    () => Settings.EnableSectorFasterAlert,
                    v => Settings.EnableSectorFasterAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.SectorSlower,
                    "Sector Slower",
                    "Plays at intermediate sector lines when losing time vs your selected pace baseline.",
                    Color.FromRgb(0xD9, 0x82, 0x45),
                    Settings.SectorSlowerAudio,
                    () => Settings.EnableSectorSlowerAlert,
                    v => Settings.EnableSectorSlowerAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.LapFaster,
                    "Lap Faster",
                    "Plays on lap completion when your valid lap improves on your selected pace baseline.",
                    Color.FromRgb(0x29, 0xA8, 0xDF),
                    Settings.LapFasterAudio,
                    () => Settings.EnableLapFasterAlert,
                    v => Settings.EnableLapFasterAlert = v),
                new AdditionalAlertItemViewModel(
                    AuxiliaryAlertKind.LapSlower,
                    "Lap Slower",
                    "Plays on lap completion when your valid lap loses time vs your selected pace baseline.",
                    Color.FromRgb(0xE0, 0x6C, 0x5A),
                    Settings.LapSlowerAudio,
                    () => Settings.EnableLapSlowerAlert,
                    v => Settings.EnableLapSlowerAlert = v)
            };
            _selectedAdditionalAlert = AdditionalAlerts[0];

            RefreshAudioDevices();
            RefreshCarList(preferLiveCar: true);
        }

        public void AttachAlertListeners()
        {
            for (int i = 0; i < AdditionalAlerts.Count; i++)
            {
                AdditionalAlerts[i].Attach();
            }
        }

        public void DetachAlertListeners()
        {
            for (int i = 0; i < AdditionalAlerts.Count; i++)
            {
                AdditionalAlerts[i].Detach();
            }
        }

        public void RefreshAudioDevices()
        {
            AudioDevices.Clear();
            foreach (AudioDeviceInfo dev in AudioAlertEngine.EnumerateOutputDevices())
            {
                AudioDevices.Add(dev);
            }
        }

        public void ResetAudioDriver()
        {
            try
            {
                _plugin.ResetAudioDriver();
            }
            catch
            {
                // Ignore errors while resetting audio driver
            }

            RefreshAudioDevices();
            PresetStatusMessage = "Audio driver reset.";
        }

        public void RefreshCarList(bool preferLiveCar = false)
        {
            string prevCleanKey = SelectedCar?.CleanKey;
            _allCars.Clear();

            var localProfiles = _plugin.Repository.LoadAllLocalProfiles("IRacing");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (CarDataProfile profile in localProfiles)
            {
                string key = NameCleaner.Clean(profile.CarId);
                if (string.IsNullOrEmpty(key) || !seen.Add(key))
                {
                    continue;
                }

                _allCars.Add(new CarOptionItem
                {
                    CarId = profile.CarId,
                    CleanKey = key,
                    DisplayName = $"{profile.CarName} [{profile.CarId}]",
                    Profile = profile
                });
            }

            foreach (CarShiftConfig cfg in Settings.SnapshotCarConfigs())
            {
                string key = NameCleaner.Clean(cfg.CarId);
                if (!string.IsNullOrEmpty(key) && seen.Add(key))
                {
                    _allCars.Add(new CarOptionItem
                    {
                        CarId = cfg.CarId,
                        CleanKey = key,
                        DisplayName = $"{cfg.CarName} [{cfg.CarId}] (No JSON)",
                        Profile = null
                    });
                }
            }

            // Ensure currently live iRacing car is present in the list even before first save
            string liveCarId = _plugin.LiveStatus.CarId;
            string liveCleanKey = IsValidCarId(liveCarId) ? NameCleaner.Clean(liveCarId) : string.Empty;
            if (!string.IsNullOrEmpty(liveCleanKey) && seen.Add(liveCleanKey))
            {
                string liveName = !string.IsNullOrWhiteSpace(_plugin.LiveStatus.LoadedCarName)
                    ? _plugin.LiveStatus.LoadedCarName
                    : liveCarId;
                _allCars.Add(new CarOptionItem
                {
                    CarId = liveCarId,
                    CleanKey = liveCleanKey,
                    DisplayName = $"{liveName} [{liveCarId}] (Live - No JSON)",
                    Profile = null
                });
            }

            _allCars.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));

            string targetKey = (preferLiveCar && !string.IsNullOrEmpty(liveCleanKey))
                ? liveCleanKey
                : (!string.IsNullOrEmpty(prevCleanKey) ? prevCleanKey : liveCleanKey);

            _isLoadingCarConfig = true;
            try
            {
                ApplyCarFilter(preserveSelection: false, preferredCleanKey: targetKey);
            }
            finally
            {
                _isLoadingCarConfig = false;
            }

            LoadSelectedCarConfig();
        }

        private void ApplyCarFilter(bool preserveSelection, string preferredCleanKey = null)
        {
            string targetKey = preserveSelection ? SelectedCar?.CleanKey : preferredCleanKey;
            string query = (_carSearchText ?? string.Empty).Trim();

            AvailableCars.Clear();
            foreach (CarOptionItem item in _allCars)
            {
                if (string.IsNullOrEmpty(query) ||
                    item.DisplayName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    item.CarId.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    AvailableCars.Add(item);
                }
            }

            CarOptionItem next = null;
            if (!string.IsNullOrEmpty(targetKey))
            {
                next = AvailableCars.FirstOrDefault(c =>
                    string.Equals(c.CleanKey, targetKey, StringComparison.OrdinalIgnoreCase));
            }

            if (next == null && AvailableCars.Count > 0)
            {
                next = AvailableCars[0];
            }

            _selectedCar = next;
            OnPropertyChanged(nameof(SelectedCar));

            if (preserveSelection)
            {
                LoadSelectedCarConfig();
            }
        }

        public void SelectCurrentLiveCar()
        {
            string liveCarId = _plugin.LiveStatus.CarId;
            if (!IsValidCarId(liveCarId))
            {
                CarSelectionStatus = "No active iRacing car detected yet. Enter a car on track first.";
                return;
            }

            // Clear filter so the live car is guaranteed to be visible
            if (!string.IsNullOrEmpty(_carSearchText))
            {
                _carSearchText = string.Empty;
                OnPropertyChanged(nameof(CarSearchText));
            }

            Settings.GetOrCreateCarConfig(liveCarId, _plugin.LiveStatus.LoadedCarName);
            _hasManualCarSelection = false;
            RefreshCarList(preferLiveCar: true);
        }

        public void OnActiveCarChanged(string carId, CarDataProfile profile)
        {
            if (!IsValidCarId(carId))
            {
                return;
            }

            string cleanIncoming = NameCleaner.Clean(carId);
            bool viewingSameCar = SelectedCar != null &&
                                  string.Equals(SelectedCar.CleanKey, cleanIncoming, StringComparison.OrdinalIgnoreCase);

            if (!_hasManualCarSelection || viewingSameCar)
            {
                RefreshCarList(preferLiveCar: !_hasManualCarSelection);
            }
            else
            {
                UpdateCarSelectionStatus();
            }
        }

        public void LoadSelectedCarConfig()
        {
            _isLoadingCarConfig = true;
            try
            {
                GearRows.Clear();
                if (SelectedCar == null)
                {
                    SelectedCarConfig = null;
                    CarSelectionStatus = _allCars.Count == 0
                        ? "No car profiles cached yet. Open Data Source tab to sync iRacing cars, or enter a car in iRacing."
                        : "No cars match the current filter.";
                    return;
                }

                CarShiftConfig cfg = Settings.GetOrCreateCarConfig(SelectedCar.CarId, SelectedCar.Profile?.CarName);
                CarShiftConfig snapshot;
                lock (Settings.SyncRoot)
                {
                    snapshot = cfg.Clone();
                }

                int maxGear = Math.Max(SelectedCar.Profile?.MaxGearInProfile ?? 0, 6);
                if (snapshot.GearRatios.Count > 0)
                {
                    maxGear = Math.Max(maxGear, snapshot.GearRatios.Keys.Max());
                }
                if (snapshot.CustomUpshiftRpmByGear.Count > 0)
                {
                    maxGear = Math.Max(maxGear, snapshot.CustomUpshiftRpmByGear.Keys.Max());
                }
                if (snapshot.CustomDownshiftRpmByGear.Count > 0)
                {
                    maxGear = Math.Max(maxGear, snapshot.CustomDownshiftRpmByGear.Keys.Max());
                }
                if (snapshot.UpshiftStatsByGear != null && snapshot.UpshiftStatsByGear.Count > 0)
                {
                    maxGear = Math.Max(maxGear, snapshot.UpshiftStatsByGear.Keys.Max());
                }

                for (int g = 1; g <= maxGear; g++)
                {
                    int redline = 0;
                    SelectedCar.Profile?.TryGetGearRedline(g, out redline);

                    snapshot.GearRatios.TryGetValue(g, out double ratio);
                    snapshot.CustomUpshiftRpmByGear.TryGetValue(g, out int customUp);
                    snapshot.CustomDownshiftRpmByGear.TryGetValue(g, out int customDown);

                    var row = new GearRowViewModel
                    {
                        Gear = g,
                        JsonRedlineRpm = redline,
                        GearRatio = ratio,
                        CustomUpshiftRpm = customUp,
                        CustomDownshiftRpm = customDown
                    };
                    GearRows.Add(row);
                }

                SelectedCarConfig = cfg;
                OptimizerFeedback = string.Empty;
                RecalculateGearPreviews(snapshot);
                RefreshUpshiftAnalysis(snapshot);
                UpdateCarSelectionStatus();
            }
            finally
            {
                _isLoadingCarConfig = false;
            }
        }

        public void OnUpshiftStatsUpdated(string carId)
        {
            if (SelectedCar == null || string.IsNullOrWhiteSpace(carId))
            {
                return;
            }

            if (string.Equals(SelectedCar.CleanKey, NameCleaner.Clean(carId), StringComparison.OrdinalIgnoreCase))
            {
                RefreshUpshiftAnalysis();
            }
        }

        public void RefreshUpshiftAnalysis(CarShiftConfig preClonedSnapshot = null)
        {
            if (SelectedCarConfig == null)
            {
                ShiftAnalysisRows.Clear();
                AnalysisShiftsDisplay = "0 up / 0 down";
                AnalysisReactionDisplay = "—";
                AnalysisDownReactionDisplay = "—";
                AnalysisLimiterDisplay = "0 (0%)";
                AnalysisOverallOffsetDisplay = "—";
                _suggestedOverallUpshiftOffsetRpm = null;
                HasUpshiftStats = false;
                HasOptimalSuggestions = false;
                HasOverallUpshiftOffsetSuggestion = false;
                return;
            }

            CarShiftConfig snapshot = preClonedSnapshot;
            if (snapshot == null)
            {
                lock (Settings.SyncRoot)
                {
                    snapshot = SelectedCarConfig.Clone();
                }
            }

            int maxGear = GearRows.Count > 0 ? GearRows[GearRows.Count - 1].Gear : 6;
            CarUpshiftAnalysisSummary summary = UpshiftAnalyzer.ComputeSummary(
                SelectedCar?.Profile,
                snapshot,
                maxGear,
                snapshot.LastKnownMaxRpm);

            AnalysisShiftsDisplay = $"{summary.TotalUpshifts} up / {summary.TotalDownshifts} down";
            AnalysisReactionDisplay = summary.HasAnyReactionData
                ? $"{summary.OverallMedianReactionMs:F0} ms"
                : "—";
            AnalysisDownReactionDisplay = summary.HasAnyDownshiftReactionData
                ? $"{summary.OverallMedianDownshiftReactionMs:F0} ms"
                : "—";
            AnalysisLimiterDisplay = $"{summary.TotalLimiterHits} ({summary.LimiterHitPercent:F0}%)";
            _suggestedOverallUpshiftOffsetRpm = summary.SuggestedOverallUpshiftOffsetRpm;
            AnalysisOverallOffsetDisplay = summary.SuggestedOverallUpshiftOffsetRpm.HasValue
                ? $"{summary.SuggestedOverallUpshiftOffsetRpm.Value:+0;-0;0} RPM"
                : "—";

            HasUpshiftStats = summary.TotalShifts > 0;
            HasOptimalSuggestions = summary.HasAnySuggestions;
            HasOverallUpshiftOffsetSuggestion = summary.HasOverallUpshiftOffsetSuggestion;

            bool canReuseRows = ShiftAnalysisRows.Count == GearRows.Count;
            if (canReuseRows)
            {
                for (int i = 0; i < GearRows.Count; i++)
                {
                    if (ShiftAnalysisRows[i].Gear != GearRows[i].Gear)
                    {
                        canReuseRows = false;
                        break;
                    }
                }
            }

            if (!canReuseRows)
            {
                ShiftAnalysisRows.Clear();
                for (int i = 0; i < GearRows.Count; i++)
                {
                    ShiftAnalysisRows.Add(new ShiftAnalysisRowViewModel { Gear = GearRows[i].Gear });
                }
            }

            for (int i = 0; i < GearRows.Count; i++)
            {
                ShiftAnalysisRowViewModel row = ShiftAnalysisRows[i];
                if (summary.PerGear.TryGetValue(row.Gear, out GearUpshiftRecommendation rec))
                {
                    row.SuggestedUpshiftRpm = rec.SuggestedUpshiftRpm;
                    row.SuggestedUpshiftOffsetRpm = rec.SuggestedUpshiftOffsetRpm;
                    row.SuggestedDownshiftRpm = rec.SuggestedDownshiftRpm;
                    row.SuggestedDownshiftOffsetRpm = rec.SuggestedDownshiftOffsetRpm;

                    row.UpRxDisplay = rec.MedianReactionMs > 0 ? $"{rec.MedianReactionMs:F0} ms" : "—";
                    row.AvgUpDisplay = rec.AverageShiftRpm > 0
                        ? (rec.LimiterHitCount > 0 ? $"{rec.AverageShiftRpm:F0} ({rec.LimiterHitCount} lim)" : $"{rec.AverageShiftRpm:F0}")
                        : "—";
                    row.OptimalUpOffsetDisplay = rec.HasUpshiftSuggestion
                        ? $"{rec.SuggestedUpshiftOffsetRpm:+0;-0;0} RPM ({rec.SuggestedUpshiftRpm})"
                        : "—";

                    row.DownRxDisplay = rec.MedianDownshiftReactionMs > 0 ? $"{rec.MedianDownshiftReactionMs:F0} ms" : "—";
                    row.OptimalDownOffsetDisplay = rec.HasDownshiftSuggestion
                        ? $"{rec.SuggestedDownshiftOffsetRpm:+0;-0;0} RPM ({rec.SuggestedDownshiftRpm})"
                        : "—";
                }
                else
                {
                    row.SuggestedUpshiftRpm = 0;
                    row.SuggestedUpshiftOffsetRpm = 0;
                    row.SuggestedDownshiftRpm = 0;
                    row.SuggestedDownshiftOffsetRpm = 0;
                    row.UpRxDisplay = "—";
                    row.AvgUpDisplay = "—";
                    row.OptimalUpOffsetDisplay = "—";
                    row.DownRxDisplay = "—";
                    row.OptimalDownOffsetDisplay = "—";
                }
            }
        }

        public void ApplyOverallUpshiftOffset()
        {
            if (SelectedCarConfig == null || !_suggestedOverallUpshiftOffsetRpm.HasValue)
            {
                return;
            }

            int offset = _suggestedOverallUpshiftOffsetRpm.Value;
            lock (Settings.SyncRoot)
            {
                SelectedCarConfig.UpshiftRpmOffset = offset;
                SelectedCarConfig.CustomUpshiftRpmByGear.Clear();
            }

            foreach (GearRowViewModel gearRow in GearRows)
            {
                gearRow.CustomUpshiftRpm = 0;
            }

            RecalculateGearPreviews();
            _plugin.SaveSettings();
            OptimizerFeedback = $"Applied overall upshift offset ({offset:+0;-0;0} RPM).";
        }

        public void ApplyOptimalUpshiftSettings()
        {
            if (SelectedCarConfig == null)
            {
                return;
            }

            int appliedUp = 0;
            int appliedDown = 0;
            lock (Settings.SyncRoot)
            {
                if (_suggestedOverallUpshiftOffsetRpm.HasValue)
                {
                    SelectedCarConfig.UpshiftRpmOffset = _suggestedOverallUpshiftOffsetRpm.Value;
                }

                foreach (ShiftAnalysisRowViewModel row in ShiftAnalysisRows)
                {
                    GearRowViewModel gearRow = GearRows.FirstOrDefault(g => g.Gear == row.Gear);
                    if (row.SuggestedUpshiftRpm > 0)
                    {
                        SelectedCarConfig.CustomUpshiftRpmByGear[row.Gear] = row.SuggestedUpshiftRpm;
                        if (gearRow != null) gearRow.CustomUpshiftRpm = row.SuggestedUpshiftRpm;
                        appliedUp++;
                    }

                    if (row.SuggestedDownshiftRpm > 0)
                    {
                        SelectedCarConfig.CustomDownshiftRpmByGear[row.Gear] = row.SuggestedDownshiftRpm;
                        if (gearRow != null) gearRow.CustomDownshiftRpm = row.SuggestedDownshiftRpm;
                        appliedDown++;
                    }
                }
            }

            if (appliedUp > 0 || appliedDown > 0)
            {
                RecalculateGearPreviews();
                _plugin.SaveSettings();
                OptimizerFeedback = $"Applied optimal settings ({appliedUp} up, {appliedDown} down).";
            }
        }

        public void ClearSelectedCarUpshiftStats()
        {
            if (SelectedCarConfig == null)
            {
                return;
            }

            lock (Settings.SyncRoot)
            {
                SelectedCarConfig.UpshiftStatsByGear?.Clear();
            }

            _plugin.ResetUpshiftAnalyzer();
            OptimizerFeedback = "Upshift stats cleared.";
            RefreshUpshiftAnalysis();
            _plugin.SaveSettings();
        }

        private void UpdateCarSelectionStatus()
        {
            if (SelectedCar == null)
            {
                return;
            }

            string liveCarId = _plugin.LiveStatus.CarId;
            bool isLiveMatch = IsValidCarId(liveCarId) &&
                               string.Equals(SelectedCar.CleanKey, NameCleaner.Clean(liveCarId), StringComparison.OrdinalIgnoreCase);

            int learnedCount = GearRows.Count(r => r.GearRatio > 0);
            string profilePart = SelectedCar.Profile != null
                ? $"JSON loaded ({SelectedCar.Profile.MaxGearInProfile} gears)"
                : (SelectedCarConfig != null && SelectedCarConfig.LastKnownMaxRpm > 0
                    ? $"No JSON profile (using telemetry MaxRpm: {SelectedCarConfig.LastKnownMaxRpm:F0})"
                    : "No JSON profile (using iRacing MaxRpm fallback)");

            string livePart = isLiveMatch
                ? "Active in iRacing"
                : (IsValidCarId(liveCarId) ? $"Live in iRacing: {liveCarId}" : "iRacing offline");

            CarSelectionStatus = $"{profilePart}  |  Ratios: {learnedCount}/{GearRows.Count}  |  {livePart}";
        }

        public void ApplyAutoLearnedRatio(string carId, int gear, double ratio)
        {
            if (SelectedCar == null || string.IsNullOrWhiteSpace(carId) || gear < 1 || ratio <= 0)
            {
                return;
            }

            if (!string.Equals(SelectedCar.CleanKey, NameCleaner.Clean(carId), StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            GearRowViewModel row = GearRows.FirstOrDefault(r => r.Gear == gear);
            if (row != null)
            {
                row.GearRatio = ratio;
                RecalculateGearPreviews();
                UpdateCarSelectionStatus();
            }
            else
            {
                LoadSelectedCarConfig();
            }
        }

        public void SaveCarScalarSettings()
        {
            if (_isLoadingCarConfig || SelectedCarConfig == null)
            {
                return;
            }

            RecalculateGearPreviews();
            _plugin.SaveSettings();
        }

        public void CommitGearRowsToConfig()
        {
            if (_isLoadingCarConfig || SelectedCarConfig == null)
            {
                return;
            }

            lock (Settings.SyncRoot)
            {
                SelectedCarConfig.GearRatios.Clear();
                SelectedCarConfig.CustomUpshiftRpmByGear.Clear();
                SelectedCarConfig.CustomDownshiftRpmByGear.Clear();

                foreach (GearRowViewModel row in GearRows)
                {
                    if (row.GearRatio > 0)
                    {
                        SelectedCarConfig.GearRatios[row.Gear] = row.GearRatio;
                    }

                    if (row.CustomUpshiftRpm > 0)
                    {
                        SelectedCarConfig.CustomUpshiftRpmByGear[row.Gear] = row.CustomUpshiftRpm;
                    }

                    if (row.CustomDownshiftRpm > 0)
                    {
                        SelectedCarConfig.CustomDownshiftRpmByGear[row.Gear] = row.CustomDownshiftRpm;
                    }
                }
            }

            RecalculateGearPreviews();
            UpdateCarSelectionStatus();
            _plugin.SaveSettings();
        }

        public void RecalculateGearPreviews(CarShiftConfig preClonedSnapshot = null)
        {
            if (SelectedCarConfig == null)
            {
                return;
            }

            CarShiftConfig snapshot = preClonedSnapshot;
            if (snapshot == null)
            {
                lock (Settings.SyncRoot)
                {
                    snapshot = SelectedCarConfig.Clone();
                }
            }

            CarDataProfile profile = SelectedCar?.Profile;
            double carFallbackMaxRpm = snapshot.LastKnownMaxRpm;
            foreach (GearRowViewModel row in GearRows)
            {
                double fallbackMaxRpm = row.JsonRedlineRpm > 0 ? row.JsonRedlineRpm : carFallbackMaxRpm;
                row.ComputedUpshiftRpm = ShiftEvaluator.ComputeUpshiftRpm(row.Gear, profile, snapshot, fallbackMaxRpm);
                row.ComputedDownshiftRpm = ShiftEvaluator.ComputeDownshiftRpm(row.Gear, profile, snapshot, fallbackMaxRpm);
            }
        }

        public void ClearSelectedCarRatios()
        {
            if (SelectedCarConfig == null)
            {
                return;
            }

            lock (Settings.SyncRoot)
            {
                SelectedCarConfig.GearRatios.Clear();
            }

            _plugin.ResetGearRatioLearner();
            LoadSelectedCarConfig();
            _plugin.SaveSettings();
        }

        public void ResetSelectedCarToDefaults()
        {
            if (SelectedCarConfig == null)
            {
                return;
            }

            _isLoadingCarConfig = true;
            try
            {
                lock (Settings.SyncRoot)
                {
                    SelectedCarConfig.UpshiftRpmOffset = Settings.DefaultUpshiftRpmOffset;
                    SelectedCarConfig.DownshiftRpmMargin = Settings.DefaultDownshiftRpmMargin;
                    SelectedCarConfig.FallbackDownshiftRedlinePercent = Settings.DefaultFallbackDownshiftPercent;
                    SelectedCarConfig.DownshiftMode = DownshiftCalculationMode.GearRatioBased;
                    SelectedCarConfig.GearRatios.Clear();
                    SelectedCarConfig.CustomUpshiftRpmByGear.Clear();
                    SelectedCarConfig.CustomDownshiftRpmByGear.Clear();
                    SelectedCarConfig.UpshiftStatsByGear?.Clear();
                }
            }
            finally
            {
                _isLoadingCarConfig = false;
            }

            _plugin.ResetGearRatioLearner();
            _plugin.ResetUpshiftAnalyzer();
            LoadSelectedCarConfig();
            _plugin.SaveSettings();
        }

        public void ClearWav(AudioAlertConfig config)
        {
            if (config == null)
            {
                return;
            }

            config.WavFilePath = string.Empty;
            ApplyAndSave();
        }

        public async Task SyncIRacingDataAsync()
        {
            if (IsSyncing)
            {
                return;
            }

            IsSyncing = true;
            SyncStatus = "Fetching manifest.json from GitHub...";
            _plugin.ApplySettings();

            try
            {
                var progress = new Progress<SyncProgressReport>(r =>
                {
                    SyncStatus = $"Syncing {r.Completed}/{r.Total} (Failed: {r.Failed}) - {r.CurrentItem}";
                });

                SyncProgressReport finalReport = await _plugin.Repository.SyncGameFromGitHubAsync("IRacing", progress, _plugin.ShutdownToken);
                SyncStatus = $"Synced {finalReport.Completed - finalReport.Failed}/{finalReport.Total} iRacing car profiles.";
                _plugin.InvalidateActiveProfile();
                RefreshCarList(preferLiveCar: !_hasManualCarSelection);
            }
            catch (OperationCanceledException)
            {
                SyncStatus = "Sync cancelled.";
            }
            catch (Exception ex)
            {
                SyncStatus = $"Sync error: {ex.Message}";
            }
            finally
            {
                IsSyncing = false;
            }
        }

        public void UpdateLiveTelemetry()
        {
            LiveStatusSnapshot s = _plugin.LiveStatus;
            int rpm = _plugin.LiveRoundedRpm;

            if (ReferenceEquals(s, _lastRenderedLiveStatus))
            {
                if (_isLiveTelemetryActive && rpm != _lastRenderedRpm)
                {
                    _lastRenderedRpm = rpm;
                    LiveRpmDisplay = rpm > 0 ? rpm.ToString(CultureInfo.InvariantCulture) : "0";
                }
                return;
            }

            _lastRenderedLiveStatus = s;
            _lastRenderedRpm = rpm;
            bool isLive = IsValidCarId(s.CarId);
            IsLiveTelemetryActive = isLive;

            if (isLive)
            {
                string displayCar = !string.IsNullOrWhiteSpace(s.LoadedCarName) ? s.LoadedCarName : s.CarId;
                LiveCarDisplay = $"{displayCar} ({s.GameName})";
                LiveGearDisplay = string.IsNullOrWhiteSpace(s.Gear) ? "-" : s.Gear;
                LiveRpmDisplay = rpm > 0 ? rpm.ToString(CultureInfo.InvariantCulture) : "0";
                LiveUpshiftDisplay = s.UpshiftRpm > 0 ? $"{s.UpshiftRpm:F0}" : "-";
                LiveDownshiftDisplay = s.DownshiftRpm > 0 ? $"{s.DownshiftRpm:F0}" : "-";
            }
            else
            {
                LiveCarDisplay = string.Equals(s.GameName, "Offline", StringComparison.OrdinalIgnoreCase)
                    ? "Waiting for iRacing..."
                    : $"{s.GameName} {s.ProfileName}";
                LiveGearDisplay = "-";
                LiveRpmDisplay = "-";
                LiveUpshiftDisplay = "-";
                LiveDownshiftDisplay = "-";
            }
        }

        public void ApplyAndSave()
        {
            CommitGearRowsToConfig();
            _plugin.ApplySettings();
        }

        public bool ExportPreset(string filePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(filePath))
            {
                error = "No file path selected.";
                return false;
            }

            try
            {
                string presetName = Path.GetFileNameWithoutExtension(filePath);
                ToneAlertPreset preset;
                lock (Settings.SyncRoot)
                {
                    preset = ToneAlertPreset.FromSettings(Settings, presetName);
                }

                string json = preset.ToJson();
                File.WriteAllText(filePath, json, new UTF8Encoding(false));
                PresetStatusMessage = $"Exported '{Path.GetFileName(filePath)}'";
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to export preset: {ex.Message}";
                return false;
            }
        }

        public bool ImportPreset(string filePath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = "Selected preset file does not exist.";
                return false;
            }

            try
            {
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                if (!ToneAlertPreset.TryFromJson(json, out ToneAlertPreset preset, out error))
                {
                    return false;
                }

                lock (Settings.SyncRoot)
                {
                    preset.ApplyTo(Settings);
                }

                for (int i = 0; i < AdditionalAlerts.Count; i++)
                {
                    AdditionalAlerts[i].RefreshFromSettings();
                }

                _plugin.ApplySettings();
                PresetStatusMessage = $"Imported '{Path.GetFileName(filePath)}'";
                return true;
            }
            catch (Exception ex)
            {
                error = $"Failed to import preset: {ex.Message}";
                return false;
            }
        }

        public void TestUpshiftSound()
        {
            try
            {
                _plugin.AudioEngine.TestAlert(Settings.UpshiftAudio, Settings.MasterVolume, Settings.AudioOutputDeviceId);
            }
            catch
            {
                // Ignore audio playback errors during UI test
            }
        }

        public void TestDownshiftSound()
        {
            try
            {
                _plugin.AudioEngine.TestAlert(Settings.DownshiftAudio, Settings.MasterVolume, Settings.AudioOutputDeviceId);
            }
            catch
            {
                // Ignore audio playback errors during UI test
            }
        }

        public void TestSelectedAdditionalAlert()
        {
            if (SelectedAdditionalAlert?.Config == null)
            {
                return;
            }

            try
            {
                _plugin.AudioEngine.TestAlert(SelectedAdditionalAlert.Config, Settings.MasterVolume, Settings.AudioOutputDeviceId);
            }
            catch
            {
                // Ignore audio playback errors during UI test
            }
        }

        private static bool IsValidCarId(string carId)
            => !string.IsNullOrWhiteSpace(carId) && carId != "-";

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
