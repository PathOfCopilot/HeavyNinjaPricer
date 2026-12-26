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
using NinjaPricer.Enums;
using CollectiveApiData = NinjaPricer.API.PoeNinja.CollectiveApiData;

namespace NinjaPricer;

public partial class NinjaPricer : BaseSettingsPlugin<NinjaPricerSettings>
{
    private string NinjaDirectory;
    private CollectiveApiData CollectedData => _downloader.GetPrices().Primary;
    private const string CustomUniqueArtMappingPath = "uniqueArtMapping.json";
    private const string DefaultUniqueArtMappingPath = "uniqueArtMapping.default.json";
    internal const string DefaultWav = "default.wav";
    private int _updating;
    public Dictionary<string, List<string>> UniqueArtMapping = new Dictionary<string, List<string>>();
    private readonly DataDownloader _downloader = new DataDownloader();
    private Dictionary<string, string> _soundFiles = [];
    private Dictionary<string, string> _currencySoundFiles = [];
    private Dictionary<string, string> _uniqueSoundFiles = [];
    private DropSoundQueue _dropSounds;
    private UniqueDropPolicy _uniqueDrops = UniqueDropPolicy.Empty;

    private void LoadUniqueDrops()
    {
        try { _uniqueDrops = UniqueDropPolicy.Load(Path.Join(ConfigDirectory, "UniqueRollPrices.json")); }
        catch (Exception ex) { LogError($"Unable to read unique drop settings: {ex.Message}"); }
    }

    private bool ShowUniqueDrop(CustomItem item)
    {
        if (item.Rarity != ExileCore2.Shared.Enums.ItemRarity.Unique || item.PriceData.FallbackChaosRate.HasValue ||
            Settings.ValuationDisablingSettings.IsValuationDisabled(item.ItemType)) return true;
        return _uniqueDrops.Show(_downloader.ActiveLeague, item.PriceData.MaxChaosValue, ChaosPrice,
            item.PriceData.RollReference, item.ItemType, item.BaseName);
    }

