using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameReaderCommon;
using ToneAlerts.Core.Data;
using ToneAlerts.Core.Evaluation;
using ToneAlerts.Core.Settings;
using ToneAlerts.Plugin.Audio;
using ToneAlerts.Plugin.UI;
using SimHub.Plugins;

namespace ToneAlerts.Plugin
{
    [PluginName("Tone Alerts")]
    [PluginDescription("Low-latency audio shift, pit limiter, pit release, ABS, and pace tone alerts for iRacing backed by Lovely Car Data.")]
    [PluginAuthor("ToneAlerts")]
    public class ToneAlertsPlugin : IPlugin, IDataPlugin, IWPFSettingsV2
    {
        private const string SettingsKey = "ToneAlertsSettings";
        private const int AudioRebuildDebounceMs = 120;

        private readonly ShiftEvaluator _evaluator = new ShiftEvaluator();
        private readonly AuxiliaryAlertEvaluator _auxEvaluator = new AuxiliaryAlertEvaluator();
        private readonly GearRatioLearner _ratioLearner = new GearRatioLearner();
        private readonly UpshiftAnalyzer _upshiftAnalyzer = new UpshiftAnalyzer();
        private readonly TelemetrySnapshot _reusableSnapshot = new TelemetrySnapshot();
        private readonly object _profileLock = new object();
        private readonly object _saveIoLock = new object();
        private readonly HashSet<string> _fetchesInFlight = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private static readonly long JitterLookaheadTicks = Stopwatch.Frequency * 3 / 1000; // 3ms jitter tolerance
        private static readonly long PitRawPollIntervalTicks = Stopwatch.Frequency / 10;    // 10 Hz pit-service polling
        private static readonly long IdleAudioSuspendTicks = Stopwatch.Frequency * 20;      // 20s replay/menu idle suspend

        private sealed class ActiveCarContext
        {
            public readonly string GameName;
            public readonly string CarId;
            public readonly CarDataProfile Profile;
            public readonly CarShiftConfig CarConfig;

            public ActiveCarContext(string gameName, string carId, CarDataProfile profile, CarShiftConfig carConfig)
            {
                GameName = gameName;
                CarId = carId;
                Profile = profile;
                CarConfig = carConfig;
            }
        }

        private CancellationTokenSource _shutdownCts;
        private Timer _audioRebuildTimer;
        private long _nextUpdateStopwatchTicks;
        private long _nextPitRawPollTicks;
        private long _outOfCockpitSinceTicks;
        private bool _cachedPitstopActive;
        private int _cachedPitServiceStatus;
        private double _cachedPitRepairLeftSec;
        private string _inactiveGameName;
        private string _lastNonEmptyCarId;
        private string _lastNonEmptyGameName;

        private volatile ActiveCarContext _activeContext;
        private volatile bool _audioDirty;
        private volatile bool _isInCockpitOrPits;
        private volatile bool _trackingPitService;
        private volatile bool _analyticsSavePending;
        private int _backgroundSaveInFlight;
        private int _audioLifecycleInFlight;
        private volatile bool _desiredAudioWarm;
        private volatile int _liveRoundedRpm;
        private volatile LiveStatusSnapshot _liveStatus = LiveStatusSnapshot.Offline;
        private ImageSource _pictureIcon;

        public event Action<string, int, double> GearRatioAutoLearned;
        public event Action<string, CarDataProfile> ActiveCarProfileChanged;
        public event Action<string> UpshiftStatsUpdated;

        public CancellationToken ShutdownToken => _shutdownCts?.Token ?? CancellationToken.None;

        public PluginManager PluginManager { get; set; }
        public PluginSettings Settings { get; private set; }
        public LovelyCarDataRepository Repository { get; private set; }
        public AudioAlertEngine AudioEngine { get; private set; }

        public string LeftMenuTitle => "Tone Alerts";
        public ImageSource PictureIcon => _pictureIcon ?? (_pictureIcon = LoadSidebarIcon());

