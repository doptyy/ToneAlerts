using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using ToneAlerts.Core.Audio;
using Newtonsoft.Json;

namespace ToneAlerts.Core.Settings
{
    public enum ToneWaveform
    {
        Sine = 0,
        Square = 1,
        Triangle = 2,
        Sawtooth = 3
    }

    public sealed class AudioAlertConfig : INotifyPropertyChanged
    {
        public const int MinBeepCount = 1;
        public const int MaxBeepCount = 4;
        public const int MinBeepGapMs = 0;
        public const int MaxBeepGapMs = 500;
        public const int DefaultBeepGapMs = 30;

        private double _frequencyHz = 1200.0;
        private int _beepCount = 1;
        private int _beepGapMs = DefaultBeepGapMs;
        private double _beep2FrequencyHz;
        private double _beep3FrequencyHz;
        private double _beep4FrequencyHz;

        private int _durationMs = 90;
        private ToneWaveform _waveform = ToneWaveform.Sine;
        private int _attackMs = 5;
        private int _decayMs = 15;
        private float _sustainLevel = 0.85f;
        private int _releaseMs = 15;
        private bool _highPassEnabled;
        private double _highPassHz = 80.0;
        private bool _lowPassEnabled;
        private double _lowPassHz = 8000.0;
        private float _volume = 0.8f;
        private string _wavFilePath = string.Empty;

