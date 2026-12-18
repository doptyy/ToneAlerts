using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ToneAlerts.Core.Data
{
    public sealed class LovelyManifest
    {
        [JsonProperty("cars")]
        public Dictionary<string, List<LovelyManifestEntry>> Cars { get; set; }
            = new Dictionary<string, List<LovelyManifestEntry>>(StringComparer.OrdinalIgnoreCase);
    }

    public sealed class LovelyManifestEntry
    {
        [JsonProperty("carName")]
        public string CarName { get; set; }

        [JsonProperty("carId")]
        public string CarId { get; set; }

        [JsonProperty("path")]
        public string Path { get; set; }
    }

    public sealed class CarDataProfile
    {
        private const int MaxCachedGears = 12;

        private sealed class LookupCache
        {
            public readonly int[] GearRedlines;
            public readonly int MaxGear;
            public readonly int Count;
            public readonly int Epoch;

            public LookupCache(int[] gearRedlines, int maxGear, int count, int epoch)
            {
                GearRedlines = gearRedlines;
                MaxGear = maxGear;
                Count = count;
                Epoch = epoch;
            }
        }

        private Dictionary<string, GearLedRpm> _ledRpm
            = new Dictionary<string, GearLedRpm>(StringComparer.OrdinalIgnoreCase);

        private volatile LookupCache _lookupCache;

        [JsonProperty("carName")]
        public string CarName { get; set; }

        [JsonProperty("carId")]
        public string CarId { get; set; }

        [JsonProperty("carClass")]
        public string CarClass { get; set; }

        [JsonProperty("redlineBlinkInterval")]
        public int RedlineBlinkInterval { get; set; } = 100;

        [JsonProperty("ledRpm")]
        [JsonConverter(typeof(LedRpmCollectionConverter))]
        public Dictionary<string, GearLedRpm> LedRpm
        {
            get => _ledRpm;
            set
            {
                _ledRpm = value ?? new Dictionary<string, GearLedRpm>(StringComparer.OrdinalIgnoreCase);
                _lookupCache = null;
            }
        }

        [JsonIgnore]
        public int MaxGearInProfile => EnsureLookupCache().MaxGear;

        public bool TryGetGearRedline(int gearNumber, out int redline)
        {
            redline = 0;
            if (_ledRpm == null || _ledRpm.Count == 0)
            {
                return false;
            }

            LookupCache cache = EnsureLookupCache();
            if (gearNumber >= 1 && gearNumber <= MaxCachedGears)
            {
                redline = cache.GearRedlines[gearNumber];
                return redline > 0;
            }

            return TryResolveGearRedlineSlow(gearNumber, out redline);
        }

        private LookupCache EnsureLookupCache()
        {
            Dictionary<string, GearLedRpm> map = _ledRpm;
            int count = map != null ? map.Count : 0;
            int epoch = Volatile.Read(ref GearLedRpm.MutationEpoch);
            LookupCache existing = _lookupCache;
            if (existing != null && existing.Count == count && existing.Epoch == epoch)
            {
                return existing;
            }

            var redlines = new int[MaxCachedGears + 1];
            int max = 0;
            if (count > 0)
            {
                foreach (string key in map.Keys)
                {
                    if (int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g) && g > max)
                    {
                        max = g;
                    }
                }

                for (int g = 1; g <= MaxCachedGears; g++)
                {
                    if (TryResolveGearRedlineSlow(g, out int r))
                    {
                        redlines[g] = r;
                    }
                }
            }

            var built = new LookupCache(redlines, max, count, epoch);
            _lookupCache = built;
            return built;
        }

        private bool TryResolveGearRedlineSlow(int gearNumber, out int redline)
        {
            redline = 0;
            if (_ledRpm == null || _ledRpm.Count == 0)
            {
                return false;
            }

            string key = gearNumber.ToString(CultureInfo.InvariantCulture);
            if (_ledRpm.TryGetValue(key, out GearLedRpm exact) && exact != null && exact.Redline > 0)
            {
                redline = exact.Redline;
                return true;
            }

            if (_ledRpm.TryGetValue("default", out GearLedRpm def) && def != null && def.Redline > 0)
            {
                redline = def.Redline;
                return true;
            }

            int bestLowerGear = int.MinValue;
            int bestLowerRedline = 0;
            int lowestGear = int.MaxValue;
            int lowestGearRedline = 0;
            int anyValidRedline = 0;

            foreach (var kv in _ledRpm)
            {
                if (kv.Value == null || kv.Value.Redline <= 0)
                {
                    continue;
                }

                if (anyValidRedline == 0)
                {
                    anyValidRedline = kv.Value.Redline;
                }

                if (int.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int g))
                {
                    if (g <= gearNumber && g > bestLowerGear)
                    {
                        bestLowerGear = g;
                        bestLowerRedline = kv.Value.Redline;
                    }

                    if (g < lowestGear)
                    {
                        lowestGear = g;
                        lowestGearRedline = kv.Value.Redline;
                    }
                }
            }

            if (bestLowerRedline > 0)
            {
                redline = bestLowerRedline;
                return true;
            }

            if (lowestGearRedline > 0)
            {
                redline = lowestGearRedline;
                return true;
            }

            if (anyValidRedline > 0)
            {
                redline = anyValidRedline;
                return true;
            }

            return false;
        }
    }

    public sealed class GearLedRpm
    {
        internal static int MutationEpoch = 1;
        private int _redline;

        public int Redline
        {
            get => _redline;
            set
            {
                if (_redline != value)
                {
                    _redline = value;
                    Interlocked.Increment(ref MutationEpoch);
                }
            }
        }

        internal static GearLedRpm CreateFromJson(int redline)
        {
            return new GearLedRpm { _redline = redline };
        }
    }

    /// <summary>
    /// Parses Lovely Car Data ledRpm across v2.0.0 integer-array and object schemas:
    /// 1. Array of gear map(s): [ { "1": [6597, 5475, ...], "2": [6747, ...] } ]
    /// 2. Object keyed by gear: { "1": { "redline": 7200, ... }, ... }
    /// 3. Flat integer array: [ 7200, 6000, ... ] -> mapped to "default"
    /// 4. Array of gear objects: [ { "gear": "1", "redline": 7200 } ]
    /// </summary>
    public sealed class LedRpmCollectionConverter : JsonConverter<Dictionary<string, GearLedRpm>>
    {
        public override Dictionary<string, GearLedRpm> ReadJson(
            JsonReader reader,
            Type objectType,
            Dictionary<string, GearLedRpm> existingValue,
            bool hasExistingValue,
            JsonSerializer serializer)
        {
            var result = new Dictionary<string, GearLedRpm>(StringComparer.OrdinalIgnoreCase);
            JToken token = JToken.Load(reader);

            if (token.Type == JTokenType.Object)
            {
                ParseGearMapObject((JObject)token, result);
            }
            else if (token.Type == JTokenType.Array)
            {
                var array = (JArray)token;
                if (array.Count > 0 && IsScalarArray(array))
                {
                    GearLedRpm defaultGear = ParseGearArray(array);
                    if (defaultGear != null)
                    {
                        result["default"] = defaultGear;
                    }
                }
                else
                {
                    foreach (JToken element in array)
                    {
                        if (element.Type != JTokenType.Object)
                        {
                            continue;
                        }

                        var obj = (JObject)element;
                        if (obj.TryGetValue("gear", StringComparison.OrdinalIgnoreCase, out JToken gearToken) &&
                            obj.TryGetValue("redline", StringComparison.OrdinalIgnoreCase, out JToken redlineToken))
                        {
                            string gearKey = gearToken.ToString().Trim();
                            if (!string.IsNullOrEmpty(gearKey) && TryReadInt(redlineToken, out int r) && r > 0)
                            {
                                result[gearKey] = GearLedRpm.CreateFromJson(r);
                            }
                        }
                        else
                        {
                            ParseGearMapObject(obj, result);
                        }
                    }
                }
            }

            return result;
        }

        private static void ParseGearMapObject(JObject obj, Dictionary<string, GearLedRpm> target)
        {
            foreach (JProperty prop in obj.Properties())
            {
                if (prop.Value.Type == JTokenType.Object)
                {
                    GearLedRpm parsed = ParseSingleGear((JObject)prop.Value);
                    if (parsed != null)
                    {
                        target[prop.Name.Trim()] = parsed;
                    }
                }
                else if (prop.Value.Type == JTokenType.Array)
                {
                    var arr = (JArray)prop.Value;
                    JObject firstObj = FirstObjectChild(arr);
                    GearLedRpm parsed = firstObj != null ? ParseSingleGear(firstObj) : ParseGearArray(arr);
                    if (parsed != null)
                    {
                        target[prop.Name.Trim()] = parsed;
                    }
                }
            }
        }

        private static bool IsScalarArray(JArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                JTokenType t = array[i].Type;
                if (t != JTokenType.Integer && t != JTokenType.Float && t != JTokenType.String)
                {
                    return false;
                }
            }
            return true;
        }

        private static JObject FirstObjectChild(JArray array)
        {
            for (int i = 0; i < array.Count; i++)
            {
                if (array[i] is JObject obj)
                {
                    return obj;
                }
            }
            return null;
        }

        private static GearLedRpm ParseGearArray(JArray array)
        {
            if (array == null || array.Count == 0)
            {
                return null;
            }

            return TryReadInt(array[0], out int redline) && redline > 0
                ? GearLedRpm.CreateFromJson(redline)
                : null;
        }

        private static GearLedRpm ParseSingleGear(JObject gearObj)
        {
            if (gearObj.TryGetValue("redline", StringComparison.OrdinalIgnoreCase, out JToken redlineToken) &&
                TryReadInt(redlineToken, out int redline) &&
                redline > 0)
            {
                return GearLedRpm.CreateFromJson(redline);
            }

            return null;
        }

        private static bool TryReadInt(JToken token, out int value)
        {
            value = 0;
            if (token == null || token.Type == JTokenType.Null)
            {
                return false;
            }

            if (token.Type == JTokenType.Integer)
            {
                value = token.Value<int>();
                return true;
            }

            if (token.Type == JTokenType.Float)
            {
                value = (int)Math.Round(token.Value<double>());
                return true;
            }

            return int.TryParse(token.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out value);
        }

        public override void WriteJson(JsonWriter writer, Dictionary<string, GearLedRpm> value, JsonSerializer serializer)
        {
            writer.WriteStartObject();
            if (value != null)
            {
                foreach (var kv in value)
                {
                    writer.WritePropertyName(kv.Key);
                    writer.WriteStartObject();
                    writer.WritePropertyName("redline");
                    writer.WriteValue(kv.Value.Redline);
                    writer.WriteEndObject();
                }
            }
            writer.WriteEndObject();
        }
    }
}
