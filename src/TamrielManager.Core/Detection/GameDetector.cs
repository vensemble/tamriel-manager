using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;

namespace TamrielManager.Core.Detection;

/// <summary>Finds SE/AE installations through Steam libraries, GOG, Epic and the Bethesda registry key.</summary>
public static partial class GameDetector
{
    [GeneratedRegex("\"(?<k>[^\"]+)\"\\s+\"(?<v>[^\"]*)\"")] private static partial Regex VdfPair();

    public static IReadOnlyList<GameInstall> DetectAll()
    {
        var found = new Dictionary<string, GameInstall>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, store) in Candidates())
        {
            try
            {
                var full = Path.GetFullPath(path).TrimEnd('\\');
                if (!found.ContainsKey(full) && Inspect(full, store) is { } g) found[full] = g;
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            { Log.Warn($"Skipping candidate game path '{path}': {e.Message}"); }
        }
        return found.Values.ToList();
    }

    private static IEnumerable<(string, string)> Candidates()
    {
        foreach (var lib in SteamLibraries())
        {
            var manifest = Path.Combine(lib, "steamapps", "appmanifest_489830.acf");
            var dir = File.Exists(manifest)
                ? VdfPair().Matches(File.ReadAllText(manifest)).FirstOrDefault(m => m.Groups["k"].Value == "installdir")?.Groups["v"].Value
                : null;
            yield return (Path.Combine(lib, "steamapps", "common", dir ?? "Skyrim Special Edition"), "Steam");
        }
        foreach (var id in new[] { "1711230643", "1801825368", "1162721350" })
            if (Reg(RegistryHive.LocalMachine, $@"SOFTWARE\GOG.com\Games\{id}", "path") is { Length: > 0 } gog) yield return (gog, "GOG");
        var epic = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
        if (Directory.Exists(epic))
            foreach (var item in Directory.EnumerateFiles(epic, "*.item"))
            {
                string? loc = null;
                try
                {
                    using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(item));
                    if (d.RootElement.TryGetProperty("InstallLocation", out var l)) loc = l.GetString();
                }
                catch (System.Text.Json.JsonException) { }
                if (loc is not null && File.Exists(Path.Combine(loc, "SkyrimSE.exe"))) yield return (loc, "Epic");
            }
        if (Reg(RegistryHive.LocalMachine, @"SOFTWARE\Bethesda Softworks\Skyrim Special Edition", "Installed Path") is { Length: > 0 } beth)
            yield return (beth, "Registry");
    }

    public static IReadOnlyList<string> SteamLibraries()
    {
        var steam = Reg(RegistryHive.CurrentUser, @"Software\Valve\Steam", "SteamPath") ?? Reg(RegistryHive.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");
        if (string.IsNullOrWhiteSpace(steam)) return [];
        steam = steam.Replace('/', '\\');
        var libs = new List<string> { steam };
        var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
        if (File.Exists(vdf))
            libs.AddRange(VdfPair().Matches(File.ReadAllText(vdf)).Where(m => m.Groups["k"].Value == "path").Select(m => m.Groups["v"].Value.Replace(@"\\", @"\")));
        return libs.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? Reg(RegistryHive hive, string key, string value)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            try
            {
                using var b = RegistryKey.OpenBaseKey(hive, view); using var k = b.OpenSubKey(key);
                if (k?.GetValue(value) is string { Length: > 0 } s) return s;
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>Validates a folder and reads its metadata. Returns null when it is not a usable SE/AE installation.</summary>
    public static GameInstall? Inspect(string root, string store = "Manual", string? localAppData = null, string? documents = null)
    {
        var exe = Path.Combine(root, "SkyrimSE.exe");
        if (!File.Exists(exe) || !Directory.Exists(Path.Combine(root, "Data"))) return null;
        var v = FileVersionInfo.GetVersionInfo(exe);
        var version = new Version(v.ProductMajorPart, v.ProductMinorPart, v.ProductBuildPart, v.ProductPrivatePart);
        if (version.Major == 0) version = new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
        var folder = store switch { "GOG" => "Skyrim Special Edition GOG", "Epic" => "Skyrim Special Edition EPIC", _ => "Skyrim Special Edition" };
        var docs = documents ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "My Games", folder);
        var ccc = Path.Combine(root, "Skyrim.ccc");
        var cccList = File.Exists(ccc) ? File.ReadAllLines(ccc).Select(l => l.Trim()).Where(l => l.Length > 0).ToArray() : [];
        var data = Path.Combine(root, "Data");
        var ini = IniFile.Load(Path.Combine(docs, "Skyrim.ini"));
        var defaults = IniFile.Load(Path.Combine(root, "Skyrim_Default.ini"));
        string? Get(string s, string k) => ini.Get(s, k) ?? defaults.Get(s, k);
        var archives = new[] { "sResourceArchiveList", "sResourceArchiveList2" }
            .SelectMany(k => (Get("Archive", k) ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToArray();
        return new GameInstall
        {
            RootPath = root, Version = version, Store = store, DocumentsPath = docs,
            LocalAppDataPath = localAppData ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), folder),
            Language = (Get("General", "sLanguage") ?? "ENGLISH").ToUpperInvariant(),
            IniArchives = archives, CccPlugins = cccList,
            CreationClubPlugins = cccList.Count(p => p.StartsWith("cc", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(data, p)))
        };
    }
}
