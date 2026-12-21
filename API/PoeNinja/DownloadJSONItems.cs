using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ExileCore2;
using Newtonsoft.Json;
using NinjaPricer.API.PoeNinja.Models;

namespace NinjaPricer.API.PoeNinja;

public class DataDownloader
{
    private const string BaseUrl = "https://poe.ninja";
    internal const string StandardLeague = "Standard";
    private const string LeagueListUrl = BaseUrl + "/poe2/api/economy/leagues";
    private static readonly TimeSpan FallbackRefreshPeriod = TimeSpan.FromHours(1);

    private static string GetExchangeLink(string league, string type)
        => $"{BaseUrl}/poe2/api/economy/exchange/current/overview?league={Uri.EscapeDataString(league)}&type={type}";

    private static string GetStashLink(string league, string type)
        => $"{BaseUrl}/poe2/api/economy/stash/current/item/overview?league={Uri.EscapeDataString(league)}&type={type}";

    private int _updating;
    private int _refreshingFallback;
    private DateTime _nextFallbackRefreshUtc;
    private string _characterLeague;
    private volatile CharacterMarket _market;
    private volatile CollectiveApiData _collectedData;
    private volatile CollectiveApiData _challengeData;
    internal string ActiveLeague => _market?.League;

    private record CharacterMarket(string League, bool AllowFallback);
    private record EconomyLeague(string Id, string Name);

    private class LeagueMetadata
    {
        public DateTime LastLoadTime { get; set; }
    }

    public Action<string> log { get; set; }
    public NinjaPricerSettings Settings { get; set; }
    public string DataDirectory { get; set; }

    static readonly List<(string Name, string ApiName, Action<CollectiveApiData, ExchangeOverview> Setter)> ExchangeCategories = new()
    {
        ("Currency", "Currency", (d, v) => d.Currency = v),
        ("Forgemarks", "Forgemarks", (d, v) => d.Forgemarks = v),
        ("Breach", "Breach", (d, v) => d.Breach = v),
        ("Delirium", "Delirium", (d, v) => d.Delirium = v),
        ("Essences", "Essences", (d, v) => d.Essences = v),
        ("Runes", "Runes", (d, v) => d.Runes = v),
        ("Ritual", "Ritual", (d, v) => d.Ritual = v),
        ("Fragments", "Fragments", (d, v) => d.Fragments = v),
        ("UncutGems", "UncutGems", (d, v) => d.UncutGems = v),
        ("Abyss", "Abyss", (d, v) => d.Abyss = v),
        ("Expedition", "Expedition", (d, v) => d.Expedition = v),
        ("Verisium", "Verisium", (d, v) => d.Verisium = v),
        ("LineageSupportGems", "LineageSupportGems", (d, v) => d.LineageSupportGems = v),
        ("SoulCores", "SoulCores", (d, v) => d.SoulCores = v),
        ("Idols", "Idols", (d, v) => d.Idols = v),
    };

    static readonly List<(string Name, string ApiName, Action<CollectiveApiData, StashOverview> Setter)> StashCategories = new()
    {
        ("Weapons", "UniqueWeapons", (d, v) => d.Weapons = v),
        ("Armour", "UniqueArmours", (d, v) => d.Armour = v),
        ("Accessories", "UniqueAccessories", (d, v) => d.Accessories = v),
        ("Flasks", "UniqueFlasks", (d, v) => d.Flasks = v),
        ("Jewels", "UniqueJewels", (d, v) => d.Jewels = v),
        ("Charms", "UniqueCharms", (d, v) => d.Charms = v),
        ("SanctumRelics", "UniqueSanctumRelics", (d, v) => d.SanctumRelics = v),
        ("Tablets", "PrecursorTablets", (d, v) => d.Tablets = v),
        ("UniqueTablets", "UniqueTablets", (d, v) => d.UniqueTablets = v),
    };

    internal (CollectiveApiData Primary, CollectiveApiData Fallback) GetPrices()
    {
        var market = _market;
        var prices = _collectedData;
        return (market != null && prices?.League == market.League ? prices : null,
            market?.AllowFallback == true ? _challengeData : null);
    }

    internal bool SelectCharacterLeague(string characterLeague)
    {
        if (_characterLeague == characterLeague)
            return false;

        _characterLeague = characterLeague;
        var league = characterLeague?.Trim();
        var allowFallback = league == StandardLeague;
        if (league?.StartsWith("HC SSF ", StringComparison.Ordinal) == true)
            league = $"HC {league["HC SSF ".Length..]}";
        else if (league?.StartsWith("SSF ", StringComparison.Ordinal) == true)
            league = league["SSF ".Length..];

        var previous = _market;
        if (!IsValidLeague(league))
        {
            _market = null;
            return previous != null;
        }

        if (previous?.League == league && previous.AllowFallback == allowFallback)
            return false;

        _market = new CharacterMarket(league, allowFallback);
        StartDataReload(forceRefresh: false);
        return true;
    }

