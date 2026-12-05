using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using ExileCore2;
using ExileCore2.PoEMemory.MemoryObjects;
using ExileCore2.PoEMemory.Models;
using Newtonsoft.Json;
using NinjaPricer.API.PoeNinja;
using NinjaPricer.API.PoeNinja.Models;
using CollectiveApiData = NinjaPricer.API.PoeNinja.CollectiveApiData;

namespace NinjaPricer;

public partial class NinjaPricer : BaseSettingsPlugin<NinjaPricerSettings>
{
    private string NinjaDirectory;
    private CollectiveApiData CollectedData
    {
        get
        {
            var prices = _downloader.CollectedData;
            return prices?.League == Settings.DataSourceSettings.League.Value ? prices : null;
        }
    }
    private const string CustomUniqueArtMappingPath = "uniqueArtMapping.json";
    private const string DefaultUniqueArtMappingPath = "uniqueArtMapping.default.json";
    internal const string DefaultWav = "default.wav";
    private int _updating;
    public Dictionary<string, List<string>> UniqueArtMapping = new Dictionary<string, List<string>>();
    private readonly DataDownloader _downloader = new DataDownloader();
    private Dictionary<string, string> _soundFiles = [];
    private Dictionary<string, string> _currencySoundFiles = [];
    private Dictionary<string, string> _uniqueSoundFiles = [];

    public override bool Initialise()
    {
        _downloader.DataDirectory = Path.Join(DirectoryFullName, "poescoutdata");
        _downloader.Settings = Settings;
        _downloader.log = LogMessage;
        NinjaDirectory = Path.Join(DirectoryFullName, "NinjaData");
        Directory.CreateDirectory(NinjaDirectory);

        UpdateLeagueList();
        SyncCurrentLeague(reloadPrices: false);
        _downloader.StartDataReload(Settings.DataSourceSettings.League.Value, false);

        Settings.DataSourceSettings.ReloadPrices.OnPressed += () => _downloader.StartDataReload(Settings.DataSourceSettings.League.Value, true);
        Settings.UniqueIdentificationSettings.RebuildUniqueItemArtMappingBackup.OnPressed += () =>
        {
            var mapping = GetGameFileUniqueArtMapping();
            if (mapping != null)
            {
                File.WriteAllText(Path.Join(DirectoryFullName, CustomUniqueArtMappingPath), JsonConvert.SerializeObject(mapping, Formatting.Indented));
            }
        };
        Settings.UniqueIdentificationSettings.IgnoreGameUniqueArtMapping.OnValueChanged += (_, _) =>
        {
            UniqueArtMapping = GetUniqueArtMapping();
        };
        Settings.DataSourceSettings.SyncCurrentLeague.OnValueChanged += (_, _) => SyncCurrentLeague();
        CustomItem.InitCustomItem(this);
        Settings.DebugSettings.ResetInspectedItem.OnPressed += () =>
        {
            _inspectedItem = null;
        };
        GameController.PluginBridge.SaveMethod("NinjaPrice.GetValue", (Entity e) =>
        {
            var customItem = new CustomItem(e, null);
            GetValue(customItem);
            return customItem.PriceData.MinChaosValue;
        });
        GameController.PluginBridge.SaveMethod("NinjaPrice.GetBaseItemTypeValue", (BaseItemType baseItemType) =>
        {
            var customItem = new CustomItem(baseItemType);
            GetValue(customItem);
            return customItem.PriceData.MinChaosValue;
        });

        GameController.PluginBridge.SaveMethod("NinjaPrice.GetRunestoneRewardQuote",
            (Func<BaseItemType, (double? ExaltedValue, bool IsLeague)>)GetRunestoneRewardQuote);

        Settings.SoundNotificationSettings.ResetEntityNotificationFlags.OnPressed += () =>
        {
            _soundPlayedTracker.Clear();
            _namedSoundPlayedTracker.Clear();
        };
        Settings.SoundNotificationSettings.OpenConfigDirectory.OnPressed += () =>
        {
            Process.Start("explorer.exe", ConfigDirectory);
        };
        Settings.SoundNotificationSettings.ReloadSoundList.OnPressed += ReloadSoundList;
        ReloadSoundList();

        return true;
    }

