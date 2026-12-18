using System;
using System.Globalization;

namespace ToneAlerts.Core.Audio
{
    /// <summary>
    /// Lightweight, allocation-minimal parser and formatter for shift-beep pitches.
    /// Supports Hz values, 12-TET note names (e.g. A4, A#3, Bb3, E4), whole-number Hz
    /// display with optional note annotation (e.g. "440 (A4)", "330 (E4)"), and
    /// trailing *2 / /2 octave modifiers.
    /// </summary>
    public static class PitchParser
    {
        public const double MinFrequencyHz = 80.0;
        public const double MaxFrequencyHz = 12000.0;

        private const double ReferenceA4Hz = 440.0;
        private const int ReferenceA4Midi = 69;
        private const double NoteMatchToleranceHz = 0.500001;
        private static readonly double InvLog2 = 1.0 / Math.Log(2.0);

        private static readonly string[] NoteNames =
        {
            "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"
        };

        public static double ClampFrequency(double frequencyHz)
        {
            if (double.IsNaN(frequencyHz) || double.IsInfinity(frequencyHz))
            {
                return 1000.0;
            }

            if (frequencyHz < MinFrequencyHz) return MinFrequencyHz;
            if (frequencyHz > MaxFrequencyHz) return MaxFrequencyHz;
            return frequencyHz;
        }

        public static double MidiToFrequency(int midiNote)
            => ReferenceA4Hz * Math.Pow(2.0, (midiNote - ReferenceA4Midi) / 12.0);

        /// <summary>
        /// Formats a frequency as a whole-number Hz value with the matching note name
        /// in parentheses (e.g. "440 (A4)", "330 (E4)"), or omits parentheses when the
        /// frequency does not correspond to a standard 12-TET note.
        /// </summary>
        public static string Format(double frequencyHz)
        {
            double clamped = ClampFrequency(frequencyHz);
            long roundedHz = (long)Math.Round(clamped, MidpointRounding.AwayFromZero);
            string hzText = roundedHz.ToString(CultureInfo.InvariantCulture);

            if (TryGetNoteName(clamped, out string noteName))
            {
                return hzText + " (" + noteName + ")";
            }

            return hzText;
        }