    public override bool Initialise()
    {
        _downloader.DataDirectory = Path.Join(DirectoryFullName, "poescoutdata");
        _downloader.Settings = Settings;
        _downloader.log = LogMessage;
        NinjaDirectory = Path.Join(DirectoryFullName, "NinjaData");
        Directory.CreateDirectory(NinjaDirectory);
        LoadUniqueDrops();

        SyncCurrentLeague();

        Settings.DataSourceSettings.ReloadPrices.OnPressed += () =>
        {
            LoadUniqueDrops();
            SyncCurrentLeague();
            _downloader.StartDataReload(forceRefresh: true);
        };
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
        UniqueArtMapping = GetUniqueArtMapping();
        CustomItem.InitCustomItem(this);
        GameController.PluginBridge.SaveMethod("NinjaPrice.ShowUniqueDrop", (Entity e) =>
        {
            if (!Settings.Enable.Value || !_uniqueDrops.Active(_downloader.ActiveLeague)) return true;
            var item = new CustomItem(e, null);
            GetValue(item);
            return ShowUniqueDrop(item);
        });
        Settings.DebugSettings.ResetInspectedItem.OnPressed += () =>
        {
            _inspectedItem = null;
        };
        GameController.PluginBridge.SaveMethod("NinjaPrice.GetValue", (Entity e) =>
        {
            SyncCurrentLeague();
            var customItem = new CustomItem(e, null);
            GetValue(customItem);
            return customItem.PriceData.MinChaosValue;
        });
        GameController.PluginBridge.SaveMethod("NinjaPrice.GetUniqueQuote",
            (Func<Entity, (double MinEx, double MaxEx)?>)GetUniqueQuote);
        GameController.PluginBridge.SaveMethod("NinjaPrice.GetBaseItemTypeValue", (BaseItemType baseItemType) =>
        {
            SyncCurrentLeague();
            var customItem = new CustomItem(baseItemType);
            GetValue(customItem);
            return customItem.PriceData.MinChaosValue;
        });

        GameController.PluginBridge.SaveMethod("NinjaPrice.GetRunestoneRewardQuote",
            (Func<BaseItemType, (double? ExaltedValue, bool IsLeague)>)GetRunestoneRewardQuote);

        _dropSounds = new DropSoundQueue(message => LogError(message));
        Settings.SoundNotificationSettings.ThresholdCurrency.DrawDelegate = () =>
        {
            ImGui.SameLine();
            ImGui.TextUnformatted(Settings.VisualPriceSettings.ShowPricesInChaos ? "(Chaos)" : "(Exalted)");
        };
        Settings.SoundNotificationSettings.Enabled.OnValueChanged += (_, _) =>
        {
            if (!Settings.SoundNotificationSettings.Enabled.Value)
                _dropSounds.ClearPending();
        };
        Settings.Enable.OnValueChanged += (_, _) =>
        {
            if (!Settings.Enable.Value)
                _dropSounds.ClearPending();
        };
        Settings.SoundNotificationSettings.ResetEntityNotificationFlags.OnPressed += () =>
        {
            _dropSounds.ClearPending();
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

    public override void Dispose()
    {
        _dropSounds?.Dispose();
        base.Dispose();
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
        // Named alerts are scoped to the instance, which can survive a refresh or a portal trip.
        UniqueArtMapping = GetUniqueArtMapping();
        SyncCurrentLeague();
    }

    // Unlike GetValue, a missing quote must not look like a known zero.
    // Keep both ends of a shared-art price range, in the active market only.
    private (double MinEx, double MaxEx)? GetUniqueQuote(Entity entity)
    {
        if (entity == null || !Settings.Enable.Value) return null;
        SyncCurrentLeague();
        var item = new CustomItem(entity, null);
        if (item.Rarity != ExileCore2.Shared.Enums.ItemRarity.Unique) return null;
        GetValue(item);
        var price = item.PriceData;
        return price.HasUniqueQuote ? (price.MinChaosValue, price.MaxChaosValue) : null;
    }

    private void SyncCurrentLeague()
    {
        var game = GameController?.Game;
        var characterLeague = game is { IsInGameState: true } or { IsEscapeState: true }
            ? GameController.IngameState?.ServerData?.League
            : null;
        if (!_downloader.SelectCharacterLeague(characterLeague))
            return;

        _inspectedItem = null;
        FormattedItemList.Clear();
        FormattedInventoryItemList.Clear();
        ItemsToDrawList.Clear();
        InventoryItemsToDrawList.Clear();
    }

    private Dictionary<string, List<string>> GetUniqueArtMapping()
    {
        var mapping = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var excluded = Settings.UniqueIdentificationSettings.ExcludedUniques.Content
            .Select(c => UniqueCatalog.Name(c.Value)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void FillMissing(Dictionary<string, List<string>> source)
        {
            if (source == null) return;
            foreach (var (art, names) in source)
            {
                var key = UniqueCatalog.PathKey(art);
                if (key.Length == 0 || mapping.ContainsKey(key) || names == null) continue;
                var clean = names.Select(UniqueCatalog.Name).Where(s => s.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (clean.Count > 0)
                    mapping.Add(key, clean.Where(name => !excluded.Contains(name)).ToList());
            }
        }

        if (!Settings.UniqueIdentificationSettings.IgnoreGameUniqueArtMapping)
        {
            try { FillMissing(GetGameFileUniqueArtMapping()); }
            catch (Exception ex) { LogError($"Unable to read game art mapping: {ex.Message}"); }
        }

        var customFilePath = Path.Join(DirectoryFullName, CustomUniqueArtMappingPath);
        if (File.Exists(customFilePath))
        {
            try
            {
                FillMissing(JsonConvert.DeserializeObject<Dictionary<string, List<string>>>(File.ReadAllText(customFilePath)));
            }
            catch (Exception ex)
            {
                LogError($"Unable to load custom art mapping: {ex}");
            }
        }

        FillMissing(GetEmbeddedUniqueArtMapping());
        return mapping;
    }

    internal List<string> ResolveUniqueArt(string path, string baseName, ItemTypes type)
    {
        var key = UniqueCatalog.PathKey(path);
        if (key.Length == 0) return [];
        if (UniqueArtMapping.TryGetValue(key, out var names))
            return names.Where(x => !x.StartsWith("Replica ", StringComparison.OrdinalIgnoreCase)).ToList();

        // New art may already have a quote before the next bundled catalog update.
        if (CollectedData is not { } data || GetMatchingUniqueData(data, type) is not { Lines: not null } feed)
            return [];
        return UniqueCatalog.For(feed).FromIcon(key, baseName)
            .Where(x => !x.StartsWith("Replica ", StringComparison.OrdinalIgnoreCase))
            .Except(Settings.UniqueIdentificationSettings.ExcludedUniques.Content.Select(c => UniqueCatalog.Name(c.Value)),
                StringComparer.OrdinalIgnoreCase).ToList();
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

}
