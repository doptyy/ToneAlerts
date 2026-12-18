using System.Globalization;
using System.Text;

namespace ToneAlerts.Core.Data
{
    /// <summary>
    /// Implements the Lovely Car Data v2.0.0 naming rules for {simId} and {carId}:
    /// 1. Lowercase
    /// 2. Replace accented characters with ASCII equivalents
    /// 3. Replace spaces and special characters with hyphens
    /// 4. Collapse consecutive hyphens to a single hyphen
    /// 5. Trim leading and trailing hyphens
    /// Zero-allocation fast path for already-clean IDs; single-pass ASCII path without Regex overhead.
    /// </summary>
    public static class NameCleaner
    {
        public static string Clean(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            bool alreadyClean = true;
            bool hasNonAscii = false;
            bool prevHyphen = false;
            int rawLen = raw.Length;

            for (int i = 0; i < rawLen; i++)
            {
                char c = raw[i];
                if (c >= 128)
                {
                    hasNonAscii = true;
                    alreadyClean = false;
                    break;
                }

                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    prevHyphen = false;
                }
                else if (c == '-' && i > 0 && i < rawLen - 1 && !prevHyphen)
                {
                    prevHyphen = true;
                }
                else
                {
                    alreadyClean = false;
                }
            }

            if (alreadyClean)
            {
                return raw;
            }

            string source = raw;
            if (hasNonAscii)
            {
                string decomposed = raw.Normalize(NormalizationForm.FormD);
                var sb = new StringBuilder(decomposed.Length);
                for (int i = 0; i < decomposed.Length; i++)
                {
                    char c = decomposed[i];
                    if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    {
                        sb.Append(c);
                    }
                }
                source = sb.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
            }

            char[] buf = new char[source.Length];
            int len = 0;
            bool pendingHyphen = false;

            for (int i = 0; i < source.Length; i++)
            {
                char c = source[i];
                if (c >= 'A' && c <= 'Z')
                {
                    c = (char)(c + 32);
                }

                if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9'))
                {
                    if (pendingHyphen && len > 0)
                    {
                        buf[len++] = '-';
                    }
                    pendingHyphen = false;
                    buf[len++] = c;
                }
                else
                {
                    pendingHyphen = len > 0;
                }
            }

            return len == 0 ? string.Empty : new string(buf, 0, len);
        }
    }
}
