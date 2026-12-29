using System.Collections.Concurrent;
using System.Security.Cryptography;
using TamrielManager.Core.Archives;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;

namespace TamrielManager.Core.Conflicts;

public static class OfficialContent
{
    /// <summary>True for files shipped by Bethesda. These are never deployed over, moved or deleted.</summary>
    public static bool IsOfficialFile(GameInstall g, string rel)
    {
        if (rel.StartsWith("Video\\", StringComparison.OrdinalIgnoreCase)) return Path.GetFileName(rel).Equals("BGS_Logo.bik", StringComparison.OrdinalIgnoreCase);
        if (rel.Contains('\\')) return false;
        var ci = StringComparison.OrdinalIgnoreCase; var ext = Path.GetExtension(rel);
        if (LoadOrder.IsPluginFile(rel)) return LoadOrder.ImplicitOrder(g).Contains(rel, StringComparer.OrdinalIgnoreCase);
        if (!ext.Equals(".bsa", ci)) return false;
        var b = Path.GetFileNameWithoutExtension(rel);
        return b.StartsWith("Skyrim - ", ci) || b.Equals("MarketplaceTextures", ci) || LoadOrder.ImplicitOrder(g).Any(p => ArchiveBelongsTo(b, p));
    }
    /// <summary>SE loads "Plugin.bsa" and "Plugin - Textures.bsa" next to Plugin.es*.</summary>
    public static bool ArchiveBelongsTo(string archiveBase, string plugin)
    {
        var p = Path.GetFileNameWithoutExtension(plugin);
        return archiveBase.Equals(p, StringComparison.OrdinalIgnoreCase) || archiveBase.Equals(p + " - Textures", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A container of files: a mod's loose files or one archive. Higher Rank wins.</summary>
public sealed class FileSource
{
    public required ModEntry Mod { get; init; }
    public string? ArchivePath { get; init; }
    public string? ArchiveName => ArchivePath is null ? null : Path.GetFileName(ArchivePath);
    /// <summary>False when the archive exists but the engine never opens it (no active plugin of the same name).</summary>
    public bool Loaded { get; init; } = true;
    public int Rank { get; set; }
    public string? Problem { get; init; }
    public string Label => ArchivePath is null ? Mod.Name : $"{Mod.Name} › {ArchiveName}";
}
/// <summary>One copy of a file. Archived sizes are looked up only when something asks for them.</summary>
public sealed class FileProvider(FileSource source, string path, long size, GameArchive? archive = null)
{
    private long? _size = archive is null ? size : null;
    public FileSource Source => source; public string Path => path; public long Size => _size ??= archive!.SizeOf(path);
    public ModEntry Mod => Source.Mod;
    public bool IsGame => Mod.Kind == ModKind.Game;
    public string Container => Source.ArchiveName ?? "Loose file";
    public string FullPath => Source.ArchivePath ?? System.IO.Path.Combine(Mod.RootPath, Path);
}

public enum FileConflictKind { Identical, VanillaReplacement, Patch, Overwrite, Broken }

public sealed class FileConflict
{
    public required string Path { get; init; }
    /// <summary>Ascending by rank: the last entry is the file the game uses.</summary>
    public required IReadOnlyList<FileProvider> Providers { get; init; }
    public FileProvider Winner => Providers[^1];
    public IEnumerable<FileProvider> Losers => Providers.Take(Providers.Count - 1).Reverse();
    public FileProvider? Original => Providers.LastOrDefault(p => p.IsGame);
    public FileConflictKind Kind { get; set; }
    public Severity Severity { get; set; }
    public string Explanation { get; set; } = "";
    public string Impact => FileTypes.Impact(Path);
    public string TypeText => FileTypes.Describe(Path);
    public string WinnerText => Winner.Source.Label;
    public string LosersText => string.Join(", ", Losers.Select(l => l.Mod.Name).Distinct());
    private bool? _multi;
    public bool MultiMod => _multi ??= Providers.Where(p => !p.IsGame).Select(p => p.Mod.Id).Distinct().Skip(1).Any();
}

public static class FileTypes
{
    public static string Describe(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".dds" => "Texture", ".png" or ".tga" or ".jpg" or ".bmp" => "Image", ".nif" => "Mesh", ".tri" => "Face morph", ".hkx" or ".hkp" => "Animation / behavior", ".bto" or ".btr" or ".btt" or ".lod" => "LOD",
        ".pex" => "Compiled script", ".psc" => "Script source", ".swf" or ".gfx" => "Interface", ".strings" or ".dlstrings" or ".ilstrings" => "Localised strings",
        ".json" or ".xml" or ".ini" or ".toml" or ".yaml" or ".yml" => "Configuration", ".txt" or ".md" or ".pdf" or ".html" or ".rtf" or ".doc" or ".docx" => "Document / text",
        ".wav" or ".xwm" or ".mp3" => "Sound", ".fuz" => "Voice", ".lip" => "Lip sync", ".seq" => "Quest sequence", ".dll" => "SKSE plugin", ".pdb" => "Debug symbols",
        ".bsa" or ".ba2" => "Archive", ".esp" or ".esm" or ".esl" => "Plugin", ".bik" => "Video", ".fxp" => "Shader", ".ttf" or ".otf" => "Font", "" => "File", var e => e[1..].ToUpperInvariant()
    };
    public static string Impact(string path) => Describe(path) switch
    {
        "Compiled script" or "SKSE plugin" or "Plugin" or "Quest sequence" or "Animation / behavior" => "Functional",
        "Texture" or "Mesh" or "Face morph" or "LOD" or "Image" or "Shader" or "Video" => "Visual",
        "Sound" or "Voice" or "Lip sync" => "Audio", "Interface" or "Localised strings" or "Font" => "Interface", "Configuration" => "Settings",
        "Document / text" or "Script source" or "Debug symbols" => "None in game", _ => "Unknown"
    };
}

public sealed class FileConflictEngine(ArchiveCache archives)
{
    private readonly ConcurrentDictionary<(string, string, long, DateTime), string> _hash = new();

    public sealed record Result(IReadOnlyList<FileSource> Sources, IReadOnlyList<FileConflict> Conflicts);

    /// <summary>Lists every container the game would read, lowest rank first: INI archives, plugin archives, Data, then mods.</summary>
    public IReadOnlyList<FileSource> BuildSources(GameInstall game, IReadOnlyList<ModEntry> ascending, IReadOnlyList<PluginEntry> loadOrder)
    {
        var enabled = ascending.Where(m => m.Enabled && m.Kind != ModKind.Separator).ToList();
        // Same archive name in several mods: only the highest priority copy exists in the virtual Data folder.
        var bsa = new Dictionary<string, ModEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in enabled) foreach (var f in m.Files) if (!f.RelativePath.Contains('\\') && Path.GetExtension(f.RelativePath).ToLowerInvariant() is ".bsa" or ".ba2") bsa[f.RelativePath] = m;
        var list = new List<FileSource>(); var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Arc(string name, bool loaded)
        {
            if (!bsa.TryGetValue(name, out var m) || !used.Add(name)) return;
            var path = Path.Combine(m.RootPath, name); string? problem = null;
            try { _ = archives.Get(path).Count; } catch (Exception e) when (e is not OutOfMemoryException) { problem = e.GetBaseException().Message; }
            list.Add(new FileSource { Mod = m, ArchivePath = path, Loaded = loaded && problem is null, Problem = problem });
        }
        Parallel.ForEach(bsa, new ParallelOptions { MaxDegreeOfParallelism = 4 }, b => { try { _ = archives.Get(Path.Combine(b.Value.RootPath, b.Key)).Count; } catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn($"Archive {b.Key}: {e.GetBaseException().Message}"); } });
        foreach (var a in game.IniArchives) Arc(a, true);
        foreach (var p in loadOrder.Where(p => p.Active)) { var b = Path.GetFileNameWithoutExtension(p.Name); Arc(b + ".bsa", true); Arc(b + " - Textures.bsa", true); }
        foreach (var a in bsa.Keys.Order()) Arc(a, false);
        foreach (var m in enabled) if (m.Kind != ModKind.Game || m.Files.Any(f => f.RelativePath.Contains('\\'))) list.Add(new FileSource { Mod = m });
        for (int i = 0; i < list.Count; i++) list[i].Rank = i;
        return list;
    }

    public IEnumerable<FileProvider> FilesOf(FileSource s) => s.ArchivePath is null
        ? s.Mod.Files.Where(f => Workspaces.Deployer.IsDeployable(f.RelativePath)).Select(f => new FileProvider(s, f.RelativePath, f.Size))
        : s.Problem is null ? archives.Get(s.ArchivePath) is var a ? a.Paths.Select(p => new FileProvider(s, p, 0, a)) : [] : [];

    public Result Analyze(GameInstall game, IReadOnlyList<ModEntry> mods, IReadOnlyList<PluginEntry> loadOrder, IReadOnlyDictionary<string, string>? forcedWinners = null,
        IProgress<(double, string)>? progress = null, CancellationToken ct = default)
    {
        var sources = BuildSources(game, mods, loadOrder); var map = new Dictionary<string, List<FileProvider>>(StringComparer.OrdinalIgnoreCase);
        // Mod files first; the 250k vanilla entries are only consulted for paths a mod actually touches.
        foreach (var s in sources.Where(s => s.Loaded && s.Mod.Kind != ModKind.Game))
        { foreach (var f in FilesOf(s)) (map.TryGetValue(f.Path, out var l) ? l : map[f.Path] = new(1)).Add(f); ct.ThrowIfCancellationRequested(); }
        if (map.Count > 0) foreach (var s in sources.Where(s => s.Loaded && s.Mod.Kind == ModKind.Game)) AddOverlaps(s, map);
        progress?.Report((0.3, "Comparing overlapping files"));

        var list = new List<FileConflict>();
        foreach (var (path, l) in map)
        {
            if (l.Count < 2 || l.All(x => x.Mod.Id == l[0].Mod.Id)) continue;
            var o = l.OrderBy(x => x.Source.Rank).ToList();
            if (forcedWinners is not null && forcedWinners.TryGetValue(path, out var w) && o.FindLastIndex(x => x.Source.ArchivePath is null && x.Mod.Id.Equals(w, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i) { var x = o[i]; o.RemoveAt(i); o.Add(x); }
            list.Add(new FileConflict { Path = path, Providers = o });
        }
        var pluginMasters = loadOrder.GroupBy(p => p.Owner.Id).ToDictionary(g => g.Key, g => g.SelectMany(p => p.Masters).ToHashSet(StringComparer.OrdinalIgnoreCase));
        var pluginNames = loadOrder.GroupBy(p => p.Owner.Id).ToDictionary(g => g.Key, g => g.Select(p => p.Name).ToList());
        int n = 0;
        Parallel.ForEach(list, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, c =>
        {
            Classify(c, pluginMasters, pluginNames);
            var k = Interlocked.Increment(ref n); if ((k & 255) == 0) progress?.Report((0.3 + 0.7 * k / list.Count, $"Compared {k:N0} of {list.Count:N0} files"));
        });
        return new(sources, list.OrderByDescending(c => c.Severity).ThenBy(c => c.Path, StringComparer.OrdinalIgnoreCase).ToList());
    }

    /// <summary>Adds the game's copy of each mapped path. The path is checked first because almost none of the 250k entries match.</summary>
    private void AddOverlaps(FileSource s, Dictionary<string, List<FileProvider>> map)
    {
        if (s.ArchivePath is null) { foreach (var f in FilesOf(s)) if (map.TryGetValue(f.Path, out var l)) l.Add(f); return; }
        if (s.Problem is not null) return; var a = archives.Get(s.ArchivePath);
        foreach (var p in a.Paths) if (map.TryGetValue(p, out var l)) l.Add(new(s, p, 0, a));
    }

    private void Classify(FileConflict c, Dictionary<string, HashSet<string>> masters, Dictionary<string, List<string>> plugins)
    {
        var win = c.Winner; var rivals = c.Losers.Where(l => !l.IsGame && l.Mod.Id != win.Mod.Id).ToList();
        if (win.Size == 0 && c.Losers.Any(l => l.Size > 0) && Path.GetExtension(c.Path).ToLowerInvariant() is not (".txt" or ".ini"))
        { Set(FileConflictKind.Broken, Severity.Critical, $"The winning file from {win.Mod.Name} is empty (0 bytes) and hides a working version. Reinstall that mod."); return; }
        try
        {
            if (rivals.Count == 0)
            {
                bool same = c.Original is { } o && Identical(o, win);
                Set(same ? FileConflictKind.Identical : FileConflictKind.VanillaReplacement, Severity.Info, same ? $"{win.Mod.Name} contains an unchanged copy of the original game file."
                    : win.IsGame ? $"The game's copy is used; {c.LosersText} provides a version that is not loaded." : $"{win.Mod.Name} replaces the original game file. This is how replacer mods work and is not an error."); return;
            }
            if (rivals.All(r => Identical(r, win))) { Set(FileConflictKind.Identical, Severity.Info, "All mods contain exactly the same file, so the order does not matter."); return; }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Set(FileConflictKind.Overwrite, Severity.Warning, $"The versions could not be compared: {e.GetBaseException().Message}"); return; }
        var how = win.Source.ArchivePath is null && rivals.All(r => r.Source.ArchivePath is not null) ? "loose files always override archives"
            : win.Source.ArchivePath is not null ? "its plugin loads later, so its archive has precedence" : $"it has the higher install priority ({win.Mod.Priority} over {string.Join(", ", rivals.Where(r => r.Source.ArchivePath is null).Select(r => r.Mod.Priority).Distinct())})" + (rivals.Any(r => r.Source.ArchivePath is not null) ? " and loose files override archives" : "");
        bool patch = rivals.All(r => masters.TryGetValue(win.Mod.Id, out var m) && plugins.TryGetValue(r.Mod.Id, out var ps) && ps.Any(m.Contains));
        if (patch) { Set(FileConflictKind.Patch, Severity.Info, $"{win.Mod.Name} depends on {string.Join(", ", rivals.Select(r => r.Mod.Name).Distinct())} and overrides this file on purpose."); return; }
        if (c.Impact == "None in game") { Set(FileConflictKind.Overwrite, Severity.Info, $"Different {c.TypeText.ToLowerInvariant()} files share a name. The game does not use them."); return; }
        var advice = c.Impact switch
        {
            "Functional" => "Mixing versions of scripts, behaviors or SKSE plugins can break features. Check the mod pages for a patch or a recommended order.",
            "Visual" or "Audio" => "This only affects how things look or sound. Give the version you prefer the higher priority.",
            _ => "Check that the winning version is the one you want."
        };
        Set(FileConflictKind.Overwrite, Severity.Warning, $"{win.Mod.Name} wins because {how}. {advice}");
        void Set(FileConflictKind k, Severity s, string t) { c.Kind = k; c.Severity = s; c.Explanation = t; }
    }

    public byte[] Read(FileProvider p) => p.Source.ArchivePath is null ? File.ReadAllBytes(p.FullPath) : archives.Get(p.Source.ArchivePath).Read(p.Path);
    public bool Identical(FileProvider a, FileProvider b) => a.Size == b.Size && Hash(a) == Hash(b);
    public string Hash(FileProvider p)
    {
        var i = new FileInfo(p.FullPath); var key = (p.FullPath, p.Path, i.Length, i.LastWriteTimeUtc);
        if (_hash.TryGetValue(key, out var h)) return h;
        if (p.Source.ArchivePath is null) { using var fs = new FileStream(p.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan); h = Convert.ToHexString(SHA256.HashData(fs)); }
        else h = Convert.ToHexString(SHA256.HashData(Read(p)));
        return _hash[key] = h;
    }
}
