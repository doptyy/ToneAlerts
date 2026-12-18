using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace ToneAlerts.Core.Data
{
    public sealed class SyncProgressReport
    {
        public int Completed { get; set; }
        public int Total { get; set; }
        public int Failed { get; set; }
        public string CurrentItem { get; set; }
    }

    public sealed class LovelyCarDataRepository : IDisposable
    {
        private readonly HttpClient _httpClient;
        private readonly bool _ownsHttpClient;
        private readonly object _configLock = new object();
        private readonly ConcurrentDictionary<string, CarDataProfile> _memoryCache
            = new ConcurrentDictionary<string, CarDataProfile>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, List<CarDataProfile>> _localListCache
            = new ConcurrentDictionary<string, List<CarDataProfile>>(StringComparer.OrdinalIgnoreCase);

        private string _repoOwner = "Lovely-Sim-Racing";
        private string _repoName = "lovely-car-data";
        private string _branch = "main";
        private string _localCacheDirectory;

        public string RepoOwner
        {
            get { lock (_configLock) { return _repoOwner; } }
            set { lock (_configLock) { _repoOwner = value; } }
        }

        public string RepoName
        {
            get { lock (_configLock) { return _repoName; } }
            set { lock (_configLock) { _repoName = value; } }
        }

        public string Branch
        {
            get { lock (_configLock) { return _branch; } }
            set { lock (_configLock) { _branch = value; } }
        }

        public string LocalCacheDirectory
        {
            get { lock (_configLock) { return _localCacheDirectory; } }
            set { lock (_configLock) { _localCacheDirectory = value; } }
        }

        public void UpdateConfiguration(string repoOwner, string repoName, string branch, string localCacheDirectory)
        {
            lock (_configLock)
            {
                _repoOwner = repoOwner;
                _repoName = repoName;
                _branch = branch;
                _localCacheDirectory = localCacheDirectory;
            }

            ClearMemoryCache();
        }

        private (string Owner, string Repo, string Branch, string CacheDir) GetConfigSnapshot()
        {
            lock (_configLock)
            {
                return (_repoOwner, _repoName, _branch, _localCacheDirectory);
            }
        }

        public LovelyCarDataRepository(string localCacheDirectory, HttpClient httpClient = null)
        {
            LocalCacheDirectory = localCacheDirectory;
            if (httpClient != null)
            {
                _httpClient = httpClient;
                _ownsHttpClient = false;
            }
            else
            {
                _httpClient = new HttpClient
                {
                    Timeout = TimeSpan.FromSeconds(15)
                };
                _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("SimHub-ToneAlerts/1.0");
                _ownsHttpClient = true;
            }
        }

        public string BuildRawFileUrl(string relativeDataPath)
        {
            var cfg = GetConfigSnapshot();
            string trimmed = NormalizeRelativeDataPath(relativeDataPath);
            return $"https://raw.githubusercontent.com/{cfg.Owner}/{cfg.Repo}/{cfg.Branch}/data/{trimmed}";
        }

        private static string NormalizeRelativeDataPath(string relativeDataPath)
        {
            string normalized = (relativeDataPath ?? string.Empty).Replace('\\', '/').TrimStart('/');
            if (normalized.StartsWith("data/", StringComparison.OrdinalIgnoreCase))
            {
                normalized = normalized.Substring("data/".Length);
            }

            return normalized;
        }

        public string BuildCarUrl(string simId, string carId)
        {
            string cleanSim = NameCleaner.Clean(simId);
            string cleanCar = NameCleaner.Clean(carId);
            return BuildRawFileUrl($"{cleanSim}/{cleanCar}.json");
        }

        public string GetLocalCarFilePath(string simId, string carId)
        {
            string cacheDir = LocalCacheDirectory;
            if (string.IsNullOrWhiteSpace(cacheDir))
            {
                return string.Empty;
            }

            string cleanSim = NameCleaner.Clean(simId);
            string cleanCar = NameCleaner.Clean(carId);
            return Path.Combine(cacheDir, "data", cleanSim, cleanCar + ".json");
        }

        public string GetLocalManifestPath()
        {
            string cacheDir = LocalCacheDirectory;
            if (string.IsNullOrWhiteSpace(cacheDir))
            {
                return string.Empty;
            }

            return Path.Combine(cacheDir, "data", "manifest.json");
        }

        public void ClearMemoryCache()
        {
            _memoryCache.Clear();
            _localListCache.Clear();
        }

        public bool TryLoadFromLocal(string simId, string carId, out CarDataProfile profile)
        {
            profile = null;
            if (string.IsNullOrWhiteSpace(simId) || string.IsNullOrWhiteSpace(carId))
            {
                return false;
            }

            string cacheKey = $"{NameCleaner.Clean(simId)}/{NameCleaner.Clean(carId)}";
            if (_memoryCache.TryGetValue(cacheKey, out profile))
            {
                return profile != null;
            }

            string cacheDir = LocalCacheDirectory;
            if (string.IsNullOrWhiteSpace(cacheDir))
            {
                return false;
            }

            string path = Path.Combine(cacheDir, "data", NameCleaner.Clean(simId), NameCleaner.Clean(carId) + ".json");
            if (!File.Exists(path))
            {
                // Also support flat local folder layout (<LocalCacheDirectory>/<carId>.json)
                string flatPath = Path.Combine(cacheDir, NameCleaner.Clean(carId) + ".json");
                if (File.Exists(flatPath))
                {
                    path = flatPath;
                }
                else
                {
                    return false;
                }
            }

            try
            {
                string json = File.ReadAllText(path);
                profile = ParseCarJson(json);
                if (profile != null)
                {
                    _memoryCache[cacheKey] = profile;
                    return true;
                }
            }
            catch
            {
                profile = null;
            }

            return false;
        }

        public async Task<CarDataProfile> FetchAndCacheCarAsync(
            string simId,
            string carId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(simId) || string.IsNullOrWhiteSpace(carId))
            {
                return null;
            }

            string cleanSim = NameCleaner.Clean(simId);
            string cleanCar = NameCleaner.Clean(carId);
            string cacheKey = $"{cleanSim}/{cleanCar}";
            string url = BuildCarUrl(simId, carId);

            using (HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false))
            {
                if (!response.IsSuccessStatusCode)
                {
                    return null;
                }

                string json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                CarDataProfile profile = ParseCarJson(json);
                if (profile == null)
                {
                    return null;
                }

                string localPath = GetLocalCarFilePath(simId, carId);
                if (!string.IsNullOrWhiteSpace(localPath))
                {
                    WriteFileAtomic(localPath, json);
                }
                _memoryCache[cacheKey] = profile;
                _localListCache.TryRemove(cleanSim, out _);
                return profile;
            }
        }

        public async Task<SyncProgressReport> SyncGameFromGitHubAsync(
            string simId,
            IProgress<SyncProgressReport> progress = null,
            CancellationToken cancellationToken = default)
        {
            string cacheDir = LocalCacheDirectory;
            if (string.IsNullOrWhiteSpace(cacheDir))
            {
                throw new InvalidOperationException("Local cache directory is not configured.");
            }

            string cleanSim = NameCleaner.Clean(simId);
            string manifestUrl = BuildRawFileUrl("manifest.json");
            string manifestJson;

            using (HttpResponseMessage resp = await _httpClient.GetAsync(manifestUrl, cancellationToken).ConfigureAwait(false))
            {
                resp.EnsureSuccessStatusCode();
                manifestJson = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
            }

            string dataRoot = Path.GetFullPath(Path.Combine(cacheDir, "data"));
            string dataRootPrefix = dataRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? dataRoot
                : dataRoot + Path.DirectorySeparatorChar;

            string localManifestPath = Path.Combine(dataRoot, "manifest.json");
            WriteFileAtomic(localManifestPath, manifestJson);

            LovelyManifest manifest = JsonConvert.DeserializeObject<LovelyManifest>(manifestJson);
            if (manifest?.Cars == null || !manifest.Cars.TryGetValue(cleanSim, out List<LovelyManifestEntry> entries) || entries == null)
            {
                return new SyncProgressReport { Completed = 0, Total = 0, Failed = 0, CurrentItem = $"No entries found for '{cleanSim}'." };
            }

            var report = new SyncProgressReport { Total = entries.Count };
            int completed = 0;
            int failed = 0;

            using (var throttler = new SemaphoreSlim(6))
            {
                var tasks = entries.Select(async entry =>
                {
                    await throttler.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        string relPath = !string.IsNullOrWhiteSpace(entry.Path)
                            ? NormalizeRelativeDataPath(entry.Path)
                            : $"{cleanSim}/{NameCleaner.Clean(entry.CarId)}.json";

                        string destPath = Path.GetFullPath(Path.Combine(dataRoot, relPath.Replace('/', Path.DirectorySeparatorChar)));
                        if (!destPath.StartsWith(dataRootPrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            Interlocked.Increment(ref failed);
                            return;
                        }

                        string url = BuildRawFileUrl(relPath);
                        using (HttpResponseMessage fileResp = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false))
                        {
                            if (!fileResp.IsSuccessStatusCode)
                            {
                                Interlocked.Increment(ref failed);
                                return;
                            }

                            string json = await fileResp.Content.ReadAsStringAsync().ConfigureAwait(false);
                            WriteFileAtomic(destPath, json);

                            CarDataProfile parsed = ParseCarJson(json);
                            if (parsed != null)
                            {
                                string cacheKey = $"{cleanSim}/{NameCleaner.Clean(entry.CarId ?? parsed.CarId)}";
                                _memoryCache[cacheKey] = parsed;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch
                    {
                        Interlocked.Increment(ref failed);
                    }
                    finally
                    {
                        int done = Interlocked.Increment(ref completed);
                        progress?.Report(new SyncProgressReport
                        {
                            Completed = done,
                            Total = entries.Count,
                            Failed = Volatile.Read(ref failed),
                            CurrentItem = entry.CarName ?? entry.CarId
                        });
                        throttler.Release();
                    }
                }).ToList();

                await Task.WhenAll(tasks).ConfigureAwait(false);
            }

            _localListCache.TryRemove(cleanSim, out _);
            report.Completed = completed;
            report.Failed = failed;
            report.CurrentItem = "Sync complete.";
            return report;
        }

        public List<CarDataProfile> LoadAllLocalProfiles(string simId)
        {
            string cacheDir = LocalCacheDirectory;
            if (string.IsNullOrWhiteSpace(cacheDir))
            {
                return new List<CarDataProfile>();
            }

            string cleanSim = NameCleaner.Clean(simId);
            if (_localListCache.TryGetValue(cleanSim, out List<CarDataProfile> cachedList) && cachedList != null)
            {
                return new List<CarDataProfile>(cachedList);
            }

            var profiles = new List<CarDataProfile>();
            string simDir = Path.Combine(cacheDir, "data", cleanSim);

            if (!Directory.Exists(simDir))
            {
                if (Directory.Exists(cacheDir))
                {
                    simDir = cacheDir;
                }
                else
                {
                    return profiles;
                }
            }

            foreach (string file in Directory.EnumerateFiles(simDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "manifest.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string stemKey = $"{cleanSim}/{NameCleaner.Clean(Path.GetFileNameWithoutExtension(fileName))}";
                if (_memoryCache.TryGetValue(stemKey, out CarDataProfile cached) && cached != null)
                {
                    profiles.Add(cached);
                    continue;
                }

                try
                {
                    string json = File.ReadAllText(file);
                    CarDataProfile profile = ParseCarJson(json);
                    if (profile != null && !string.IsNullOrWhiteSpace(profile.CarId))
                    {
                        _memoryCache[stemKey] = profile;
                        _memoryCache[$"{cleanSim}/{NameCleaner.Clean(profile.CarId)}"] = profile;
                        profiles.Add(profile);
                    }
                }
                catch
                {
                    // Skip malformed JSON files in local directory
                }
            }

            profiles.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.CarName ?? a.CarId, b.CarName ?? b.CarId));
            _localListCache[cleanSim] = profiles;
            return new List<CarDataProfile>(profiles);
        }

        private static void WriteFileAtomic(string destinationPath, string content)
        {
            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(tempPath, content);
                if (File.Exists(destinationPath))
                {
                    try
                    {
                        File.Replace(tempPath, destinationPath, null);
                        return;
                    }
                    catch (PlatformNotSupportedException)
                    {
                    }
                    catch (IOException)
                    {
                    }

                    File.Delete(destinationPath);
                }

                File.Move(tempPath, destinationPath);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // Ignore best-effort cleanup failure
                    }
                }
            }
        }

        public static CarDataProfile ParseCarJson(string json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonConvert.DeserializeObject<CarDataProfile>(json);
        }

        public void Dispose()
        {
            if (_ownsHttpClient)
            {
                _httpClient.Dispose();
            }
        }
    }
}