    private static bool IsValidLeague(string league) =>
        !string.IsNullOrWhiteSpace(league) && league is not "." and not ".." &&
        league.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public void StartDataReload(bool forceRefresh)
    {
        var market = _market;
        if (market == null)
            return;

        if (Interlocked.CompareExchange(ref _updating, 1, 0) != 0)
            return;

        Task.Run(async () =>
        {
            bool IsCurrent() => ReferenceEquals(market, _market);
            var league = market.League;
            try
            {
                if (!IsCurrent())
                    return;

                log($"Gathering data from poe.ninja for {league}.");
                if (market.AllowFallback)
                    _ = RefreshFallbackPrices(market);

                var tryWebFirst = forceRefresh;
                var metadataPath = Path.Join(DataDirectory, league, "meta.json");
                if (!tryWebFirst && Settings.DataSourceSettings.AutoReload)
                {
                    tryWebFirst = await IsLocalCacheStale(metadataPath);
                }

                var newData = await LoadLeagueData(league, tryWebFirst, IsCurrent);
                if (!IsCurrent() || newData == null)
                    return;

                if (newData.Currency?.Core != null || newData.DivineToExaltedRate > 0)
                    _collectedData = newData;

                new FileInfo(metadataPath).Directory?.Create();
                await File.WriteAllTextAsync(metadataPath, JsonConvert.SerializeObject(new LeagueMetadata { LastLoadTime = DateTime.UtcNow }));

                log("Finished Gathering Data from Poe.Ninja.");
            }
            catch (Exception ex)
            {
                DebugWindow.LogError($"Ninja pricer failed to reload data: {ex}");
            }
            finally
            {
                Interlocked.Exchange(ref _updating, 0);
                if (!IsCurrent())
                    StartDataReload(forceRefresh: false);
            }
        });
    }