        public double FrequencyHz
        {
            get => _frequencyHz;
            set
            {
                double clamped = PitchParser.ClampFrequency(value);
                if (Math.Abs(_frequencyHz - clamped) > 1e-9)
                {
                    _frequencyHz = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Beep1PitchText));
                    if (_beep2FrequencyHz <= 0.0) OnPropertyChanged(nameof(Beep2PitchText));
                    if (_beep3FrequencyHz <= 0.0) OnPropertyChanged(nameof(Beep3PitchText));
                    if (_beep4FrequencyHz <= 0.0) OnPropertyChanged(nameof(Beep4PitchText));
                }
            }
        }

        public int BeepCount
        {
            get => _beepCount;
            set
            {
                int clamped = Math.Max(MinBeepCount, Math.Min(MaxBeepCount, value));
                if (_beepCount != clamped)
                {
                    _beepCount = clamped;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasMultipleBeeps));
                    OnPropertyChanged(nameof(ShowBeep2));
                    OnPropertyChanged(nameof(ShowBeep3));
                    OnPropertyChanged(nameof(ShowBeep4));
                }
            }
        }

        /// <summary>
        /// Updates BeepCount from interactive UI selection, seeding any newly revealed
        /// uninitialized beep slots from the preceding beep's pitch so each slot can
        /// subsequently be edited independently.
        /// </summary>
        public void SetBeepCountInteractive(int count)
        {
            int clamped = Math.Max(MinBeepCount, Math.Min(MaxBeepCount, count));
            if (clamped >= 2 && _beep2FrequencyHz <= 0.0)
            {
                Beep2FrequencyHz = GetBeepFrequency(0);
            }
            if (clamped >= 3 && _beep3FrequencyHz <= 0.0)
            {
                Beep3FrequencyHz = GetBeepFrequency(1);
            }
            if (clamped >= 4 && _beep4FrequencyHz <= 0.0)
            {
                Beep4FrequencyHz = GetBeepFrequency(2);
            }

            BeepCount = clamped;
        }

        public int BeepGapMs
        {
            get => _beepGapMs;
            set
            {
                int clamped = Math.Max(MinBeepGapMs, Math.Min(MaxBeepGapMs, value));
                if (_beepGapMs != clamped)
                {
                    _beepGapMs = clamped;
                    OnPropertyChanged();
                }
            }
        }

        public double Beep2FrequencyHz
        {
            get => _beep2FrequencyHz;
            set
            {
                double normalized = value > 0.0 ? PitchParser.ClampFrequency(value) : 0.0;
                if (Math.Abs(_beep2FrequencyHz - normalized) > 1e-9)
                {
                    _beep2FrequencyHz = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Beep2PitchText));
                }
            }
        }

        public double Beep3FrequencyHz
        {
            get => _beep3FrequencyHz;
            set
            {
                double normalized = value > 0.0 ? PitchParser.ClampFrequency(value) : 0.0;
                if (Math.Abs(_beep3FrequencyHz - normalized) > 1e-9)
                {
                    _beep3FrequencyHz = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Beep3PitchText));
                }
            }
        }

        public double Beep4FrequencyHz
        {
            get => _beep4FrequencyHz;
            set
            {
                double normalized = value > 0.0 ? PitchParser.ClampFrequency(value) : 0.0;
                if (Math.Abs(_beep4FrequencyHz - normalized) > 1e-9)
                {
                    _beep4FrequencyHz = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(Beep4PitchText));
                }
            }
        }

        public bool ShouldSerializeBeep2FrequencyHz() => _beep2FrequencyHz > 0.0;
        public bool ShouldSerializeBeep3FrequencyHz() => _beep3FrequencyHz > 0.0;
        public bool ShouldSerializeBeep4FrequencyHz() => _beep4FrequencyHz > 0.0;

        [JsonIgnore]
        public bool HasMultipleBeeps => _beepCount > 1;

        [JsonIgnore]
        public bool ShowBeep2 => _beepCount >= 2;

        [JsonIgnore]
        public bool ShowBeep3 => _beepCount >= 3;

        [JsonIgnore]
        public bool ShowBeep4 => _beepCount >= 4;

        [JsonIgnore]
        public string Beep1PitchText
        {
            get => PitchParser.Format(GetBeepFrequency(0));
            set
            {
                if (PitchParser.TryParse(value, GetBeepFrequency(0), out double parsed))
                {
                    FrequencyHz = parsed;
                }
            }
        }

        [JsonIgnore]
        public string Beep2PitchText
        {
            get => PitchParser.Format(GetBeepFrequency(1));
            set
            {
                if (PitchParser.TryParse(value, GetBeepFrequency(1), out double parsed))
                {
                    Beep2FrequencyHz = parsed;
                }
            }
        }

        [JsonIgnore]
        public string Beep3PitchText
        {
            get => PitchParser.Format(GetBeepFrequency(2));
            set
            {
                if (PitchParser.TryParse(value, GetBeepFrequency(2), out double parsed))
                {
                    Beep3FrequencyHz = parsed;
                }
            }
        }

        [JsonIgnore]
        public string Beep4PitchText
        {
            get => PitchParser.Format(GetBeepFrequency(3));
            set
            {
                if (PitchParser.TryParse(value, GetBeepFrequency(3), out double parsed))
                {
                    Beep4FrequencyHz = parsed;
                }
            }
        }

        public double GetBeepFrequency(int index)
        {
            switch (index)
            {
                case 0:
                    return PitchParser.ClampFrequency(_frequencyHz);
                case 1:
                    return _beep2FrequencyHz > 0.0 ? PitchParser.ClampFrequency(_beep2FrequencyHz) : GetBeepFrequency(0);
                case 2:
                    return _beep3FrequencyHz > 0.0 ? PitchParser.ClampFrequency(_beep3FrequencyHz) : GetBeepFrequency(1);
                case 3:
                    return _beep4FrequencyHz > 0.0 ? PitchParser.ClampFrequency(_beep4FrequencyHz) : GetBeepFrequency(2);
                default:
                    return PitchParser.ClampFrequency(_frequencyHz);
            }
        }

        public double[] GetActiveFrequencies()
        {
            int count = Math.Max(MinBeepCount, Math.Min(MaxBeepCount, _beepCount));
            var result = new double[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = GetBeepFrequency(i);
            }
            return result;
        }

        public int DurationMs
        {
            get => _durationMs;
            set { if (_durationMs != value) { _durationMs = value; OnPropertyChanged(); } }
        }

        public ToneWaveform Waveform
        {
            get => _waveform;
            set { if (_waveform != value) { _waveform = value; OnPropertyChanged(); } }
        }

        public int AttackMs
        {
            get => _attackMs;
            set { if (_attackMs != value) { _attackMs = value; OnPropertyChanged(); } }
        }

        public int DecayMs
        {
            get => _decayMs;
            set { if (_decayMs != value) { _decayMs = value; OnPropertyChanged(); } }
        }

        public float SustainLevel
        {
            get => _sustainLevel;
            set { if (_sustainLevel != value) { _sustainLevel = value; OnPropertyChanged(); } }
        }

        public int ReleaseMs
        {
            get => _releaseMs;
            set { if (_releaseMs != value) { _releaseMs = value; OnPropertyChanged(); } }
        }

        public bool HighPassEnabled
        {
            get => _highPassEnabled;
            set { if (_highPassEnabled != value) { _highPassEnabled = value; OnPropertyChanged(); } }
        }

        public double HighPassHz
        {
            get => _highPassHz;
            set { if (_highPassHz != value) { _highPassHz = value; OnPropertyChanged(); } }
        }

        public bool LowPassEnabled
        {
            get => _lowPassEnabled;
            set { if (_lowPassEnabled != value) { _lowPassEnabled = value; OnPropertyChanged(); } }
        }

        public double LowPassHz
        {
            get => _lowPassHz;
            set { if (_lowPassHz != value) { _lowPassHz = value; OnPropertyChanged(); } }
        }

        public float Volume
        {
            get => _volume;
            set { if (_volume != value) { _volume = value; OnPropertyChanged(); } }
        }

        public string WavFilePath
        {
            get => _wavFilePath;
            set
            {
                string normalized = value ?? string.Empty;
                if (_wavFilePath != normalized)
                {
                    _wavFilePath = normalized;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasCustomWav));
                }
            }
        }

        [JsonIgnore]
        public bool HasCustomWav => !string.IsNullOrWhiteSpace(_wavFilePath);

        [JsonIgnore]
        public int DefaultDurationMs { get; set; } = 90;

        public bool ValueEquals(AudioAlertConfig other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (other == null) return false;

            return _beepCount == other._beepCount &&
                   _beepGapMs == other._beepGapMs &&
                   Math.Abs(_frequencyHz - other._frequencyHz) <= 1e-9 &&
                   Math.Abs(_beep2FrequencyHz - other._beep2FrequencyHz) <= 1e-9 &&
                   Math.Abs(_beep3FrequencyHz - other._beep3FrequencyHz) <= 1e-9 &&
                   Math.Abs(_beep4FrequencyHz - other._beep4FrequencyHz) <= 1e-9 &&
                   _durationMs == other._durationMs &&
                   _waveform == other._waveform &&
                   _attackMs == other._attackMs &&
                   _decayMs == other._decayMs &&
                   Math.Abs(_sustainLevel - other._sustainLevel) <= 1e-6f &&
                   _releaseMs == other._releaseMs &&
                   _highPassEnabled == other._highPassEnabled &&
                   Math.Abs(_highPassHz - other._highPassHz) <= 1e-6 &&
                   _lowPassEnabled == other._lowPassEnabled &&
                   Math.Abs(_lowPassHz - other._lowPassHz) <= 1e-6 &&
                   Math.Abs(_volume - other._volume) <= 1e-6f &&
                   string.Equals(_wavFilePath ?? string.Empty, other._wavFilePath ?? string.Empty, StringComparison.Ordinal);
        }

        public AudioAlertConfig Clone()
        {
            return new AudioAlertConfig
            {
                _frequencyHz = _frequencyHz,
                _beepCount = _beepCount,
                _beepGapMs = _beepGapMs,
                _beep2FrequencyHz = _beep2FrequencyHz,
                _beep3FrequencyHz = _beep3FrequencyHz,
                _beep4FrequencyHz = _beep4FrequencyHz,
                _durationMs = _durationMs,
                _waveform = _waveform,
                _attackMs = _attackMs,
                _decayMs = _decayMs,
                _sustainLevel = _sustainLevel,
                _releaseMs = _releaseMs,
                _highPassEnabled = _highPassEnabled,
                _highPassHz = _highPassHz,
                _lowPassEnabled = _lowPassEnabled,
                _lowPassHz = _lowPassHz,
                _volume = _volume,
                _wavFilePath = _wavFilePath,
                DefaultDurationMs = DefaultDurationMs
            };
        }

        /// <summary>
        /// Copies all persisted sound parameters from <paramref name="source"/> in-place
        /// so existing INotifyPropertyChanged listeners and WPF bindings remain wired and update live.
        /// </summary>
        public void CopyFrom(AudioAlertConfig source)
        {
            if (source == null)
            {
                return;
            }

            FrequencyHz = source._frequencyHz;
            Beep2FrequencyHz = source._beep2FrequencyHz;
            Beep3FrequencyHz = source._beep3FrequencyHz;
            Beep4FrequencyHz = source._beep4FrequencyHz;
            BeepCount = source._beepCount;
            BeepGapMs = source._beepGapMs;
            DurationMs = Math.Max(15, Math.Min(2000, source._durationMs));
            Waveform = source._waveform;
            AttackMs = Math.Max(0, Math.Min(2000, source._attackMs));
            DecayMs = Math.Max(0, Math.Min(2000, source._decayMs));
            SustainLevel = Clamp01(source._sustainLevel, 0.85f);
            ReleaseMs = Math.Max(0, Math.Min(2000, source._releaseMs));
            HighPassEnabled = source._highPassEnabled;
            HighPassHz = ClampFinite(source._highPassHz, 20.0, 12000.0, 80.0);
            LowPassEnabled = source._lowPassEnabled;
            LowPassHz = ClampFinite(source._lowPassHz, 100.0, 16000.0, 8000.0);
            Volume = Clamp01(source._volume, 0.8f);
            WavFilePath = source._wavFilePath ?? string.Empty;
        }

        private static float Clamp01(float value, float fallback)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return fallback;
            if (value < 0f) return 0f;
            if (value > 1f) return 1f;
            return value;
        }

        private static double ClampFinite(double value, double min, double max, double fallback)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        public event PropertyChangedEventHandler PropertyChanged;

        private void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
