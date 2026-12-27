using System;
using System.Collections.Generic;
using ToneAlerts.Core.Settings;

namespace ToneAlerts.Core.Audio
{
    public static class ToneGenerator
    {
        /// <summary>
        /// Generates a mono IEEE float PCM buffer for a single beep with optional
        /// 2nd-order Butterworth high-pass and low-pass filtering, shaped by an ADSR envelope.
        /// </summary>
        public static float[] GenerateMonoPcm(
            double frequencyHz,
            int durationMs,
            ToneWaveform waveform,
            int sampleRate,
            int attackMs = 5,
            int decayMs = 15,
            float sustainLevel = 0.85f,
            int releaseMs = 15,
            bool highPassEnabled = false,
            double highPassHz = 80.0,
            bool lowPassEnabled = false,
            double lowPassHz = 8000.0)
        {
            return GenerateSequenceMonoPcm(
                new[] { frequencyHz },
                durationMs,
                gapMs: 0,
                waveform,
                sampleRate,
                attackMs,
                decayMs,
                sustainLevel,
                releaseMs,
                highPassEnabled,
                highPassHz,
                lowPassEnabled,
                lowPassHz);
        }

        /// <summary>
        /// Generates a single pre-rendered mono IEEE float PCM buffer containing 1 to 4 sequential
        /// beeps separated by <paramref name="gapMs"/> silence. The shared waveform, ADSR envelope,
        /// and 2nd-order Butterworth HP/LP filters apply identically to every beep in the sequence.
        /// </summary>
        public static float[] GenerateSequenceMonoPcm(
            IReadOnlyList<double> frequenciesHz,
            int durationMs,
            int gapMs,
            ToneWaveform waveform,
            int sampleRate,
            int attackMs = 5,
            int decayMs = 15,
            float sustainLevel = 0.85f,
            int releaseMs = 15,
            bool highPassEnabled = false,
            double highPassHz = 80.0,
            bool lowPassEnabled = false,
            double lowPassHz = 8000.0)
        {
            int count = frequenciesHz != null ? frequenciesHz.Count : 0;
            if (count <= 0)
            {
                count = 1;
            }
            else if (count > AudioAlertConfig.MaxBeepCount)
            {
                count = AudioAlertConfig.MaxBeepCount;
            }

            durationMs = Math.Max(15, Math.Min(2000, durationMs));
            gapMs = Math.Max(AudioAlertConfig.MinBeepGapMs, Math.Min(AudioAlertConfig.MaxBeepGapMs, gapMs));
            sampleRate = Math.Max(8000, sampleRate);

            attackMs = Math.Max(0, Math.Min(2000, attackMs));
            decayMs = Math.Max(0, Math.Min(2000, decayMs));
            releaseMs = Math.Max(0, Math.Min(2000, releaseMs));
            double rawSustain = float.IsNaN(sustainLevel) || float.IsInfinity(sustainLevel) ? 0.85 : sustainLevel;
            double sustain = Math.Max(0.0, Math.Min(1.0, rawSustain));

            int beepSamples = (int)(sampleRate * (durationMs / 1000.0));
            int gapSamples = count > 1 ? (int)(sampleRate * (gapMs / 1000.0)) : 0;
            int totalSamples = count * beepSamples + (count - 1) * gapSamples;
            var buffer = new float[totalSamples];

            int attackSamples = (int)(sampleRate * (attackMs / 1000.0));
            int decaySamples = (int)(sampleRate * (decayMs / 1000.0));
            int releaseSamples = (int)(sampleRate * (releaseMs / 1000.0));

            int totalAdrSamples = attackSamples + decaySamples + releaseSamples;
            if (totalAdrSamples > beepSamples && totalAdrSamples > 0)
            {
                double scale = (double)beepSamples / totalAdrSamples;
                attackSamples = (int)Math.Floor(attackSamples * scale);
                decaySamples = (int)Math.Floor(decaySamples * scale);
                releaseSamples = Math.Max(0, beepSamples - attackSamples - decaySamples);
            }

            int decayEnd = attackSamples + decaySamples;
            int releaseStart = beepSamples - releaseSamples;

            BiquadFilter hpf = highPassEnabled
                ? BiquadFilter.CreateHighPass(sampleRate, highPassHz)
                : null;
            BiquadFilter lpf = lowPassEnabled
                ? BiquadFilter.CreateLowPass(sampleRate, lowPassHz)
                : null;

            int stride = beepSamples + gapSamples;
            for (int b = 0; b < count; b++)
            {
                double rawFreq = (frequenciesHz != null && b < frequenciesHz.Count) ? frequenciesHz[b] : 1000.0;
                double frequencyHz = PitchParser.ClampFrequency(rawFreq);

                // Reset filter delay state between beeps so every beep receives the exact same
                // HP/LP filter response with zero transient bleed across gaps.
                hpf?.Reset();
                lpf?.Reset();

                int offset = b * stride;
                RenderBeep(
                    buffer,
                    offset,
                    beepSamples,
                    frequencyHz,
                    waveform,
                    sampleRate,
                    attackSamples,
                    decaySamples,
                    decayEnd,
                    releaseSamples,
                    releaseStart,
                    sustain,
                    hpf,
                    lpf);
            }

            return buffer;
        }

