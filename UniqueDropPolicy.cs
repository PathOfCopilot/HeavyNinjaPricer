using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;
using NinjaPricer.Enums;

namespace NinjaPricer;

// Asking prices for specific rolls never enter inventory totals.
internal sealed record RollAsk(string Name, string BaseType, string Condition, double Chaos,
    int Sellers, DateTimeOffset CheckedUtc)
{
    internal bool IsCurrent(DateTimeOffset now) =>
        Sellers >= 3 && double.IsFinite(Chaos) && Chaos > 0 &&
        !string.IsNullOrWhiteSpace(Condition) && CheckedUtc <= now &&
        now - CheckedUtc < TimeSpan.FromHours(48);
}

internal sealed class UniqueDropPolicy
{
    private sealed record FileData(string League, double MinimumChaos, bool? ShowUnpriced, RollAsk[] Samples,
        string[] AlwaysShowBaseTypes, string[] PriceBelowMinimumBaseTypes,
        Dictionary<string, double> ConfirmedAlertsChaos, bool ShowAllKnownUniquePrices);
    private readonly Dictionary<string, double> _confirmedAlerts = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _alwaysShow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _priceBelowMinimum = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Name, string BaseType), RollAsk> _samples = new();
    private readonly string _league;
    private readonly double _minimum;
    private readonly bool _showUnpriced;
    private readonly bool _showAllKnownUniquePrices;

    internal static readonly UniqueDropPolicy Empty = new();
    private UniqueDropPolicy() { }

    private UniqueDropPolicy(FileData data)
    {
        _league = data.League;
        _minimum = data.MinimumChaos;
        _showAllKnownUniquePrices = data.ShowAllKnownUniquePrices;
        _showUnpriced = data.ShowUnpriced ?? true;
        foreach (var baseType in data.AlwaysShowBaseTypes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(baseType)) _alwaysShow.Add(baseType.Trim());
        }
        foreach (var baseType in data.PriceBelowMinimumBaseTypes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(baseType)) _priceBelowMinimum.Add(baseType.Trim());
        }
        foreach (var (baseType, threshold) in data.ConfirmedAlertsChaos ?? [])
        {
            if (!string.IsNullOrWhiteSpace(baseType) && double.IsFinite(threshold) && threshold > 0)
                _confirmedAlerts[baseType.Trim()] = threshold;
        }
        foreach (var ask in data.Samples ?? [])
        {
            if (ask == null || string.IsNullOrWhiteSpace(ask.Name) || string.IsNullOrWhiteSpace(ask.BaseType)
                || !ask.IsCurrent(DateTimeOffset.UtcNow)) continue;
            var key = (UniqueCatalog.Name(ask.Name), UniqueCatalog.Name(ask.BaseType));
            if (!_samples.TryGetValue(key, out var previous) || ask.CheckedUtc > previous.CheckedUtc)
                _samples[key] = ask;
        }
    }

    internal static UniqueDropPolicy Load(string path)
    {
        if (!File.Exists(path)) return Empty;
        var data = JsonConvert.DeserializeObject<FileData>(File.ReadAllText(path));
        if (string.IsNullOrWhiteSpace(data?.League) || !double.IsFinite(data.MinimumChaos) || data.MinimumChaos < 0)
            throw new InvalidDataException("Invalid league or threshold in UniqueRollPrices.json");
        return new(data);
    }

    internal bool Active(string league) => _league != null && _league == league;

    // Null leaves ordinary ground colours and sounds alone. Configured bases need a single
    // identity and the lower market quote, in the active league, without roll estimates.
    internal bool? ConfirmedAlert(CustomItem item, string league, double exaltedPerChaos)
    {
        if (_confirmedAlerts.Count == 0 || !Active(league) || item.BaseName == null ||
            item.Rarity != ExileCore2.Shared.Enums.ItemRarity.Unique ||
            !_confirmedAlerts.TryGetValue(item.BaseName, out var minimum)) return null;

        var price = item.PriceData;
        if (price.FallbackChaosRate.HasValue || !double.IsFinite(exaltedPerChaos) || exaltedPerChaos <= 0 ||
            !double.IsFinite(price.MinChaosValue) || price.MinChaosValue <= 0) return false;

        var name = CurrencySoundCatalog.ResolveUniqueName(item.IsIdentified, item.UniqueName, item.UniqueNameCandidates);
        return !string.IsNullOrWhiteSpace(name) && price.MinChaosValue >= minimum * exaltedPerChaos;
    }

    // Null preserves the normal price thresholds for other items and leagues.
    internal bool? VisibleUniquePrice(CustomItem item, string league)
    {
        if (!_showAllKnownUniquePrices || !Active(league) ||
            item.Rarity != ExileCore2.Shared.Enums.ItemRarity.Unique) return null;
        return item.PriceData.HasUniqueQuote;
    }

    // Alt reveals prices for visible labels without changing the alert decision.
    internal bool PriceBelowMinimum(string league, string baseType, double quote, bool altHeld) =>
        Active(league) && double.IsFinite(quote) && quote > 0 &&
        (altHeld || _priceBelowMinimum.Contains(baseType));

    internal RollAsk Lookup(CustomItem item, string league)
    {
        if (!Active(league) || item.IsCorrupted || item.PriceData.FallbackChaosRate.HasValue) return null;
        var name = UniqueCatalog.Name(item.UniqueName);
        if (name.Length == 0 && item.UniqueNameCandidates.Count == 1)
            name = UniqueCatalog.Name(item.UniqueNameCandidates[0]);
        return _samples.GetValueOrDefault((name, UniqueCatalog.Name(item.BaseName)));
    }

    internal bool Show(string league, double exalted, double chaosRate, RollAsk ask, ItemTypes type, string baseType)
    {
        if (type == ItemTypes.UniqueTablet) return true;
        if (!Active(league) || _minimum == 0 || !double.IsFinite(chaosRate) || chaosRate <= 0) return true;
        if (_alwaysShow.Contains(baseType)) return true;
        var potential = ask != null && ask.IsCurrent(DateTimeOffset.UtcNow) ? ask.Chaos : 0;
        if (!double.IsFinite(exalted) || exalted <= 0) return _showUnpriced || Math.Round(potential, 2) >= _minimum;
        return Math.Round(Math.Max(exalted / chaosRate, potential), 2) >= _minimum;
    }
}
