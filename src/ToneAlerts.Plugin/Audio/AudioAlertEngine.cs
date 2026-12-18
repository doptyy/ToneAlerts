using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using ToneAlerts.Core.Audio;
using ToneAlerts.Core.Settings;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ToneAlerts.Plugin.Audio
{
    public sealed class AudioDeviceInfo
    {
        public string Id { get; set; }
        public string Name { get; set; }

        public override string ToString() => Name;
    }

    /// <summary>
    /// Low-latency WASAPI audio engine backed by a lock-free, zero-allocation fixed-voice mixer.
    /// Keeps the selected output device warm while in-cockpit for sub-20ms alert playback without
    /// locking or allocating on SimHub's 60Hz DataUpdate thread or the WASAPI render callback.
    /// </summary>
    public sealed class AudioAlertEngine : IDisposable
    {
        private const int UpshiftSlot = 0;
        private const int DownshiftSlot = 1;
        private const int AuxBaseSlot = 2;
        private const int AuxiliaryAlertCount = 7;
        private const int PreviewSlot = AuxBaseSlot + AuxiliaryAlertCount; // 9
        private const int TotalVoiceSlots = PreviewSlot + 1;               // 10

        private readonly object _syncRoot = new object();
        private MMDevice _activeDevice;
        private WasapiOut _outputDevice;
        private volatile FixedVoiceMixerSampleProvider _mixer;
        private WaveFormat _mixerFormat;
        private string _activeDeviceId;
        private string _activeResolvedEndpointId;

        private CachedSound _upshiftSound;
        private CachedSound _downshiftSound;
        private readonly CachedSound[] _auxiliarySounds = new CachedSound[AuxiliaryAlertCount];

        // Configured state
        private string _configuredDeviceId = string.Empty;
        private float _configuredMasterVolume = 0.85f;
        private AudioAlertConfig _configuredUpshift;
        private AudioAlertConfig _configuredDownshift;
        private readonly AudioAlertConfig[] _configuredAuxiliary = new AudioAlertConfig[AuxiliaryAlertCount];
        private readonly bool[] _configuredAuxiliaryEnabled = new bool[AuxiliaryAlertCount];
        private bool _hasConfiguration;

        // Last built snapshot for granular single-slot rebuilds
        private WaveFormat _builtFormat;
        private float _builtMasterVolume = -1f;
        private AudioAlertConfig _builtUpshift;
        private bool _upshiftBuiltValid;
        private AudioAlertConfig _builtDownshift;
        private bool _downshiftBuiltValid;
        private readonly AudioAlertConfig[] _builtAuxiliary = new AudioAlertConfig[AuxiliaryAlertCount];
        private readonly bool[] _builtAuxiliaryEnabled = new bool[AuxiliaryAlertCount];
        private readonly bool[] _auxiliaryBuiltValid = new bool[AuxiliaryAlertCount];

        private DateTime _lastRecoveryAttemptUtc = DateTime.MinValue;
        private volatile bool _isWarm;
        private volatile bool _deviceFaulted;
        private volatile bool _isDisposed;

        public bool IsWarm => _isWarm && !_deviceFaulted;

        public static List<AudioDeviceInfo> EnumerateOutputDevices()
        {
            var devices = new List<AudioDeviceInfo>
            {
                new AudioDeviceInfo { Id = string.Empty, Name = "System Default Output Device" }
            };

            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    foreach (MMDevice dev in enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
                    {
                        using (dev)
                        {
                            devices.Add(new AudioDeviceInfo
                            {
                                Id = dev.ID,
                                Name = dev.FriendlyName
                            });
                        }
                    }
                }
            }
            catch
            {
                // Return default entry if WASAPI enumeration is unavailable
            }

            return devices;
        }

        public void Configure(PluginSettings settings, bool startPlayback = false, bool forceEndpointCheck = false)
        {
            if (settings == null)
            {
                return;
            }

            string deviceId;
            float masterVolume;
            AudioAlertConfig upshift;
            AudioAlertConfig downshift;
            var auxConfigs = new AudioAlertConfig[AuxiliaryAlertCount];
            var auxEnabled = new bool[AuxiliaryAlertCount];

            lock (settings.SyncRoot)
            {
                deviceId = settings.AudioOutputDeviceId ?? string.Empty;
                masterVolume = settings.MasterVolume;
                upshift = CloneAudioConfig(settings.UpshiftAudio);
                downshift = CloneAudioConfig(settings.DownshiftAudio);
                for (int i = 0; i < AuxiliaryAlertCount; i++)
                {
                    var kind = (AuxiliaryAlertKind)i;
                    auxEnabled[i] = settings.IsAuxiliaryAlertEnabled(kind);
                    auxConfigs[i] = CloneAudioConfig(settings.GetAuxiliaryAudio(kind));
                }
            }

            lock (_syncRoot)
            {
                if (_isDisposed)
                {
                    return;
                }

                bool deviceIdChanged = !string.Equals(_configuredDeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
                _configuredDeviceId = deviceId;
                _configuredMasterVolume = masterVolume;
                _configuredUpshift = upshift;
                _configuredDownshift = downshift;
                for (int i = 0; i < AuxiliaryAlertCount; i++)
                {
                    _configuredAuxiliaryEnabled[i] = auxEnabled[i];
                    _configuredAuxiliary[i] = auxConfigs[i];
                }
                _hasConfiguration = true;

                if (startPlayback || (_outputDevice != null && !_deviceFaulted))
                {
                    EnsureOutputInitialized(_configuredDeviceId, forceEndpointCheck || deviceIdChanged);
                    RebuildConfiguredSoundsInternal(forceRebuildAll: false);
                }
            }
        }

        public void EnsureWarm()
        {
            if (IsWarm || _isDisposed)
            {
                return;
            }

            lock (_syncRoot)
            {
                if (IsWarm || _isDisposed || !_hasConfiguration)
                {
                    return;
                }

                if ((_outputDevice == null || _deviceFaulted) &&
                    (DateTime.UtcNow - _lastRecoveryAttemptUtc).TotalSeconds < 2.0)
                {
                    return;
                }

                _lastRecoveryAttemptUtc = DateTime.UtcNow;
                EnsureOutputInitialized(_configuredDeviceId, forceEndpointCheck: true);
                RebuildConfiguredSoundsInternal(forceRebuildAll: false);
            }
        }

        public void SuspendIdle()
        {
            if (!_isWarm && _outputDevice == null)
            {
                return;
            }

            lock (_syncRoot)
            {
                DisposeOutputInternal();
            }
        }

        public void PlayUpshift() => PlaySlot(UpshiftSlot);

        public void PlayDownshift() => PlaySlot(DownshiftSlot);

        public void PlayAuxiliary(AuxiliaryAlertKind kind)
        {
            int idx = (int)kind;
            if (idx < 0 || idx >= AuxiliaryAlertCount)
            {
                return;
            }

            PlaySlot(AuxBaseSlot + idx);
        }

        private void PlaySlot(int slot)
        {
            if (_isDisposed)
            {
                return;
            }

            // Lock-free zero-allocation fast path when WASAPI is warm
            if (_isWarm && !_deviceFaulted)
            {
                FixedVoiceMixerSampleProvider activeMixer = _mixer;
                if (activeMixer != null)
                {
                    activeMixer.TryTrigger(slot);
                    return;
                }
            }

            PlaySlotSlow(slot);
        }

        private void PlaySlotSlow(int slot)
        {
            lock (_syncRoot)
            {
                if (_isDisposed)
                {
                    return;
                }

                if (_mixer == null || _outputDevice == null || _deviceFaulted)
                {
                    if (!_hasConfiguration || (DateTime.UtcNow - _lastRecoveryAttemptUtc).TotalSeconds < 2.0)
                    {
                        return;
                    }

                    _lastRecoveryAttemptUtc = DateTime.UtcNow;
                    EnsureOutputInitialized(_configuredDeviceId, forceEndpointCheck: true);
                    RebuildConfiguredSoundsInternal(forceRebuildAll: false);

                    if (_mixer == null || _outputDevice == null)
                    {
                        return;
                    }
                }

                try
                {
                    if (_outputDevice.PlaybackState != PlaybackState.Playing)
                    {
                        _outputDevice.Play();
                    }

                    _mixer.TryTrigger(slot);
                }
                catch
                {
                    DisposeOutputInternal();
                }
            }
        }

        public void TestAlert(AudioAlertConfig config, float masterVolume, string deviceId)
        {
            lock (_syncRoot)
            {
                if (_isDisposed)
                {
                    return;
                }

                EnsureOutputInitialized(deviceId, forceEndpointCheck: true);
                if (_mixer == null || _mixerFormat == null || _outputDevice == null)
                {
                    return;
                }

                // If EnsureOutputInitialized opened or switched devices, _builtFormat was cleared
                // in DisposeOutputInternal(), so rebuild all live alert slots on the new mixer.
                if (_hasConfiguration && (_builtFormat == null || !Equals(_builtFormat, _mixerFormat)))
                {
                    RebuildConfiguredSoundsInternal(forceRebuildAll: true);
                }

                AudioAlertConfig snapshot = CloneAudioConfig(config);
                CachedSound sound = BuildCachedSound(snapshot, masterVolume, _mixerFormat);
                if (sound != null)
                {
                    try
                    {
                        if (_outputDevice.PlaybackState != PlaybackState.Playing)
                        {
                            _outputDevice.Play();
                        }

                        _mixer.SetSlotSound(PreviewSlot, sound);
                        _mixer.TryTrigger(PreviewSlot);
                    }
                    catch
                    {
                        DisposeOutputInternal();
                    }
                }

                // Only report live engine warm when active endpoint matches configured live endpoint
                _isWarm = _outputDevice != null &&
                          !_deviceFaulted &&
                          _hasConfiguration &&
                          string.Equals(_activeDeviceId, _configuredDeviceId, StringComparison.OrdinalIgnoreCase);
            }
        }

        private void RebuildConfiguredSoundsInternal(bool forceRebuildAll)
        {
            FixedVoiceMixerSampleProvider mixer = _mixer;
            WaveFormat format = _mixerFormat;
            if (mixer == null || format == null)
            {
                ClearBuiltSoundsInternal();
                return;
            }

            bool rebuildAll = forceRebuildAll ||
                              _builtFormat == null ||
                              !Equals(_builtFormat, format) ||
                              Math.Abs(_builtMasterVolume - _configuredMasterVolume) > 1e-6f;

            if (rebuildAll || !_upshiftBuiltValid || !ConfigsEqual(_configuredUpshift, _builtUpshift))
            {
                _upshiftSound = BuildCachedSound(_configuredUpshift, _configuredMasterVolume, format);
                mixer.SetSlotSound(UpshiftSlot, _upshiftSound);
                _builtUpshift = CloneAudioConfig(_configuredUpshift);
                _upshiftBuiltValid = true;
            }

            if (rebuildAll || !_downshiftBuiltValid || !ConfigsEqual(_configuredDownshift, _builtDownshift))
            {
                _downshiftSound = BuildCachedSound(_configuredDownshift, _configuredMasterVolume, format);
                mixer.SetSlotSound(DownshiftSlot, _downshiftSound);
                _builtDownshift = CloneAudioConfig(_configuredDownshift);
                _downshiftBuiltValid = true;
            }

            for (int i = 0; i < AuxiliaryAlertCount; i++)
            {
                bool enabled = _configuredAuxiliaryEnabled[i];
                AudioAlertConfig cfg = _configuredAuxiliary[i];
                if (rebuildAll ||
                    !_auxiliaryBuiltValid[i] ||
                    _builtAuxiliaryEnabled[i] != enabled ||
                    (enabled && !ConfigsEqual(cfg, _builtAuxiliary[i])))
                {
                    _auxiliarySounds[i] = enabled
                        ? BuildCachedSound(cfg, _configuredMasterVolume, format)
                        : null;
                    mixer.SetSlotSound(AuxBaseSlot + i, _auxiliarySounds[i]);
                    _builtAuxiliaryEnabled[i] = enabled;
                    _builtAuxiliary[i] = enabled ? CloneAudioConfig(cfg) : null;
                    _auxiliaryBuiltValid[i] = true;
                }
            }

            _builtFormat = format;
            _builtMasterVolume = _configuredMasterVolume;
        }

        private static bool ConfigsEqual(AudioAlertConfig a, AudioAlertConfig b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.ValueEquals(b);
        }

        private static AudioAlertConfig CloneAudioConfig(AudioAlertConfig source) => source?.Clone();

        private void EnsureOutputInitialized(string requestedDeviceId, bool forceEndpointCheck)
        {
            string normalizedId = requestedDeviceId ?? string.Empty;

            // Fast path: skip COM MMDeviceEnumerator calls when already running on the requested device
            if (!forceEndpointCheck &&
                _outputDevice != null &&
                !_deviceFaulted &&
                _mixer != null &&
                string.Equals(_activeDeviceId, normalizedId, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            MMDevice targetDevice = null;

            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    if (!string.IsNullOrWhiteSpace(normalizedId))
                    {
                        try
                        {
                            targetDevice = enumerator.GetDevice(normalizedId);
                            if (targetDevice.State != DeviceState.Active)
                            {
                                targetDevice.Dispose();
                                targetDevice = null;
                            }
                        }
                        catch
                        {
                            targetDevice?.Dispose();
                            targetDevice = null;
                        }
                    }

                    if (targetDevice == null)
                    {
                        targetDevice = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                    }
                }

                if (targetDevice == null)
                {
                    DisposeOutputInternal();
                    return;
                }

                string resolvedId = targetDevice.ID ?? string.Empty;
                if (_outputDevice != null &&
                    !_deviceFaulted &&
                    _mixer != null &&
                    string.Equals(_activeDeviceId, normalizedId, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(_activeResolvedEndpointId, resolvedId, StringComparison.OrdinalIgnoreCase))
                {
                    targetDevice.Dispose();
                    return;
                }

                DisposeOutputInternal();

                WaveFormat mix = targetDevice.AudioClient.MixFormat;
                _mixerFormat = WaveFormat.CreateIeeeFloatWaveFormat(mix.SampleRate, mix.Channels);
                var voiceMixer = new FixedVoiceMixerSampleProvider(_mixerFormat, TotalVoiceSlots);
                _mixer = voiceMixer;

                _activeDevice = targetDevice;
                targetDevice = null; // ownership transferred to _activeDevice

                var wasapi = new WasapiOut(_activeDevice, AudioClientShareMode.Shared, true, 40);
                wasapi.PlaybackStopped += OnOutputPlaybackStopped;
                wasapi.Init(voiceMixer);
                wasapi.Play();

                _outputDevice = wasapi;
                _activeDeviceId = normalizedId;
                _activeResolvedEndpointId = resolvedId;
                _deviceFaulted = false;
                _isWarm = true;
            }
            catch
            {
                targetDevice?.Dispose();
                DisposeOutputInternal();
            }
        }

        private void OnOutputPlaybackStopped(object sender, StoppedEventArgs e)
        {
            if (e.Exception != null && ReferenceEquals(sender, _outputDevice))
            {
                // Device disconnected or invalidated by Windows Audio Engine; flag for recovery
                _deviceFaulted = true;
                _isWarm = false;
            }
        }

        private static CachedSound BuildCachedSound(AudioAlertConfig config, float masterVolume, WaveFormat targetFormat)
        {
            if (config == null || targetFormat == null)
            {
                return null;
            }

            float gain = Clamp01(masterVolume) * Clamp01(config.Volume);
            if (gain <= 0.0001f)
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(config.WavFilePath) &&
                File.Exists(config.WavFilePath))
            {
                try
                {
                    return LoadWavAsCachedSound(config.WavFilePath, gain, targetFormat);
                }
                catch
                {
                    // Fallback to synthesized tone if WAV cannot be decoded
                }
            }

            float[] mono = ToneGenerator.GenerateSequenceMonoPcm(
                config.GetActiveFrequencies(),
                config.DurationMs,
                config.BeepGapMs,
                config.Waveform,
                targetFormat.SampleRate,
                config.AttackMs,
                config.DecayMs,
                config.SustainLevel,
                config.ReleaseMs,
                config.HighPassEnabled,
                config.HighPassHz,
                config.LowPassEnabled,
                config.LowPassHz);

            float[] multiChannel = ExpandMonoToChannels(mono, targetFormat.Channels, gain);
            return new CachedSound(multiChannel, targetFormat);
        }

        private static CachedSound LoadWavAsCachedSound(string filePath, float gain, WaveFormat targetFormat)
        {
            using (var reader = new WaveFileReader(filePath))
            {
                ISampleProvider provider = reader.ToSampleProvider();

                if (provider.WaveFormat.SampleRate != targetFormat.SampleRate)
                {
                    provider = new WdlResamplingSampleProvider(provider, targetFormat.SampleRate);
                }

                provider = AdaptChannels(provider, targetFormat.Channels);
                provider = new VolumeSampleProvider(provider) { Volume = gain };

                int frameSize = targetFormat.SampleRate * targetFormat.Channels;
                int maxSamples = frameSize * 5;
                var buffer = new float[Math.Min(maxSamples, Math.Max(4096, frameSize))];
                var readChunk = new float[Math.Min(16384, frameSize)];
                int totalRead = 0;
                int samplesRead;

                while (totalRead < maxSamples &&
                       (samplesRead = provider.Read(readChunk, 0, Math.Min(readChunk.Length, maxSamples - totalRead))) > 0)
                {
                    if (totalRead + samplesRead > buffer.Length)
                    {
                        int nextCap = Math.Min(maxSamples, Math.Max(buffer.Length * 2, totalRead + samplesRead));
                        var grown = new float[nextCap];
                        Array.Copy(buffer, 0, grown, 0, totalRead);
                        buffer = grown;
                    }

                    Array.Copy(readChunk, 0, buffer, totalRead, samplesRead);
                    totalRead += samplesRead;
                }

                if (totalRead != buffer.Length)
                {
                    var trimmed = new float[totalRead];
                    Array.Copy(buffer, 0, trimmed, 0, totalRead);
                    buffer = trimmed;
                }

                return new CachedSound(buffer, targetFormat);
            }
        }

        private static ISampleProvider AdaptChannels(ISampleProvider source, int targetChannels)
        {
            int srcChannels = source.WaveFormat.Channels;
            if (srcChannels == targetChannels)
            {
                return source;
            }

            if (srcChannels == 1 && targetChannels == 2)
            {
                return new MonoToStereoSampleProvider(source);
            }

            if (srcChannels == 2 && targetChannels == 1)
            {
                return new StereoToMonoSampleProvider(source);
            }

            return new ChannelMappingSampleProvider(source, targetChannels);
        }

        private static float[] ExpandMonoToChannels(float[] mono, int channels, float gain)
        {
            if (channels <= 1)
            {
                for (int i = 0; i < mono.Length; i++)
                {
                    mono[i] *= gain;
                }
                return mono;
            }

            var output = new float[mono.Length * channels];
            int activeChannels = Math.Min(channels, 2); // Route beep to Front-Left / Front-Right on surround devices

            for (int i = 0; i < mono.Length; i++)
            {
                float sample = mono[i] * gain;
                int frameOffset = i * channels;
                for (int ch = 0; ch < activeChannels; ch++)
                {
                    output[frameOffset + ch] = sample;
                }
            }

            return output;
        }

        private static float Clamp01(float value)
        {
            if (float.IsNaN(value) || value < 0f) return 0f;
            if (float.IsPositiveInfinity(value) || value > 1f) return 1f;
            return value;
        }

        private void ClearBuiltSoundsInternal()
        {
            _upshiftSound = null;
            _downshiftSound = null;
            Array.Clear(_auxiliarySounds, 0, _auxiliarySounds.Length);
            _builtFormat = null;
            _builtMasterVolume = -1f;
            _builtUpshift = null;
            _upshiftBuiltValid = false;
            _builtDownshift = null;
            _downshiftBuiltValid = false;
            Array.Clear(_builtAuxiliary, 0, _builtAuxiliary.Length);
            Array.Clear(_builtAuxiliaryEnabled, 0, _builtAuxiliaryEnabled.Length);
            Array.Clear(_auxiliaryBuiltValid, 0, _auxiliaryBuiltValid.Length);
        }

        private void DisposeOutputInternal()
        {
            WasapiOut oldOutput = _outputDevice;
            MMDevice oldDevice = _activeDevice;

            _isWarm = false;
            _deviceFaulted = false;
            _mixer = null;
            _mixerFormat = null;
            _outputDevice = null;
            _activeDevice = null;
            _activeDeviceId = null;
            _activeResolvedEndpointId = null;
            ClearBuiltSoundsInternal();

            if (oldOutput != null)
            {
                oldOutput.PlaybackStopped -= OnOutputPlaybackStopped;
                try
                {
                    oldOutput.Stop();
                    oldOutput.Dispose();
                }
                catch
                {
                    // Ignore disposal exceptions on device removal
                }
            }

            if (oldDevice != null)
            {
                try
                {
                    oldDevice.Dispose();
                }
                catch
                {
                    // Ignore device disposal exceptions
                }
            }
        }

        public void Dispose()
        {
            lock (_syncRoot)
            {
                _isDisposed = true;
                DisposeOutputInternal();
            }
        }

        private sealed class CachedSound
        {
            public float[] AudioData { get; }
            public WaveFormat WaveFormat { get; }

            public CachedSound(float[] audioData, WaveFormat waveFormat)
            {
                AudioData = audioData;
                WaveFormat = waveFormat;
            }
        }

        /// <summary>
        /// Pre-allocated, lock-free fixed-slot voice mixer.
        /// Each alert slot is monophonic with a 32-frame (~0.7ms) anti-click retrigger decay
        /// (preventing stacking/clipping during rapid repeats), while distinct alert slots
        /// mix polyphonically with soft [-1, 1] output limiting.
        /// </summary>
        private sealed class FixedVoiceMixerSampleProvider : ISampleProvider
        {
            private const int DeclickFrames = 32;

            private sealed class VoiceSlot
            {
                // Shared atomic fields written by producer threads
                public CachedSound AssignedSound;
                public int TriggerSeq;

                // Render-thread-only fields (touched exclusively inside Read)
                public int PlayingSeq;
                public CachedSound PlayingSound;
                public int Position;
                public float DeclickL;
                public float DeclickR;
                public int DeclickFramesLeft;
            }

            private readonly VoiceSlot[] _voices;
            private readonly int _channels;

            public WaveFormat WaveFormat { get; }

            public FixedVoiceMixerSampleProvider(WaveFormat waveFormat, int slotCount)
            {
                WaveFormat = waveFormat;
                _channels = Math.Max(1, waveFormat.Channels);
                _voices = new VoiceSlot[slotCount];
                for (int i = 0; i < slotCount; i++)
                {
                    _voices[i] = new VoiceSlot();
                }
            }

            public void SetSlotSound(int slot, CachedSound sound)
            {
                if ((uint)slot < (uint)_voices.Length)
                {
                    Volatile.Write(ref _voices[slot].AssignedSound, sound);
                }
            }

            public bool TryTrigger(int slot)
            {
                if ((uint)slot >= (uint)_voices.Length)
                {
                    return false;
                }

                VoiceSlot v = _voices[slot];
                if (Volatile.Read(ref v.AssignedSound) == null)
                {
                    return false;
                }

                Interlocked.Increment(ref v.TriggerSeq);
                return true;
            }

            public int Read(float[] buffer, int offset, int count)
            {
                Array.Clear(buffer, offset, count);
                int activeContributions = 0;
                int channels = _channels;

                for (int s = 0; s < _voices.Length; s++)
                {
                    VoiceSlot v = _voices[s];
                    int trig = Volatile.Read(ref v.TriggerSeq);
                    if (trig != v.PlayingSeq)
                    {
                        CachedSound prev = v.PlayingSound;
                        if (prev != null && v.Position >= channels && v.Position < prev.AudioData.Length)
                        {
                            int prevFrame = v.Position - channels;
                            prevFrame -= (prevFrame % channels);
                            float residualFactor = v.DeclickFramesLeft > 0
                                ? (float)v.DeclickFramesLeft / (DeclickFrames + 1)
                                : 0f;
                            float curL = prev.AudioData[prevFrame] + v.DeclickL * residualFactor;
                            float curR = (channels > 1 ? prev.AudioData[prevFrame + 1] : 0f) + v.DeclickR * residualFactor;
                            if (Math.Abs(curL) > 1e-4f || Math.Abs(curR) > 1e-4f)
                            {
                                v.DeclickL = curL;
                                v.DeclickR = curR;
                                v.DeclickFramesLeft = DeclickFrames;
                            }
                            else
                            {
                                v.DeclickFramesLeft = 0;
                            }
                        }

                        v.PlayingSeq = trig;
                        v.PlayingSound = Volatile.Read(ref v.AssignedSound);
                        v.Position = 0;
                    }

                    CachedSound snd = v.PlayingSound;
                    if (snd != null)
                    {
                        float[] src = snd.AudioData;
                        int pos = v.Position;
                        int available = src.Length - pos;
                        if (available > 0)
                        {
                            int toMix = available < count ? available : count;
                            for (int i = 0; i < toMix; i++)
                            {
                                buffer[offset + i] += src[pos + i];
                            }

                            pos += toMix;
                            v.Position = pos;
                            if (pos >= src.Length)
                            {
                                v.PlayingSound = null;
                            }

                            activeContributions++;
                        }
                        else
                        {
                            v.PlayingSound = null;
                        }
                    }

                    if (v.DeclickFramesLeft > 0)
                    {
                        int framesInBuffer = count / channels;
                        int rampFrames = v.DeclickFramesLeft < framesInBuffer ? v.DeclickFramesLeft : framesInBuffer;
                        const float invDenom = 1.0f / (DeclickFrames + 1);

                        for (int f = 0; f < rampFrames; f++)
                        {
                            float factor = v.DeclickFramesLeft * invDenom;
                            int dstIdx = offset + f * channels;
                            buffer[dstIdx] += v.DeclickL * factor;
                            if (channels > 1)
                            {
                                buffer[dstIdx + 1] += v.DeclickR * factor;
                            }
                            v.DeclickFramesLeft--;
                        }

                        activeContributions++;
                    }
                }

                // Clamp output when 2+ voices/tails overlap so shared-mode WASAPI never clips
                if (activeContributions > 1)
                {
                    int end = offset + count;
                    for (int i = offset; i < end; i++)
                    {
                        float val = buffer[i];
                        if (val > 1.0f) buffer[i] = 1.0f;
                        else if (val < -1.0f) buffer[i] = -1.0f;
                    }
                }

                return count;
            }
        }

        private sealed class ChannelMappingSampleProvider : ISampleProvider
        {
            private readonly ISampleProvider _source;
            private readonly int _srcChannels;
            private readonly int _dstChannels;
            private float[] _tempBuffer = Array.Empty<float>();

            public ChannelMappingSampleProvider(ISampleProvider source, int targetChannels)
            {
                _source = source;
                _srcChannels = source.WaveFormat.Channels;
                _dstChannels = targetChannels;
                WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, targetChannels);
            }

            public WaveFormat WaveFormat { get; }

            public int Read(float[] buffer, int offset, int count)
            {
                int framesRequested = count / _dstChannels;
                int srcSamplesNeeded = framesRequested * _srcChannels;
                if (_tempBuffer.Length < srcSamplesNeeded)
                {
                    _tempBuffer = new float[srcSamplesNeeded];
                }

                int srcRead = _source.Read(_tempBuffer, 0, srcSamplesNeeded);
                int framesRead = srcRead / _srcChannels;

                for (int f = 0; f < framesRead; f++)
                {
                    int srcBase = f * _srcChannels;
                    int dstBase = offset + f * _dstChannels;

                    for (int ch = 0; ch < _dstChannels; ch++)
                    {
                        if (_srcChannels == 1 && ch < 2)
                        {
                            buffer[dstBase + ch] = _tempBuffer[srcBase];
                        }
                        else if (ch < _srcChannels)
                        {
                            buffer[dstBase + ch] = _tempBuffer[srcBase + ch];
                        }
                        else
                        {
                            buffer[dstBase + ch] = 0f;
                        }
                    }
                }

                return framesRead * _dstChannels;
            }
        }
    }
}