        private static void RenderBeep(
            float[] buffer,
            int offset,
            int sampleCount,
            double frequencyHz,
            ToneWaveform waveform,
            int sampleRate,
            int attackSamples,
            int decaySamples,
            int decayEnd,
            int releaseSamples,
            int releaseStart,
            double sustain,
            BiquadFilter hpf,
            BiquadFilter lpf)
        {
            double phaseStep = frequencyHz / sampleRate;
            double phase = 0.0;

            for (int i = 0; i < sampleCount; i++)
            {
                double sample;
                switch (waveform)
                {
                    case ToneWaveform.Square:
                        sample = phase < 0.5 ? 0.8 : -0.8;
                        break;
                    case ToneWaveform.Triangle:
                        sample = 4.0 * Math.Abs(phase - 0.5) - 1.0;
                        break;
                    case ToneWaveform.Sawtooth:
                        sample = 2.0 * phase - 1.0;
                        break;
                    case ToneWaveform.Sine:
                    default:
                        sample = Math.Sin(2.0 * Math.PI * phase);
                        break;
                }

                if (hpf != null)
                {
                    sample = hpf.Process(sample);
                }

                if (lpf != null)
                {
                    sample = lpf.Process(sample);
                }

                double envelope;
                if (attackSamples > 0 && i < attackSamples)
                {
                    envelope = (double)i / attackSamples;
                }
                else if (decaySamples > 0 && i < decayEnd)
                {
                    double t = (double)(i - attackSamples) / decaySamples;
                    envelope = 1.0 - (1.0 - sustain) * t;
                }
                else if (releaseSamples > 0 && i >= releaseStart)
                {
                    double t = (double)(sampleCount - 1 - i) / releaseSamples;
                    envelope = sustain * t;
                }
                else
                {
                    envelope = sustain;
                }

                double shaped = sample * envelope;
                if (double.IsNaN(shaped) || double.IsInfinity(shaped)) shaped = 0.0;
                else if (shaped > 1.0) shaped = 1.0;
                else if (shaped < -1.0) shaped = -1.0;
                buffer[offset + i] = (float)shaped;

                phase += phaseStep;
                if (phase >= 1.0)
                {
                    phase -= 1.0;
                }
            }
        }

        private sealed class BiquadFilter
        {
            private const double ButterworthQ = 0.7071067811865476;

            private readonly double _b0;
            private readonly double _b1;
            private readonly double _b2;
            private readonly double _a1;
            private readonly double _a2;

            private double _z1;
            private double _z2;

            private BiquadFilter(double b0, double b1, double b2, double a1, double a2)
            {
                _b0 = b0;
                _b1 = b1;
                _b2 = b2;
                _a1 = a1;
                _a2 = a2;
            }

            public static BiquadFilter CreateLowPass(int sampleRate, double cutoffHz)
            {
                double fc = ClampCutoff(sampleRate, cutoffHz);
                double w0 = 2.0 * Math.PI * fc / sampleRate;
                double cosW = Math.Cos(w0);
                double sinW = Math.Sin(w0);
                double alpha = sinW / (2.0 * ButterworthQ);

                double b0 = (1.0 - cosW) * 0.5;
                double b1 = 1.0 - cosW;
                double b2 = (1.0 - cosW) * 0.5;
                double a0 = 1.0 + alpha;
                double a1 = -2.0 * cosW;
                double a2 = 1.0 - alpha;

                return new BiquadFilter(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
            }

            public static BiquadFilter CreateHighPass(int sampleRate, double cutoffHz)
            {
                double fc = ClampCutoff(sampleRate, cutoffHz);
                double w0 = 2.0 * Math.PI * fc / sampleRate;
                double cosW = Math.Cos(w0);
                double sinW = Math.Sin(w0);
                double alpha = sinW / (2.0 * ButterworthQ);

                double b0 = (1.0 + cosW) * 0.5;
                double b1 = -(1.0 + cosW);
                double b2 = (1.0 + cosW) * 0.5;
                double a0 = 1.0 + alpha;
                double a1 = -2.0 * cosW;
                double a2 = 1.0 - alpha;

                return new BiquadFilter(b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0);
            }

            private static double ClampCutoff(int sampleRate, double cutoffHz)
            {
                double maxNyquistSafe = sampleRate * 0.45;
                if (double.IsNaN(cutoffHz) || double.IsInfinity(cutoffHz))
                {
                    cutoffHz = 1000.0;
                }
                return Math.Max(20.0, Math.Min(maxNyquistSafe, cutoffHz));
            }

            public void Reset()
            {
                _z1 = 0.0;
                _z2 = 0.0;
            }

            public double Process(double input)
            {
                double output = _b0 * input + _z1;
                _z1 = _b1 * input - _a1 * output + _z2;
                _z2 = _b2 * input - _a2 * output;
                return output;
            }
        }
    }
}
