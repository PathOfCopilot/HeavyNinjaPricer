using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace NinjaPricer;

internal static class CurrencySoundCatalog
{
    internal const string DirectoryName = "CurrencySounds";
    internal const string EmbeddedPackName = "CurrencySounds.zip";
    internal const string UniqueDirectoryName = "UniqueSounds";
    internal const string EmbeddedUniquePackName = "UniqueSounds.zip";

    private static readonly (string OldName, string NewName)[] CurrencyFolderRenames =
    [
        ("Abyss - Kosci", "Abyss"),
        ("Breach - Katalizatory", "Breach"),
        ("Delirium - Liquid Emotions", "Delirium"),
        ("Esencje", "Essences"),
        ("Fragmenty", "Fragments"),
        ("Idole", "Idols"),
        ("Podstawowe waluty", "Currency"),
        ("Pozostale waluty", "Currency"),
        ("Ritual - Omeny", "Ritual"),
        ("Runy", "Runes"),
        ("Soul Cores", "SoulCores"),
        ("Tablety", "Tablets"),
    ];

    internal static void MigrateCurrencyFolders(string directory)
    {
        var conflicts = Path.Join(Path.GetDirectoryName(directory), "SoundConflicts");
        foreach (var (oldName, newName) in CurrencyFolderRenames)
        {
            var oldPath = Path.Join(directory, oldName);
            if (Directory.Exists(oldPath))
                MoveSoundFolder(oldPath, Path.Join(directory, newName), Path.Join(conflicts, newName));
        }
    }

    private static void MoveSoundFolder(string source, string destination, string conflicts)
    {
        if (File.GetAttributes(source).HasFlag(FileAttributes.ReparsePoint)) return;
        if (!Path.Exists(destination))
        {
            Directory.Move(source, destination);
            return;
        }

        if (!Directory.Exists(destination) || File.GetAttributes(destination).HasFlag(FileAttributes.ReparsePoint))
        {
            Directory.Move(source, GetAvailableConflictPath(conflicts));
            return;
        }

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            var target = Path.Join(destination, name);
            File.Move(file, Path.Exists(target) ? GetAvailableConflictPath(Path.Join(conflicts, name)) : target);
        }

        foreach (var folder in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(folder);
            MoveSoundFolder(folder, Path.Join(destination, name), Path.Join(conflicts, name));
        }

        if (!Directory.EnumerateFileSystemEntries(source).Any())
            Directory.Delete(source);
    }

    private static string GetAvailableConflictPath(string path)
    {
        var parent = Path.GetDirectoryName(path);
        Directory.CreateDirectory(parent);
        var candidate = path;
        var name = Path.GetFileNameWithoutExtension(path);
        var extension = Path.GetExtension(path);
        for (var index = 2; Path.Exists(candidate); index++)
            candidate = Path.Join(parent, $"{name}{index}{extension}");

        return candidate;
    }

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

    internal static bool MeetsPriceThreshold(double displayValue, int threshold)
    {
        // Converting an exact stack back to Chaos can yield e.g. 49.99999999999999.
        return double.IsFinite(displayValue) && displayValue > 0 && Math.Round(displayValue, 9) >= threshold;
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
