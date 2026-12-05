using System;
using System.Collections.Generic;
using System.IO;

namespace NinjaPricer;

internal static class CurrencySoundCatalog
{
    internal const string DirectoryName = "CurrencySounds";

    internal static Dictionary<string, string> Load(string directory)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directory)) return files;

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        foreach (var path in Directory.EnumerateFiles(directory, "*.wav", options))
            files.TryAdd(Path.GetFileNameWithoutExtension(path), path);

        return files;
    }

    internal static bool MeetsPriceThreshold(double priceExalted, bool isFallback, int thresholdExalted)
    {
        return !isFallback && double.IsFinite(priceExalted) && priceExalted > 0 && priceExalted >= thresholdExalted;
    }

    internal static bool ShouldPlayDefaultSound(bool currencyAlertsEnabled, bool hasCurrencySounds, bool playDefaultWithCurrencySounds)
    {
        return !currencyAlertsEnabled || !hasCurrencySounds || playDefaultWithCurrencySounds;
    }

    internal static string Find(IReadOnlyDictionary<string, string> files, string baseName)
    {
        if (string.IsNullOrEmpty(baseName)) return null;
        if (files.TryGetValue(baseName, out var path)) return path;

        // Windows file names use a dash in place of a colon in the game's item name.
        return baseName.Contains(':') ? files.GetValueOrDefault(baseName.Replace(":", " -")) : null;
    }
}