        private static ImageSource LoadSidebarIcon()
        {
            try
            {
                Assembly asm = typeof(ToneAlertsPlugin).Assembly;
                using (Stream stream = asm.GetManifestResourceStream("ToneAlerts.Plugin.Resources.SidebarIcon.png"))
                {
                    if (stream == null)
                    {
                        return null;
                    }

                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = stream;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch
            {
                return null;
            }
        }

        public LiveStatusSnapshot LiveStatus => _liveStatus;
        public int LiveRoundedRpm => _liveRoundedRpm;

        public void Init(PluginManager pluginManager)
        {
            PluginManager = pluginManager;
            _shutdownCts = new CancellationTokenSource();
            Settings = this.ReadCommonSettings(SettingsKey, () => new PluginSettings()) ?? new PluginSettings();
            Settings.EnsureAudioConfigsInitialized();
            if (Settings.CarConfigs == null) Settings.CarConfigs = new Dictionary<string, CarShiftConfig>(StringComparer.OrdinalIgnoreCase);

            Repository = new LovelyCarDataRepository(Settings.LocalDataFolder)
            {
                RepoOwner = Settings.GitHubRepoOwner,
                RepoName = Settings.GitHubRepoName,
                Branch = Settings.GitHubBranch
            };

            AudioEngine = new AudioAlertEngine();
            ConfigureAudioSafe(startPlayback: false, forceEndpointCheck: false);
            _audioRebuildTimer = new Timer(OnAudioRebuildTimerTick, null, Timeout.Infinite, Timeout.Infinite);

            Settings.PropertyChanged += OnSettingsPropertyChanged;
            SubscribeAudioConfigEvents(subscribe: true);

            this.AttachDelegate("UpshiftRpm", () => _liveStatus.UpshiftRpm);
            this.AttachDelegate("DownshiftRpm", () => _liveStatus.DownshiftRpm);
            this.AttachDelegate("UpshiftActive", () => _liveStatus.UpshiftActive);
            this.AttachDelegate("DownshiftActive", () => _liveStatus.DownshiftActive);
            this.AttachDelegate("LoadedCarName", () => _liveStatus.LoadedCarName);

            SimHub.Logging.Current.Info("[ToneAlerts] Plugin initialized.");
        }

        public void DataUpdate(PluginManager pluginManager, ref GameData data)
        {
            if (data == null || !data.GameRunning || data.NewData == null)
            {
                if (!ReferenceEquals(_liveStatus, LiveStatusSnapshot.Offline))
                {
                    ResetRuntimeStateOnDisconnect(clearPaceSession: true);
                    _liveStatus = LiveStatusSnapshot.Offline;
                    RequestAudioWarmStateAsync(warm: false);
                    FlushPendingAnalyticsSaveAsync();
                }
                return;
            }

            string gameName = data.GameName ?? string.Empty;
            if (Settings.OnlyActiveInIRacing &&
                !string.Equals(gameName, "IRacing", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.Equals(_inactiveGameName, gameName, StringComparison.Ordinal))
                {
                    _inactiveGameName = gameName;
                    ResetRuntimeStateOnDisconnect(clearPaceSession: true);
                    _liveStatus = new LiveStatusSnapshot(
                        gameName,
                        "-",
                        "(Inactive - Only Active in iRacing)",
                        string.Empty,
                        "-",
                        0,
                        0,
                        false,
                        false);
                    RequestAudioWarmStateAsync(warm: false);
                    FlushPendingAnalyticsSaveAsync();
                }
                return;
            }

            long nowSw = Stopwatch.GetTimestamp();
            int targetHz = Settings.TelemetryRefreshRateHz;
            if (targetHz > 0 && targetHz < 60)
            {
                if (nowSw + JitterLookaheadTicks < _nextUpdateStopwatchTicks)
                {
                    return;
                }

                long intervalTicks = Stopwatch.Frequency / targetHz;
                long next = _nextUpdateStopwatchTicks + intervalTicks;
                _nextUpdateStopwatchTicks = next > nowSw - intervalTicks ? next : nowSw + intervalTicks;
            }

            _inactiveGameName = null;

            StatusDataBase nd = data.NewData;
            string carId = nd.CarId ?? string.Empty;
            string carModel = nd.CarModel ?? carId;

            ActiveCarContext ctx = _activeContext;
            if (ctx == null ||
                !string.Equals(ctx.CarId, carId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(ctx.GameName, gameName, StringComparison.OrdinalIgnoreCase))
            {
                ctx = LoadCarContextSlow(gameName, carId, carModel);
            }

            CarDataProfile profile = ctx.Profile;
            CarShiftConfig carConfig = ctx.CarConfig;

            double maxRpm = nd.MaxRpm;
            if (maxRpm <= 0)
            {
                maxRpm = nd.CarSettings_MaxRPM;
            }

            TelemetrySnapshot snapshot = _reusableSnapshot;
            snapshot.GameRunning = true;
            snapshot.GameName = gameName;
            snapshot.CarId = carId;
            snapshot.CarModel = carModel;
            snapshot.Gear = nd.Gear ?? string.Empty;
            snapshot.MaxGears = nd.CarSettings_MaxGears;
            snapshot.Rpms = nd.Rpms;
            snapshot.MaxRpm = maxRpm;
            snapshot.SpeedKmh = nd.SpeedKmh;
            snapshot.Brake = nd.Brake;
            snapshot.Throttle = nd.Throttle;
            snapshot.Clutch = nd.Clutch;
            snapshot.IsInPitLane = nd.IsInPitLane != 0 || nd.IsInPit != 0;
            snapshot.IsInPitStall = nd.IsInPit != 0;
            snapshot.PitLimiterOn = nd.PitLimiterOn != 0;
            snapshot.AbsActive = nd.ABSActive != 0;
            snapshot.LastPitStopDurationSec = nd.LastPitStopDuration;

            // Keep WASAPI warm while in-cockpit/pits for sub-20ms response, and auto-suspend
            // after 20s in replays/garage menus so idle background CPU and audiodg wakeups drop to 0.
            bool inCockpitOrPits = !string.IsNullOrEmpty(carId) &&
                                   (snapshot.Rpms > 0.5 ||
                                    snapshot.SpeedKmh > 0.5 ||
                                    snapshot.IsInPitStall ||
                                    snapshot.IsInPitLane ||
                                    snapshot.PitLimiterOn);

            if (inCockpitOrPits)
            {
                _isInCockpitOrPits = true;
                _outOfCockpitSinceTicks = 0;
                _desiredAudioWarm = true;
                if (AudioEngine != null && !AudioEngine.IsWarm)
                {
                    RequestAudioWarmStateAsync(warm: true);
                }
            }
            else
            {
                _isInCockpitOrPits = false;
                if (_analyticsSavePending)
                {
                    FlushPendingAnalyticsSaveAsync();
                }

                if (AudioEngine != null && AudioEngine.IsWarm)
                {
                    if (_outOfCockpitSinceTicks == 0)
                    {
                        _outOfCockpitSinceTicks = nowSw;
                    }
                    else if (nowSw - _outOfCockpitSinceTicks >= IdleAudioSuspendTicks)
                    {
                        _outOfCockpitSinceTicks = 0;
                        RequestAudioWarmStateAsync(warm: false);
                    }
                }
            }

            // Only poll raw pit-service properties when Pit Stop Release is enabled and the car is in
            // its pit stall (throttled to 10 Hz) or transitioning out of tracked pit service.
            if (Settings.EnablePitReleaseAlert && (snapshot.IsInPitStall || _trackingPitService))
            {
                if (!snapshot.IsInPitStall || nowSw >= _nextPitRawPollTicks)
                {
                    _nextPitRawPollTicks = nowSw + PitRawPollIntervalTicks;
                    _cachedPitstopActive = ReadRawBool(pluginManager, "DataCorePlugin.GameRawData.Telemetry.PitstopActive");
                    _cachedPitServiceStatus = ReadRawInt(pluginManager, "DataCorePlugin.GameRawData.Telemetry.PlayerCarPitSvStatus");
                    _cachedPitRepairLeftSec = ReadRawDouble(pluginManager, "DataCorePlugin.GameRawData.Telemetry.PitRepairLeft");
                }

                snapshot.PitstopActive = _cachedPitstopActive;
                snapshot.PitServiceStatus = _cachedPitServiceStatus;
                snapshot.PitRepairLeftSec = _cachedPitRepairLeftSec;
            }
            else
            {
                _nextPitRawPollTicks = 0;
                _cachedPitstopActive = false;
                _cachedPitServiceStatus = 0;
                _cachedPitRepairLeftSec = 0.0;
                snapshot.PitstopActive = false;
                snapshot.PitServiceStatus = 0;
                snapshot.PitRepairLeftSec = 0.0;
            }

            snapshot.CompletedLaps = nd.CompletedLaps;
            snapshot.CurrentSectorIndex = nd.CurrentSectorIndex;
            snapshot.LastLapTimeSec = nd.LastLapTime.TotalSeconds;
            snapshot.LastCompletedSectorTimeSec = nd.LastCompletedSectorTime.TotalSeconds;
            snapshot.Sector1TimeSec = nd.Sector1Time?.TotalSeconds ?? 0.0;
            snapshot.Sector2TimeSec = nd.Sector2Time?.TotalSeconds ?? 0.0;
            snapshot.Sector3TimeSec = nd.Sector3LastLapTime?.TotalSeconds ?? 0.0;
            snapshot.IsLapValid = nd.IsLapValid && !nd.LapInvalidated;
            snapshot.TimestampUtc = DateTime.UtcNow;

            ShiftEvaluationResult eval;
            AuxiliaryAlertFlags auxAlerts;
            bool learnedNewRatio = false;
            bool recordedUpshift;
            int learnedGear = 0;
            double learnedRatioValue = 0;
            string learnedCarName = null;

            lock (Settings.SyncRoot)
            {
                if (maxRpm > 0 && Math.Abs(carConfig.LastKnownMaxRpm - maxRpm) >= 1.0)
                {
                    carConfig.LastKnownMaxRpm = maxRpm;
                    _analyticsSavePending = true;
                }

                eval = _evaluator.Evaluate(snapshot, profile, carConfig, Settings);
                auxAlerts = _auxEvaluator.Evaluate(snapshot, Settings);
                _trackingPitService = _auxEvaluator.IsTrackingPitService;
                recordedUpshift = _upshiftAnalyzer.Update(snapshot, eval, profile, carConfig);

                if (Settings.AutoLearnGearRatios && eval.ParsedGear >= 1)
                {
                    if (_ratioLearner.Update(snapshot, eval.ParsedGear, carConfig))
                    {
                        learnedNewRatio = true;
                        learnedGear = eval.ParsedGear;
                        learnedRatioValue = carConfig.GearRatios[eval.ParsedGear];
                        learnedCarName = carConfig.CarName;
                    }
                }
            }

            if (learnedNewRatio)
            {
                _analyticsSavePending = true;
                SimHub.Logging.Current.Info(
                    $"[ToneAlerts] Auto-learned gear {learnedGear} ratio ({learnedRatioValue:F3}) for '{learnedCarName}'.");
                GearRatioAutoLearned?.Invoke(carId, learnedGear, learnedRatioValue);
                FlushPendingAnalyticsSaveAsync();
            }
            else if (recordedUpshift)
            {
                _analyticsSavePending = true;
                UpshiftStatsUpdated?.Invoke(carId);
            }

            if (_analyticsSavePending && snapshot.IsInPitStall && snapshot.SpeedKmh < 1.0)
            {
                FlushPendingAnalyticsSaveAsync();
            }

            if (eval.Alert != ShiftAlertType.None || auxAlerts != AuxiliaryAlertFlags.None)
            {
                if (eval.Alert == ShiftAlertType.Upshift)
                {
                    AudioEngine.PlayUpshift();
                }
                else if (eval.Alert == ShiftAlertType.Downshift)
                {
                    AudioEngine.PlayDownshift();
                }

                if (auxAlerts != AuxiliaryAlertFlags.None)
                {
                    if ((auxAlerts & AuxiliaryAlertFlags.PitLimiterActivated) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.PitLimiterActivated);
                    if ((auxAlerts & AuxiliaryAlertFlags.PitStopRelease) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.PitStopRelease);
                    if ((auxAlerts & AuxiliaryAlertFlags.AbsActive) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.AbsActive);
                    if ((auxAlerts & AuxiliaryAlertFlags.SectorFaster) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.SectorFaster);
                    if ((auxAlerts & AuxiliaryAlertFlags.SectorSlower) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.SectorSlower);
                    if ((auxAlerts & AuxiliaryAlertFlags.LapFaster) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.LapFaster);
                    if ((auxAlerts & AuxiliaryAlertFlags.LapSlower) != 0) AudioEngine.PlayAuxiliary(AuxiliaryAlertKind.LapSlower);
                }
            }

            int roundedRpm = snapshot.Rpms > 0 ? (int)(snapshot.Rpms + 0.5) : 0;
            _liveRoundedRpm = roundedRpm;

            string nextProfileName = profile?.CarName ?? "(No JSON profile - using telemetry MaxRpm)";
            LiveStatusSnapshot prev = _liveStatus;
            if (prev == null ||
                prev.UpshiftActive != eval.IsUpshiftActive ||
                prev.DownshiftActive != eval.IsDownshiftActive ||
                prev.UpshiftRpm != eval.UpshiftTriggerRpm ||
                prev.DownshiftRpm != eval.DownshiftTriggerRpm ||
                !string.Equals(prev.Gear, snapshot.Gear, StringComparison.Ordinal) ||
                !string.Equals(prev.CarId, carId, StringComparison.Ordinal) ||
                !string.Equals(prev.ProfileName, nextProfileName, StringComparison.Ordinal) ||
                !string.Equals(prev.GameName, gameName, StringComparison.Ordinal))
            {
                string nextLoadedCarName = profile?.CarName ?? carModel;
                _liveStatus = new LiveStatusSnapshot(
                    gameName,
                    carId,
                    nextProfileName,
                    nextLoadedCarName,
                    snapshot.Gear,
                    eval.UpshiftTriggerRpm,
                    eval.DownshiftTriggerRpm,
                    eval.IsUpshiftActive,
                    eval.IsDownshiftActive);
            }
        }

        private void ResetRuntimeStateOnDisconnect(bool clearPaceSession)
        {
            lock (Settings.SyncRoot)
            {
                _evaluator.Reset();
                if (clearPaceSession)
                {
                    _auxEvaluator.Reset();
                    _trackingPitService = false;
                    _lastNonEmptyCarId = null;
                    _lastNonEmptyGameName = null;
                }
                _ratioLearner.Reset();
                _upshiftAnalyzer.Reset();
            }

            _nextUpdateStopwatchTicks = 0;
            _nextPitRawPollTicks = 0;
            _outOfCockpitSinceTicks = 0;
            _isInCockpitOrPits = false;
            _cachedPitstopActive = false;
            _cachedPitServiceStatus = 0;
            _cachedPitRepairLeftSec = 0.0;
            _liveRoundedRpm = 0;
        }

        public void End(PluginManager pluginManager)
        {
            if (Settings != null)
            {
                Settings.PropertyChanged -= OnSettingsPropertyChanged;
                SubscribeAudioConfigEvents(subscribe: false);
            }

            try
            {
                _audioRebuildTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                _audioRebuildTimer?.Dispose();
                _audioRebuildTimer = null;
            }
            catch
            {
                // Ignore timer disposal races during shutdown
            }

            try
            {
                _shutdownCts?.Cancel();
            }
            catch
            {
                // Ignore cancellation exceptions during shutdown
            }

            SaveSettingsSafe();
            AudioEngine?.Dispose();
            Repository?.Dispose();
            _shutdownCts?.Dispose();
            _shutdownCts = null;
            SimHub.Logging.Current.Info("[ToneAlerts] Plugin stopped.");
        }

        public Control GetWPFSettingsControl(PluginManager pluginManager)
        {
            return new SettingsControl(this);
        }

        public void ApplySettings()
        {
            _audioRebuildTimer?.Change(Timeout.Infinite, Timeout.Infinite);

            Repository.UpdateConfiguration(
                Settings.GitHubRepoOwner,
                Settings.GitHubRepoName,
                Settings.GitHubBranch,
                Settings.LocalDataFolder);
            InvalidateActiveProfile();

            ConfigureAudioSafe(
                startPlayback: _isInCockpitOrPits && !ReferenceEquals(_liveStatus, LiveStatusSnapshot.Offline) && _inactiveGameName == null,
                forceEndpointCheck: true);
            SaveSettings();
        }

        public void ResetAudioDriver()
        {
            _desiredAudioWarm = false;
            try
            {
                _audioRebuildTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Shutting down
            }

            AudioEngine?.ResetAudioDriver();
            SimHub.Logging.Current.Info("[ToneAlerts] Audio driver reset.");
        }

        public void ResetGearRatioLearner()
        {
            lock (Settings.SyncRoot)
            {
                _ratioLearner.Reset();
            }
        }

        public void ResetUpshiftAnalyzer()
        {
            lock (Settings.SyncRoot)
            {
                _upshiftAnalyzer.Reset();
            }
        }

        public void InvalidateActiveProfile()
        {
            lock (_profileLock)
            {
                _activeContext = null;
            }
        }

        private void SubscribeAudioConfigEvents(bool subscribe)
        {
            if (Settings == null)
            {
                return;
            }

            AudioAlertConfig[] configs =
            {
                Settings.UpshiftAudio,
                Settings.DownshiftAudio,
                Settings.PitLimiterAudio,
                Settings.PitReleaseAudio,
                Settings.AbsAudio,
                Settings.SectorFasterAudio,
                Settings.SectorSlowerAudio,
                Settings.LapFasterAudio,
                Settings.LapSlowerAudio
            };

            for (int i = 0; i < configs.Length; i++)
            {
                if (configs[i] == null) continue;
                if (subscribe) configs[i].PropertyChanged += OnAudioAlertPropertyChanged;
                else configs[i].PropertyChanged -= OnAudioAlertPropertyChanged;
            }
        }

        private void OnSettingsPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) ||
                e.PropertyName == nameof(PluginSettings.AudioOutputDeviceId) ||
                e.PropertyName == nameof(PluginSettings.MasterVolume) ||
                e.PropertyName == nameof(PluginSettings.EnablePitLimiterAlert) ||
                e.PropertyName == nameof(PluginSettings.EnablePitReleaseAlert) ||
                e.PropertyName == nameof(PluginSettings.EnableAbsAlert) ||
                e.PropertyName == nameof(PluginSettings.EnableSectorFasterAlert) ||
                e.PropertyName == nameof(PluginSettings.EnableSectorSlowerAlert) ||
                e.PropertyName == nameof(PluginSettings.EnableLapFasterAlert) ||
                e.PropertyName == nameof(PluginSettings.EnableLapSlowerAlert))
            {
                ScheduleAudioRebuild();
            }
        }