    private void ReloadSoundList()
    {
        Directory.CreateDirectory(ConfigDirectory);
        var defaultFilePath = Path.Join(ConfigDirectory, DefaultWav);
        if (!File.Exists(defaultFilePath))
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(DefaultWav);
            using var file = File.OpenWrite(defaultFilePath);
            stream.CopyTo(file);
        }

        _soundFiles = Directory.EnumerateFiles(ConfigDirectory, "*.wav")
            .Select(x => (Path.GetFileNameWithoutExtension(x), x))
            .DistinctBy(x => x.Item1, StringComparer.InvariantCultureIgnoreCase)
            .ToDictionary(x => x.Item1, x => x.x, StringComparer.InvariantCultureIgnoreCase);

        _currencySoundFiles = ReloadEmbeddedSounds(
            CurrencySoundCatalog.DirectoryName, CurrencySoundCatalog.EmbeddedPackName, _currencySoundFiles);
        _uniqueSoundFiles = ReloadEmbeddedSounds(
            CurrencySoundCatalog.UniqueDirectoryName, CurrencySoundCatalog.EmbeddedUniquePackName, _uniqueSoundFiles);
    }

    private Dictionary<string, string> ReloadEmbeddedSounds(
        string directoryName, string resourceName, Dictionary<string, string> previousFiles)
    {
        var directory = Path.Join(ConfigDirectory, directoryName);
        try
        {
            if (directoryName == CurrencySoundCatalog.DirectoryName)
                CurrencySoundCatalog.MigrateCurrencyFolders(directory);

            using var pack = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
                             ?? throw new InvalidDataException($"The embedded sound pack {resourceName} is missing.");
            CurrencySoundCatalog.RestoreMissingSounds(directory, pack);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            LogError($"Unable to restore missing sounds in {directoryName}: {ex.Message}");
        }

        try
        {
            return CurrencySoundCatalog.Load(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogError($"Unable to reload sounds in {directoryName}: {ex.Message}");
            return previousFiles;
        }
    }

    public override void AreaChange(AreaInstance area)
    {
        _inspectedItem = null;
        _soundPlayedTracker.Clear();
        _namedSoundPlayedTracker.Clear();
        UniqueArtMapping = GetUniqueArtMapping();
        SyncCurrentLeague();
    }

    private void SyncCurrentLeague(bool reloadPrices = true)
    {
        if (Settings.DataSourceSettings.SyncCurrentLeague)
        {
            var playerLeague = PlayerLeague;
            if (playerLeague != null)
            {
                if (!Settings.DataSourceSettings.League.Values.Contains(playerLeague))
                {
                    Settings.DataSourceSettings.League.Values.Add(playerLeague);
                }

                if (Settings.DataSourceSettings.League.Value != playerLeague)
                {
                    Settings.DataSourceSettings.League.Value = playerLeague;
                    FormattedItemList.Clear();
                    FormattedInventoryItemList.Clear();
                    if (reloadPrices)
                        _downloader.StartDataReload(playerLeague, false);
                }
            }
        }
    }

    private Dictionary<string, List<string>> GetUniqueArtMapping()
    {
        Dictionary<string, List<string>> mapping = null;
        if (!Settings.UniqueIdentificationSettings.IgnoreGameUniqueArtMapping &&
            GameController.Files.UniqueItemDescriptions.EntriesList.Count != 0 &&
            GameController.Files.ItemVisualIdentities.EntriesList.Count != 0)
        {
            mapping = GetGameFileUniqueArtMapping();
        }

        var customFilePath = Path.Join(DirectoryFullName, CustomUniqueArtMappingPath);
        if (File.Exists(customFilePath))
        {
            try
            {
                mapping ??= JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(File.ReadAllText(customFilePath));
            }
            catch (Exception ex)
            {
                LogError($"Unable to load custom art mapping: {ex}");
            }
        }

        mapping ??= GetEmbeddedUniqueArtMapping();
        mapping ??= [];
        return mapping.ToDictionary(x => x.Key, x =>
            x.Value.Select(str => str.Replace('’', '\''))
            .Except(Settings.UniqueIdentificationSettings.ExcludedUniques.Content.Select(c => c.Value), 
                StringComparer.InvariantCultureIgnoreCase)
            .ToList());
    }

    private Dictionary<string, List<string>> GetEmbeddedUniqueArtMapping()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(DefaultUniqueArtMappingPath);
            if (stream == null)
            {
                if (Settings.DebugSettings.EnableDebugLogging)
                {
                    LogMessage($"Embedded stream {DefaultUniqueArtMappingPath} is missing");
                }

                return null;
            }

            using var reader = new StreamReader(stream);
            var content = reader.ReadToEnd();
            return JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(content);
        }
        catch (Exception ex)
        {
            LogError($"Unable to load embedded art mapping: {ex}");
            return null;
        }
    }

    private Dictionary<string, List<string>> GetGameFileUniqueArtMapping()
    {
        GameController.Files.UniqueItemDescriptions.ReloadIfEmptyOrZero();

        return GameController.Files.ItemVisualIdentities.EntriesList.Where(x => x.ArtPath != null)
            .GroupJoin(GameController.Files.UniqueItemDescriptions.EntriesList.Where(x => x.ItemVisualIdentity != null),
                x => x,
                x => x.ItemVisualIdentity, (ivi, descriptions) => (ivi.ArtPath, descriptions: descriptions.ToList()))
            .GroupBy(x => x.ArtPath, x => x.descriptions)
            .Select(x => (x.Key, Names: x
                .SelectMany(items => items)
                .Select(item => item.UniqueName?.Text)
                .Where(name => name != null)
                .Distinct()
                .ToList()))
            .Where(x => x.Names.Any())
            .ToDictionary(x => x.Key, x => x.Names);
    }

    private void UpdateLeagueList()
    {
        var leagueList = new HashSet<string>(StringComparer.InvariantCultureIgnoreCase);
        var playerLeague = PlayerLeague;
        if (playerLeague != null)
        {
            leagueList.Add(playerLeague);
        }

        try
        {
            var leagueListFromUrl = Utils.DownloadFromUrl("https://poe.ninja/poe2/api/data/index-state").Result;
            var leagueData = JsonConvert.DeserializeObject<LeagueRoot>(leagueListFromUrl);
            leagueList.UnionWith(leagueData.economyLeagues.Select(league => league.name));
        }
        catch (Exception ex)
        {
            LogError($"Failed to download the league list: {ex}");
        }

        leagueList.Add("Standard");
        leagueList.Add("Hardcore");

        if (!leagueList.Contains(Settings.DataSourceSettings.League.Value))
        {
            Settings.DataSourceSettings.League.Value = leagueList.MaxBy(x => x == playerLeague);
        }

        Settings.DataSourceSettings.League.SetListValues(leagueList.ToList());
    }

    private string PlayerLeague
    {
        get
        {
            var playerLeague = GameController.IngameState.ServerData.League;
            if (string.IsNullOrWhiteSpace(playerLeague))
            {
                playerLeague = null;
            }
            else
            {
                if (playerLeague.StartsWith("HC SSF "))
                {
                    playerLeague = $"HC {playerLeague["HC SSF ".Length..]}";
                }
                else if (playerLeague.StartsWith("SSF "))
                {
                    playerLeague = playerLeague["SSF ".Length..];
                }
            }

            return playerLeague;
        }
    }
}
