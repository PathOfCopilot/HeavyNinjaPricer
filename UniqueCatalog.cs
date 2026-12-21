using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NinjaPricer.API.PoeNinja.Models;

namespace NinjaPricer;

// A market snapshot is replaced on refresh or league change. Do not retain entries from an old league.
internal sealed class UniqueCatalog
{
    private static readonly ConditionalWeakTable<StashOverview, UniqueCatalog> Catalogs = new();
    private readonly Dictionary<string, List<StashLine>> _bases = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<StashLine>> _icons = new(StringComparer.OrdinalIgnoreCase);

    internal static UniqueCatalog For(StashOverview data) => Catalogs.GetValue(data, static d => new(d));

    // The internal word and the displayed name differ for some uniques.
    internal static string Name(string value) => value?.Trim().Replace('’', '\'') switch
    {
        "The Immortan" => "The Road Warrior",
        "Kingsguard" => "The Biting Gale",
        "Husk of Dreams" => "Reverie",
        "The Dancing Mirage" => "Vow of Naoma",
        "Horns of Bynden" => "Horns of Brynden",
        "Aerisvane's Wings" => "Pledge of Absolution",
        "Brynabas" => "Byrnabas",
        "Infernoclasp" => "Molten Tenet",
        "Sekhema's Resolve Fire" => "Safrin's Resolve",
        "Sekhema's Resolve Cold" => "Eshtera's Path",
        "Sekhema's Resolve Lightning" => "Zaida's Longevity",
        "Splinter of Loratta" => "Splinter of Lorrata",
        var name => name ?? string.Empty
    };

    internal static string PathKey(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "";
        var key = path.Trim().Replace('\\', '/').TrimStart('/');
        if (key.StartsWith("2DItems/", StringComparison.OrdinalIgnoreCase)) key = "Art/" + key;
        return key.EndsWith(".dds", StringComparison.OrdinalIgnoreCase) ? key : key + ".dds";
    }

    // poe.ninja includes a PoE CDN image URL. Read the local image descriptor only.
    private static string IconKey(string url)
    {
        const string prefix = "/gen/image/";
        int start = url?.IndexOf(prefix, StringComparison.Ordinal) ?? -1;
        if (start < 0) return "";
        start += prefix.Length;
        int end = url.IndexOf('/', start);
        if (end <= start || end - start > 4096) return "";
        try
        {
            var data = url[start..end].Replace('-', '+').Replace('_', '/');
            var bytes = Convert.FromBase64String(data.PadRight((data.Length + 3) / 4 * 4, '='));
            var array = JArray.Parse(Encoding.UTF8.GetString(bytes));
            if (array.Count > 2 && array[2] is JObject obj && obj["f"]?.Type == JTokenType.String &&
                (string)obj["f"] is string path && path.StartsWith("2DItems/", StringComparison.OrdinalIgnoreCase))
                return PathKey(path);
        }
        catch (Exception ex) when (ex is FormatException or JsonException) { }
        return "";
    }

    private UniqueCatalog(StashOverview data)
    {
        foreach (var line in data.Lines ?? [])
        {
            if (line == null || string.IsNullOrWhiteSpace(line.Name) || string.IsNullOrWhiteSpace(line.BaseType)) continue;
            var key = Name(line.BaseType);
            if (!_bases.TryGetValue(key, out var group)) _bases[key] = group = [];
            group.Add(line);
            var art = IconKey(line.Icon);
            if (art.Length == 0) continue;
            if (!_icons.TryGetValue(art, out var entries)) _icons[art] = entries = [];
            entries.Add(line);
        }
    }

    // A single quoted item on a shared base is not proof of identity.
    internal IEnumerable<string> FromIcon(string artKey, string baseName)
    {
        if (!_icons.TryGetValue(artKey, out var entries)) return [];
        var key = Name(baseName);
        return entries.Where(x => string.Equals(Name(x.BaseType), key, StringComparison.OrdinalIgnoreCase))
            .Select(x => Name(x.Name)).Distinct(StringComparer.OrdinalIgnoreCase);
    }

    internal List<StashLine> Quotes(string baseName, string identifiedName, List<string> candidates)
    {
        if (!_bases.TryGetValue(Name(baseName), out var group)) return [];
        var known = Name(identifiedName);
        return group.Where(x => double.IsFinite(x.PrimaryValue) && x.PrimaryValue > 0 &&
            (known.Length > 0 ? string.Equals(Name(x.Name), known, StringComparison.OrdinalIgnoreCase)
                : candidates.Contains(Name(x.Name), StringComparer.OrdinalIgnoreCase))).ToList();
    }
}