        private void OnAudioAlertPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            ScheduleAudioRebuild();
        }

        private void ScheduleAudioRebuild()
        {
            _audioDirty = true;
            try
            {
                _audioRebuildTimer?.Change(AudioRebuildDebounceMs, Timeout.Infinite);
            }
            catch (ObjectDisposedException)
            {
                // Shutting down
            }
        }

        private void OnAudioRebuildTimerTick(object state)
        {
            if (!_audioDirty || ShutdownToken.IsCancellationRequested)
            {
                return;
            }

            ConfigureAudioSafe(startPlayback: false, forceEndpointCheck: false);
        }

        private static bool ReadRawBool(PluginManager pm, string propName)
        {
            try
            {
                object val = pm?.GetPropertyValue(propName);
                if (val is bool b) return b;
                if (val is int i) return i != 0;
                if (val is double d) return d != 0.0;
                if (val is float f) return f != 0f;
            }
            catch { }
            return false;
        }

        private static int ReadRawInt(PluginManager pm, string propName)
        {
            try
            {
                object val = pm?.GetPropertyValue(propName);
                if (val is int i) return i;
                if (val is long l) return (int)l;
                if (val is short s) return s;
                if (val is byte b) return b;
                if (val is double d) return (int)d;
                if (val is float f) return (int)f;
            }
            catch { }
            return 0;
        }

