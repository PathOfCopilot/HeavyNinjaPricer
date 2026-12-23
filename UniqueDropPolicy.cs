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
        string[] AlwaysShowBaseTypes, string[] PriceBelowMinimumBaseTypes);
    private readonly HashSet<string> _alwaysShow = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _priceBelowMinimum = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string Name, string BaseType), RollAsk> _samples = new();
    private readonly string _league;
    private readonly double _minimum;
    private readonly bool _showUnpriced;

    internal static readonly UniqueDropPolicy Empty = new();
    private UniqueDropPolicy() { }

    private UniqueDropPolicy(FileData data)
    {
        _league = data.League;
        _minimum = data.MinimumChaos;
        _showUnpriced = data.ShowUnpriced ?? true;
        foreach (var baseType in data.AlwaysShowBaseTypes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(baseType)) _alwaysShow.Add(baseType.Trim());
        }
        foreach (var baseType in data.PriceBelowMinimumBaseTypes ?? [])
        {
            if (!string.IsNullOrWhiteSpace(baseType)) _priceBelowMinimum.Add(baseType.Trim());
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
