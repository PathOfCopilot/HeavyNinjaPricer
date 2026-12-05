using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;

namespace NinjaPricer;

internal static class CurrencySoundCatalog
{
    internal const string DirectoryName = "CurrencySounds";
    internal const string EmbeddedPackName = "CurrencySounds.zip";
    internal const string UniqueDirectoryName = "UniqueSounds";
    internal const string EmbeddedUniquePackName = "UniqueSounds.zip";

    internal static void RestoreMissingSounds(string directory, Stream pack)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory)) + Path.DirectorySeparatorChar;
        using var archive = new ZipArchive(pack, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in archive.Entries)
        {
            if (!entry.Name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) continue;

            var destination = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!destination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Invalid currency sound location: {entry.FullName}");
            if (File.Exists(destination)) continue;

            var parent = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(parent);
            var temporary = Path.Combine(parent, $"{Guid.NewGuid():N}.tmp");
            try
            {
                using (var input = entry.Open())
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    input.CopyTo(output);

                try
                {
                    File.Move(temporary, destination);
                }
                catch (IOException) when (File.Exists(destination))
                {
                    // Another reload or the user already supplied the sound.
                }
            }
            finally
            {
                File.Delete(temporary);
            }
        }
    }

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

    internal static string ResolveUniqueName(bool identified, string identifiedName, IReadOnlyList<string> candidates)
    {
        return identified ? identifiedName : candidates is { Count: 1 } ? candidates[0] : null;
    }

    internal static string Find(IReadOnlyDictionary<string, string> files, string baseName)
    {
        if (string.IsNullOrEmpty(baseName)) return null;
        if (files.TryGetValue(baseName, out var path)) return path;

        // Windows file names use a dash in place of a colon in the game's item name.
        return baseName.Contains(':') ? files.GetValueOrDefault(baseName.Replace(":", " -")) : null;
    }
}