        private static double ReadRawDouble(PluginManager pm, string propName)
        {
            try
            {
                object val = pm?.GetPropertyValue(propName);
                if (val is double d) return d;
                if (val is float f) return f;
                if (val is int i) return i;
            }
            catch { }
            return 0.0;
        }

        /// <summary>
        /// Clones persisted settings under <see cref="PluginSettings.SyncRoot"/> in microseconds,
        /// then performs JSON serialization and disk write completely outside <see cref="PluginSettings.SyncRoot"/>
        /// so SimHub's 60Hz telemetry thread is never blocked by disk I/O.
        /// </summary>
        public void SaveSettings()
        {
            if (Settings == null)
            {
                return;
            }

            _analyticsSavePending = false;
            PluginSettings snapshot = Settings.CloneForPersistence();
            lock (_saveIoLock)
            {
                this.SaveCommonSettings(SettingsKey, snapshot);
            }
        }

        private void SaveSettingsSafe()
        {
            try
            {
                SaveSettings();
            }
            catch (Exception ex)
            {
                SimHub.Logging.Current.Warn($"[ToneAlerts] Failed to save settings: {ex.Message}");
            }
        }

        private void RequestAudioWarmStateAsync(bool warm)
        {
            _desiredAudioWarm = warm;
            if (AudioEngine == null || ShutdownToken.IsCancellationRequested)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _audioLifecycleInFlight, 1, 0) != 0)
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    while (!ShutdownToken.IsCancellationRequested)
                    {
                        bool targetWarm = _desiredAudioWarm;
                        if (targetWarm)
                        {
                            if (!AudioEngine.IsWarm)
                            {
                                if (_audioDirty)
                                {
                                    ConfigureAudioSafe(startPlayback: true, forceEndpointCheck: false);
                                }
                                else
                                {
                                    AudioEngine.EnsureWarm();
                                }
                            }
                        }
                        else if (AudioEngine.IsWarm)
                        {
                            AudioEngine.SuspendIdle();
                        }

                        if (_desiredAudioWarm == targetWarm)
                        {
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    SimHub.Logging.Current.Warn($"[ToneAlerts] Audio lifecycle update failed: {ex.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref _audioLifecycleInFlight, 0);
                }
            });
        }

        private void FlushPendingAnalyticsSaveAsync()
        {
            if (!_analyticsSavePending || ShutdownToken.IsCancellationRequested)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref _backgroundSaveInFlight, 1, 0) != 0)
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    while (_analyticsSavePending && !ShutdownToken.IsCancellationRequested)
                    {
                        SaveSettingsSafe();
                    }
                }
                finally
                {
                    Interlocked.Exchange(ref _backgroundSaveInFlight, 0);
                }

                if (_analyticsSavePending && !ShutdownToken.IsCancellationRequested)
                {
                    FlushPendingAnalyticsSaveAsync();
                }
            });
        }

        private void ConfigureAudioSafe(bool startPlayback, bool forceEndpointCheck)
        {
            try
            {
                _audioDirty = false;
                AudioEngine?.Configure(Settings, startPlayback, forceEndpointCheck);
            }
            catch (Exception ex)
            {
                SimHub.Logging.Current.Warn($"[ToneAlerts] Failed to initialize audio output: {ex.Message}");
            }
        }

        private ActiveCarContext LoadCarContextSlow(string gameName, string carId, string carModel)
        {
            lock (_profileLock)
            {
                ActiveCarContext existing = _activeContext;
                if (existing != null &&
                    string.Equals(existing.CarId, carId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(existing.GameName, gameName, StringComparison.OrdinalIgnoreCase))
                {
                    return existing;
                }
            }

            if (string.IsNullOrWhiteSpace(carId))
            {
                var emptyCtx = new ActiveCarContext(gameName, string.Empty, null, Settings.GetOrCreateCarConfig("default", carModel));
                lock (_profileLock)
                {
                    _activeContext = emptyCtx;
                }
                return emptyCtx;
            }

            bool switchedToDifferentCar =
                !string.Equals(_lastNonEmptyCarId, carId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(_lastNonEmptyGameName, gameName, StringComparison.OrdinalIgnoreCase);

            if (switchedToDifferentCar && _analyticsSavePending)
            {
                FlushPendingAnalyticsSaveAsync();
            }

            lock (Settings.SyncRoot)
            {
                _evaluator.Reset();
                _ratioLearner.Reset();
                _upshiftAnalyzer.Reset();

                // Preserve session-best sector/lap pace baselines across brief empty-CarId blips
                // (e.g. garage/replay UI transitions in the same car and session).
                if (switchedToDifferentCar)
                {
                    _auxEvaluator.Reset();
                    _trackingPitService = false;
                    _lastNonEmptyCarId = carId;
                    _lastNonEmptyGameName = gameName;
                }
            }

            if (Repository.TryLoadFromLocal(gameName, carId, out CarDataProfile localProfile))
            {
                CarShiftConfig cfg = Settings.GetOrCreateCarConfig(carId, localProfile.CarName ?? carModel);
                var loadedCtx = new ActiveCarContext(gameName, carId, localProfile, cfg);
                lock (_profileLock)
                {
                    _activeContext = loadedCtx;
                }

                SimHub.Logging.Current.Info($"[ToneAlerts] Loaded local car profile: {localProfile.CarName} ({carId})");
                ActiveCarProfileChanged?.Invoke(carId, localProfile);
                return loadedCtx;
            }

            CarShiftConfig initialCfg = Settings.GetOrCreateCarConfig(carId, carModel);
            var fallbackCtx = new ActiveCarContext(gameName, carId, null, initialCfg);
            lock (_profileLock)
            {
                _activeContext = fallbackCtx;
            }

            ActiveCarProfileChanged?.Invoke(carId, null);

            if (!Settings.AutoFetchMissingCarFromGitHub)
            {
                return fallbackCtx;
            }

            string fetchKey = $"{NameCleaner.Clean(gameName)}/{NameCleaner.Clean(carId)}";
            lock (_profileLock)
            {
                if (!_fetchesInFlight.Add(fetchKey))
                {
                    return fallbackCtx;
                }
            }

            CancellationToken token = ShutdownToken;
            Task.Run(async () =>
            {
                try
                {
                    CarDataProfile fetched = await Repository.FetchAndCacheCarAsync(gameName, carId, token).ConfigureAwait(false);
                    if (fetched != null)
                    {
                        CarShiftConfig cfg = Settings.GetOrCreateCarConfig(carId, fetched.CarName ?? carModel);
                        lock (_profileLock)
                        {
                            ActiveCarContext cur = _activeContext;
                            if (cur != null &&
                                string.Equals(cur.CarId, carId, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(cur.GameName, gameName, StringComparison.OrdinalIgnoreCase))
                            {
                                _activeContext = new ActiveCarContext(gameName, carId, fetched, cfg);
                            }
                        }

                        SimHub.Logging.Current.Info($"[ToneAlerts] Fetched car profile from GitHub: {fetched.CarName} ({carId})");
                        ActiveCarProfileChanged?.Invoke(carId, fetched);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Plugin shutting down
                }
                catch (Exception ex)
                {
                    SimHub.Logging.Current.Warn($"[ToneAlerts] Failed to fetch car profile '{carId}' from GitHub: {ex.Message}");
                }
                finally
                {
                    lock (_profileLock)
                    {
                        _fetchesInFlight.Remove(fetchKey);
                    }
                }
            });

            return fallbackCtx;
        }
    }

    public sealed class LiveStatusSnapshot
    {
        public static readonly LiveStatusSnapshot Offline = new LiveStatusSnapshot(
            "Offline", "-", "-", string.Empty, "-", 0, 0, false, false);

        public string GameName { get; }
        public string CarId { get; }
        public string ProfileName { get; }
        public string LoadedCarName { get; }
        public string Gear { get; }
        public double UpshiftRpm { get; }
        public double DownshiftRpm { get; }
        public bool UpshiftActive { get; }
        public bool DownshiftActive { get; }

        public LiveStatusSnapshot(
            string gameName,
            string carId,
            string profileName,
            string loadedCarName,
            string gear,
            double upshiftRpm,
            double downshiftRpm,
            bool upshiftActive,
            bool downshiftActive)
        {
            GameName = gameName;
            CarId = carId;
            ProfileName = profileName;
            LoadedCarName = loadedCarName;
            Gear = gear;
            UpshiftRpm = upshiftRpm;
            DownshiftRpm = downshiftRpm;
            UpshiftActive = upshiftActive;
            DownshiftActive = downshiftActive;
        }
    }
}