    private async Task RefreshFallbackPrices(CharacterMarket market)
    {
        if (Interlocked.CompareExchange(ref _refreshingFallback, 1, 0) != 0)
            return;

        bool IsCurrent() => ReferenceEquals(market, _market);
        var started = false;
        try
        {
            if (!IsCurrent() || DateTime.UtcNow < _nextFallbackRefreshUtc)
                return;

            started = true;
            _nextFallbackRefreshUtc = DateTime.UtcNow + FallbackRefreshPeriod;
            var fallbackDirectory = Path.Join(DataDirectory, StandardLeague, "fallback");
            var leagues = await LoadFromWebOrBackup<EconomyLeague[]>(
                Path.Join(fallbackDirectory, "leagues.json"), LeagueListUrl, true, IsCurrent);

            if (leagues == null || !IsCurrent())
                return;

            // The documented economy endpoint lists the current challenge league first.
            var league = leagues.FirstOrDefault();
            if (!IsValidLeague(league?.Id) || league.Id is StandardLeague or "Hardcore" ||
                league.Id.StartsWith("HC ", StringComparison.Ordinal))
            {
                _challengeData = null;
                return;
            }

            if (_challengeData?.League != league.Id)
                _challengeData = null;

            var cacheDirectory = Path.Join(fallbackDirectory, league.Id);
            var leagueTag = string.Concat((league.Name ?? league.Id)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => char.ToUpperInvariant(word[0])));
            var data = await LoadLeagueData(league.Id, false, IsCurrent, cacheDirectory, leagueTag);
            if (IsCurrent() && data != null)
                _challengeData = data;
        }
        catch (Exception ex)
        {
            DebugWindow.LogError($"Ninja pricer failed to reload challenge league prices: {ex}");
        }
        finally
        {
            if (started && !IsCurrent())
                _nextFallbackRefreshUtc = default;
            Interlocked.Exchange(ref _refreshingFallback, 0);

            var current = _market;
            if (!ReferenceEquals(current, market) && current?.AllowFallback == true)
                _ = RefreshFallbackPrices(current);
        }
    }

    private async Task<CollectiveApiData> LoadLeagueData(
        string league, bool tryWebFirst, Func<bool> isCurrent, string fallbackCacheDirectory = null, string leagueTag = null)
    {
        var newData = new CollectiveApiData { League = league, LeagueTag = leagueTag };
        var cacheDirectory = fallbackCacheDirectory ?? Path.Join(DataDirectory, league);

        bool ShouldDownloadFirst(string cacheFile)
        {
            return tryWebFirst || (fallbackCacheDirectory != null &&
                DateTime.UtcNow - File.GetLastWriteTimeUtc(cacheFile) >= FallbackRefreshPeriod);
        }

        // Load exchange (currency) categories
        foreach (var (name, apiName, setter) in ExchangeCategories)
        {
            if (!isCurrent()) return null;
            var cacheFile = Path.Join(cacheDirectory, $"{name}.json");
            var url = GetExchangeLink(league, apiName);

            var data = await LoadFromWebOrBackup<ExchangeOverview>(cacheFile, url, ShouldDownloadFirst(cacheFile), isCurrent);
            if (data != null)
            {
                setter(newData, data);
            }
        }

        // Load stash (unique) categories
        foreach (var (name, apiName, setter) in StashCategories)
        {
            if (!isCurrent()) return null;
            var cacheFile = Path.Join(cacheDirectory, $"{name}.json");
            var url = GetStashLink(league, apiName);

            var data = await LoadFromWebOrBackup<StashOverview>(cacheFile, url, ShouldDownloadFirst(cacheFile), isCurrent);
            if (data != null)
            {
                setter(newData, data);
            }
        }

        SetCurrencyRates(newData);
        return newData;
    }

    private static void SetCurrencyRates(CollectiveApiData data)
    {
        var core = data.Currency?.Core ?? data.Runes?.Core ?? data.Expedition?.Core;
        if (core == null)
            return;

        var exaltedPerPrimary = core.Primary == "exalted" ? 1 : core.Rates?.Exalted ?? 0;
        var currency = data.Currency?.Lines;
        var divine = core.Primary == "divine" ? 1 : currency?.Find(line => line.Id == "divine")?.PrimaryValue ?? 0;
        var chaos = core.Primary == "chaos" ? 1 : currency?.Find(line => line.Id == "chaos")?.PrimaryValue ??
            (core.Rates?.Chaos is > 0 and var chaosRate ? 1 / chaosRate : 0);

        data.DivineToExaltedRate = divine * exaltedPerPrimary;
        data.ChaosToExaltedRate = chaos * exaltedPerPrimary;
    }

    private async Task<bool> IsLocalCacheStale(string metadataPath)
    {
        if (!File.Exists(metadataPath))
            return true;

        try
        {
            var metadata = JsonConvert.DeserializeObject<LeagueMetadata>(await File.ReadAllTextAsync(metadataPath));
            return DateTime.UtcNow - metadata.LastLoadTime > TimeSpan.FromMinutes(Settings.DataSourceSettings.ReloadPeriod);
        }
        catch (Exception ex)
        {
            if (Settings.DebugSettings.EnableDebugLogging)
                log($"Metadata loading failed: {ex}");
            return true;
        }
    }

    private async Task<T> LoadFromWebOrBackup<T>(string backupFile, string url, bool tryWebFirst, Func<bool> isCurrent) where T : class
    {
        var fileName = Path.GetFileName(backupFile);

        if (tryWebFirst && isCurrent())
        {
            var webData = await LoadFromWeb<T>(fileName, url, backupFile);
            if (webData != null) return webData;
        }

        var backupData = await LoadFromBackup<T>(fileName, backupFile);
        if (backupData != null) return backupData;

        if (!tryWebFirst && isCurrent())
        {
            return await LoadFromWeb<T>(fileName, url, backupFile);
        }

        return null;
    }

    private async Task<T> LoadFromWeb<T>(string fileName, string url, string backupFile) where T : class
    {
        try
        {
            if (Settings.DebugSettings.EnableDebugLogging)
                log($"Downloading {fileName}");

            var json = await Utils.DownloadFromUrl(url);
            var data = JsonConvert.DeserializeObject<T>(json);

            if (Settings.DebugSettings.EnableDebugLogging)
                log($"{fileName} downloaded");

            try
            {
                new FileInfo(backupFile).Directory.Create();
                await File.WriteAllTextAsync(backupFile, JsonConvert.SerializeObject(data, Formatting.Indented));
            }
            catch (Exception ex)
            {
                var errorPath = backupFile + ".error";
                new FileInfo(errorPath).Directory.Create();
                await File.WriteAllTextAsync(errorPath, ex.ToString());
                if (Settings.DebugSettings.EnableDebugLogging)
                    log($"{fileName} save failed: {ex}");
            }

            return data;
        }
        catch (Exception ex)
        {
            if (Settings.DebugSettings.EnableDebugLogging)
                log($"{fileName} fresh data download failed: {ex}");
            return null;
        }
    }

    private async Task<T> LoadFromBackup<T>(string fileName, string backupFile) where T : class
    {
        if (File.Exists(backupFile))
        {
            try
            {
                return JsonConvert.DeserializeObject<T>(await File.ReadAllTextAsync(backupFile));
            }
            catch (Exception backupEx)
            {
                if (Settings.DebugSettings.EnableDebugLogging)
                    log($"{fileName} backup data load failed: {backupEx}");
            }
        }
        else if (Settings.DebugSettings.EnableDebugLogging)
        {
            log($"No backup for {fileName}");
        }

        return null;
    }
}