        /// <summary>
        /// Finds the standard 12-TET note name corresponding to <paramref name="frequencyHz"/>.
        /// Succeeds only when the frequency matches the nearest note's whole-number Hz
        /// (within ±0.5 Hz of the exact 12-TET frequency).
        /// </summary>
        public static bool TryGetNoteName(double frequencyHz, out string noteName)
        {
            noteName = null;
            if (double.IsNaN(frequencyHz) || double.IsInfinity(frequencyHz) || frequencyHz <= 0.0)
            {
                return false;
            }

            double exactMidi = ReferenceA4Midi + 12.0 * Math.Log(frequencyHz / ReferenceA4Hz) * InvLog2;
            int nearestMidi = (int)Math.Round(exactMidi, MidpointRounding.AwayFromZero);
            double noteHz = MidiToFrequency(nearestMidi);

            long displayedHz = (long)Math.Round(frequencyHz, MidpointRounding.AwayFromZero);
            long noteRoundedHz = (long)Math.Round(noteHz, MidpointRounding.AwayFromZero);
            if (displayedHz != noteRoundedHz || Math.Abs(frequencyHz - noteHz) > NoteMatchToleranceHz)
            {
                return false;
            }

            int noteIndex = ((nearestMidi % 12) + 12) % 12;
            int octave = (int)Math.Floor(nearestMidi / 12.0) - 1;
            noteName = NoteNames[noteIndex] + octave.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>
        /// Parses a 12-TET note name such as "A4", "A#3", "Bb3", or "e4" into its exact frequency in Hz.
        /// </summary>
        public static bool TryParseNote(string text, out double frequencyHz)
        {
            frequencyHz = 0.0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            string s = text.Trim();
            if (s.Length < 2)
            {
                return false;
            }

            int baseSemitone;
            switch (char.ToUpperInvariant(s[0]))
            {
                case 'C': baseSemitone = 0; break;
                case 'D': baseSemitone = 2; break;
                case 'E': baseSemitone = 4; break;
                case 'F': baseSemitone = 5; break;
                case 'G': baseSemitone = 7; break;
                case 'A': baseSemitone = 9; break;
                case 'B': baseSemitone = 11; break;
                default: return false;
            }

            int pos = 1;
            int accidental = 0;
            if (pos < s.Length)
            {
                char c = s[pos];
                if (c == '#' || c == '♯')
                {
                    accidental = 1;
                    pos++;
                }
                else if (c == 'b' || c == '♭' || (c == 'B' && pos + 1 < s.Length))
                {
                    accidental = -1;
                    pos++;
                }
            }

            if (pos >= s.Length)
            {
                return false;
            }

            // Parse strict integer octave (optional leading '-' followed by ASCII digits)
            int sign = 1;
            if (s[pos] == '-')
            {
                sign = -1;
                pos++;
                if (pos >= s.Length)
                {
                    return false;
                }
            }

            int octaveMag = 0;
            for (int i = pos; i < s.Length; i++)
            {
                char d = s[i];
                if (d < '0' || d > '9')
                {
                    return false;
                }

                octaveMag = octaveMag * 10 + (d - '0');
                if (octaveMag > 20)
                {
                    return false;
                }
            }

            int octave = sign * octaveMag;
            if (octave < -1 || octave > 10)
            {
                return false;
            }

            int midi = (octave + 1) * 12 + baseSemitone + accidental;
            frequencyHz = MidiToFrequency(midi);
            return true;
        }

        /// <summary>
        /// Parses user pitch input into a clamped frequency in Hz.
        /// Accepts:
        /// - Raw Hz (e.g. "440", "1480", "329.6", "440 Hz")
        /// - Note names (e.g. "A4", "A#3", "Bb3", "E4")
        /// - Formatted strings (e.g. "330 (E4)") while preserving exact internal pitch
        /// - Trailing *2 or /2 modifiers (e.g. "440*2", "A4/2", "330 (E4)*2", "330*2 (E4)", "*2", "/2")
        /// </summary>
        public static bool TryParse(string input, double currentFrequencyHz, out double resultHz)
        {
            resultHz = 0.0;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            string s = input.Trim();
            double multiplier = 1.0;
            bool hasModifier = false;

            PeelOctaveModifiers(ref s, ref multiplier, ref hasModifier);

            bool hasParenNote = false;
            double parenNoteHz = 0.0;
            if (TryStripTrailingNoteAnnotation(s, out string beforeParen, out double extractedNoteHz))
            {
                s = beforeParen;
                hasParenNote = true;
                parenNoteHz = extractedNoteHz;

                // Also allow typing *2 or /2 directly after the number before "(Note)", e.g. "440*2 (A4)"
                PeelOctaveModifiers(ref s, ref multiplier, ref hasModifier);
            }

            double baseHz;
            if (s.Length == 0)
            {
                if (!hasModifier || double.IsNaN(currentFrequencyHz) || double.IsInfinity(currentFrequencyHz) || currentFrequencyHz <= 0.0)
                {
                    return false;
                }

                baseHz = currentFrequencyHz;
            }
            else if (TryParseNote(s, out double noteHz))
            {
                baseHz = noteHz;
            }
            else if (TryParsePositiveHz(s, out double numericHz))
            {
                baseHz = ResolveNumericWithContext(numericHz, currentFrequencyHz, hasParenNote, parenNoteHz);
            }
            else
            {
                return false;
            }

            double finalHz = baseHz * multiplier;
            if (double.IsNaN(finalHz) || double.IsInfinity(finalHz) || finalHz <= 0.0)
            {
                return false;
            }

            resultHz = ClampFrequency(finalHz);
            return true;
        }

        private static double ResolveNumericWithContext(
            double numericHz,
            double currentFrequencyHz,
            bool hasParenNote,
            double parenNoteHz)
        {
            if (!hasParenNote)
            {
                return numericHz;
            }

            long typedRounded = (long)Math.Round(numericHz, MidpointRounding.AwayFromZero);
            long parenRounded = (long)Math.Round(parenNoteHz, MidpointRounding.AwayFromZero);

            // Only trust the parenthetical note if the user did not change the numeric Hz away from it
            if (typedRounded != parenRounded)
            {
                return numericHz;
            }

            // If this matches the currently stored pitch (e.g. "330 (E4)" -> "330 (E4)*2" or unchanged),
            // preserve the exact underlying frequency to avoid rounding drift across repeated *2 / /2.
            if (!double.IsNaN(currentFrequencyHz) &&
                !double.IsInfinity(currentFrequencyHz) &&
                currentFrequencyHz > 0.0 &&
                (long)Math.Round(currentFrequencyHz, MidpointRounding.AwayFromZero) == typedRounded)
            {
                return currentFrequencyHz;
            }

            // Copy-pasted "330 (E4)" into a different slot -> preserve exact musical pitch of E4
            return parenNoteHz;
        }

        private static void PeelOctaveModifiers(ref string s, ref double multiplier, ref bool hasModifier)
        {
            while (s.Length >= 2)
            {
                int end = s.Length - 1;
                if (s[end] != '2')
                {
                    break;
                }

                int opIdx = end - 1;
                while (opIdx >= 0 && char.IsWhiteSpace(s[opIdx]))
                {
                    opIdx--;
                }

                if (opIdx < 0)
                {
                    break;
                }

                char op = s[opIdx];
                if (op == '*' || op == '×')
                {
                    multiplier *= 2.0;
                    hasModifier = true;
                }
                else if (op == '/' || op == '÷')
                {
                    multiplier *= 0.5;
                    hasModifier = true;
                }
                else
                {
                    break;
                }

                s = s.Substring(0, opIdx).TrimEnd();
            }
        }

        private static bool TryStripTrailingNoteAnnotation(string s, out string beforeParen, out double noteHz)
        {
            beforeParen = s;
            noteHz = 0.0;

            if (s.Length < 4 || s[s.Length - 1] != ')')
            {
                return false;
            }

            int openIdx = s.LastIndexOf('(');
            if (openIdx <= 0)
            {
                return false;
            }

            string inner = s.Substring(openIdx + 1, s.Length - openIdx - 2).Trim();
            if (!TryParseNote(inner, out double parsedNoteHz))
            {
                return false;
            }

            string prefix = s.Substring(0, openIdx).TrimEnd();
            if (prefix.Length == 0)
            {
                return false;
            }

            beforeParen = prefix;
            noteHz = parsedNoteHz;
            return true;
        }

        private static bool TryParsePositiveHz(string text, out double hz)
        {
            hz = 0.0;
            string s = text.Trim();
            if (s.EndsWith("hz", StringComparison.OrdinalIgnoreCase))
            {
                s = s.Substring(0, s.Length - 2).TrimEnd();
            }

            if (s.Length == 0)
            {
                return false;
            }

            if (s.IndexOf(',') >= 0 && s.IndexOf('.') < 0)
            {
                s = s.Replace(',', '.');
            }

            if (!double.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double value))
            {
                return false;
            }

            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0.0)
            {
                return false;
            }

            hz = value;
            return true;
        }
    }
}
