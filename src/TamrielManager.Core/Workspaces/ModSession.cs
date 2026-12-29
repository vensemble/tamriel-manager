using TamrielManager.Core.Archives;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Records;
using TamrielManager.Core.Diagnostics;
using TamrielManager.Core.Loot;
using Mutagen.Bethesda.Strings;

namespace TamrielManager.Core.Workspaces;

public sealed class AppSettings
{
    public string? GamePath { get; set; }
    public WorkspaceKind Workspace { get; set; } = WorkspaceKind.Standalone;
    public string? Mo2Ini { get; set; }
    public string? Mo2Profile { get; set; }
    public string? VortexStaging { get; set; }
    public string? ModsPath { get; set; }
    public string? LootExe { get; set; }
    public bool LightTheme { get; set; }
    public bool AutoAnalyze { get; set; } = true;
    public bool WatchFolders { get; set; } = true;
    public bool AnalyzeRecords { get; set; } = true;
    public Dictionary<string, string> Layout { get; set; } = [];
    /// <summary>User supplied category and notes, keyed by mod id. Works for every workspace without touching mod folders.</summary>
    public Dictionary<string, UserModInfo> ModInfo { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
public sealed class UserModInfo { public string? Category { get; set; } public string? Notes { get; set; } }

public sealed record Analysis(FileConflictEngine.Result Files, RecordConflictEngine.Result Records, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyDictionary<string, Severity> ModStatus, TimeSpan Elapsed, bool RecordsIncluded)
{
    public int FileConflictCount { get; } = Files.Conflicts.Count(c => c.MultiMod && c.Kind != FileConflictKind.Identical);
    public int RecordConflictCount { get; } = Records.Conflicts.Count(c => c.Kind is RecordConflictKind.Conflict or RecordConflictKind.Critical);
    public int VanillaFilesReplaced { get; } = Files.Conflicts.Count(c => c.Original is not null && !c.Winner.IsGame && c.Kind != FileConflictKind.Identical);
}

/// <summary>Owns the loaded state of one Skyrim setup and coordinates the engines. All write paths snapshot state first.</summary>
public sealed class ModSession
{
    public GameInstall Game { get; }
    public IWorkspace Workspace { get; }
    public AppSettings Settings { get; }
    public AppPaths Paths { get; }
    public ArchiveCache Archives { get; } = new();
    public FileConflictEngine FileEngine { get; }
    public RecordConflictEngine RecordEngine { get; }
    public RecordDecoder Decoder { get; }
    public BackupManager Backups { get; }
    public Masterlist? Masterlist { get; private set; }
    /// <summary>Every entry in ascending priority: game content, unmanaged Data files, managed mods.</summary>
    public IReadOnlyList<ModEntry> Mods { get; private set; } = [];
    public IReadOnlyList<PluginEntry> Plugins { get; private set; } = [];
    public IReadOnlyList<LoadOrderIssue> LoadOrderIssues { get; private set; } = [];
    public Analysis? LastAnalysis { get; private set; }

    public ModSession(GameInstall game, IWorkspace workspace, AppSettings settings, AppPaths paths)
    {
        Game = game; Workspace = workspace; Settings = settings; Paths = paths;
        Decoder = new RecordDecoder(game.DataPath, ToLanguage(game.Language)); FileEngine = new(Archives); RecordEngine = new(Decoder); Backups = new(paths.Backups);
        ReloadMasterlist();
    }
    public static Language ToLanguage(string s) => s switch { "CHINESE" => Language.Chinese, _ => Enum.TryParse<Language>(s, true, out var l) ? l : Language.English };
    public void ReloadMasterlist() => Masterlist = Masterlist.TryLoad(Paths, Settings.LootExe);

    public static ModSession Open(AppSettings s, AppPaths paths)
    {
        GameInstall? game = s.GamePath is not null ? GameDetectorInspect(s.GamePath) : null;
        ModOrganizerWorkspace? mo2 = s.Workspace == WorkspaceKind.ModOrganizer2 ? new(s.Mo2Ini ?? throw new InvalidOperationException("Choose a ModOrganizer.ini first."), s.Mo2Profile) : null;
        if (mo2 is not null && mo2.GamePath.Length > 0) game = GameDetectorInspect(mo2.GamePath) ?? game;
        game ??= Detection.GameDetector.DetectAll().FirstOrDefault() ?? throw new DirectoryNotFoundException("Skyrim Special Edition was not found. Select its folder in Settings.");
        IWorkspace ws = s.Workspace switch
        {
            WorkspaceKind.ModOrganizer2 => mo2!, WorkspaceKind.Vortex => new VortexWorkspace(game, s.VortexStaging),
            _ => new StandaloneWorkspace(game, s.ModsPath ?? StandaloneWorkspace.SuggestModsPath(game), paths)
        };
        return new ModSession(game, ws, s, paths);
    }
    private static GameInstall? GameDetectorInspect(string p) =>
        Detection.GameDetector.DetectAll().FirstOrDefault(g => g.RootPath.Equals(p.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) ?? Detection.GameDetector.Inspect(p);

    public void Refresh(IProgress<(double, string)>? progress = null, CancellationToken ct = default)
    {
        progress?.Report((0, "Scanning the game folder"));
        var mods = new List<ModEntry>(); mods.AddRange(ScanData());
        var managed = Workspace.LoadMods(); int done = 0;
        Parallel.ForEach(managed.Where(m => m.Kind != ModKind.Separator), new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, m =>
        {
            m.Files = Scan(m.RootPath); m.TotalSize = m.Files.Sum(f => f.Size);
            progress?.Report((0.1 + 0.6 * Interlocked.Increment(ref done) / managed.Count, $"Scanning {m.Name}"));
        });
        foreach (var m in managed)
            if (Settings.ModInfo.TryGetValue(m.Id, out var i)) { if (!string.IsNullOrEmpty(i.Category)) m.Category = i.Category; m.Notes = i.Notes ?? ""; }
        mods.AddRange(managed); Mods = mods;
        progress?.Report((0.75, "Reading plugins")); LoadPlugins(); progress?.Report((1, "Ready"));
        Log.Info($"Scan: {managed.Count} managed entries, {Mods.Sum(m => m.Files.Count)} files, {Plugins.Count} plugins.");
    }

    private static List<LooseFile> Scan(string root) =>
        SafeFile.EnumerateFiles(root).Select(f => new LooseFile(Path.GetRelativePath(root, f.FullName), f.Length, f.LastWriteTimeUtc)).ToList();

    private IEnumerable<ModEntry> ScanData()
    {
        var deployed = Workspace.DeployedFiles; var data = Game.DataPath;
        var official = new List<LooseFile>(); var foreign = new List<LooseFile>();
        foreach (var f in Scan(data))
            if (OfficialContent.IsOfficialFile(Game, f.RelativePath)) official.Add(f);
            else if (!deployed.ContainsKey(f.RelativePath) && !(f.RelativePath.StartsWith("vortex.", StringComparison.OrdinalIgnoreCase) || f.RelativePath.EndsWith("__folder_managed_by_vortex", StringComparison.OrdinalIgnoreCase))) foreign.Add(f);
        ModEntry E(string id, string name, ModKind k, List<LooseFile> files, string cat) => new()
        { Id = id, Name = name, RootPath = data, Kind = k, Enabled = true, Priority = -1, Files = files, ExplicitFiles = files, TotalSize = files.Sum(f => f.Size), Category = cat };
        bool Cc(LooseFile f) => !f.RelativePath.StartsWith("_ResourcePack", StringComparison.OrdinalIgnoreCase) && Game.CccPlugins.Any(c => OfficialContent.ArchiveBelongsTo(Path.GetFileNameWithoutExtension(f.RelativePath), c));
        string[] dlc = ["Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];
        yield return E("::game", "Skyrim Special Edition", ModKind.Game, official.Where(f => !Cc(f) && !dlc.Contains(f.RelativePath, StringComparer.OrdinalIgnoreCase)).ToList(), "Base game");
        foreach (var d in dlc) if (official.Where(f => f.RelativePath.Equals(d, StringComparison.OrdinalIgnoreCase)).ToList() is { Count: > 0 } l) yield return E("::" + d, Path.GetFileNameWithoutExtension(d) + " (DLC)", ModKind.Game, l, "DLC");
        foreach (var g in official.Where(Cc).GroupBy(f => Game.CccPlugins.First(c => OfficialContent.ArchiveBelongsTo(Path.GetFileNameWithoutExtension(f.RelativePath), c)), StringComparer.OrdinalIgnoreCase))
            yield return E("::" + g.Key, Path.GetFileNameWithoutExtension(g.Key) + " (Creation Club)", ModKind.Game, g.ToList(), "Creation Club");
        var rest = foreign.ToList();
        foreach (var p in foreign.Where(f => !f.RelativePath.Contains('\\') && LoadOrder.IsPluginFile(f.RelativePath)))
        {
            var own = rest.Where(f => f == p || !f.RelativePath.Contains('\\') && Path.GetExtension(f.RelativePath).Equals(".bsa", StringComparison.OrdinalIgnoreCase) && OfficialContent.ArchiveBelongsTo(Path.GetFileNameWithoutExtension(f.RelativePath), p.RelativePath)).ToList();
            rest.RemoveAll(own.Contains); yield return E("::data:" + p.RelativePath, Path.GetFileNameWithoutExtension(p.RelativePath), ModKind.Unmanaged, own, "Manually installed");
        }
        if (rest.Count > 0) yield return E("::loose", "Loose files in Data", ModKind.Unmanaged, rest, "Manually installed");
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long, DateTime, PluginHeader)> _headers = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every change rebuilds the plugin list, but plugin files themselves rarely change.</summary>
    private PluginHeader Header(string path, LooseFile f)
    {
        if (_headers.TryGetValue(path, out var c) && c.Item1 == f.Size && c.Item2 == f.ModifiedUtc) return c.Item3;
        var h = PluginHeader.Read(path); _headers[path] = (f.Size, f.ModifiedUtc, h); return h;
    }

    private void LoadPlugins()
    {
        var winners = new Dictionary<string, (ModEntry, LooseFile)>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in Mods.Where(m => m.Enabled)) foreach (var f in m.Files) if (!f.RelativePath.Contains('\\') && LoadOrder.IsPluginFile(f.RelativePath)) winners[f.RelativePath] = (m, f);
        var implicitOrder = LoadOrder.ImplicitOrder(Game); var imp = implicitOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var listed = LoadOrder.ReadPluginsTxt(Workspace.PluginsTxt); var active = listed.Where(l => l.Active).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = winners.AsParallel().WithDegreeOfParallelism(4).Select(w =>
        {
            var (m, f) = w.Value; var path = Path.Combine(m.RootPath, f.RelativePath); PluginHeader? h = null; string? err = null;
            try { h = Header(path, f); } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { err = e.Message; }
            bool i = imp.Contains(w.Key);
            return new PluginEntry { Name = w.Key, FilePath = path, Owner = m, Header = h, ParseError = err, Size = f.Size, Modified = f.ModifiedUtc, IsImplicit = i, IsOfficial = i, Active = i || active.Contains(w.Key) };
        }).ToList();
        // MO2 keeps the full order (including inactive plugins) in loadorder.txt.
        var order = listed.Select(l => l.Name).ToList();
        if (Workspace.LoadOrderTxt is { } lo && File.Exists(lo) && LoadOrder.ReadPluginsTxt(lo) is { Count: > 0 } full && full.Count >= order.Count) order = full.Select(l => l.Name).ToList();
        SetOrder(LoadOrder.Arrange(entries, implicitOrder, order));
    }
    private void SetOrder(List<PluginEntry> l) { LoadOrder.AssignIndices(l); Plugins = l; LoadOrderIssues = LoadOrder.Validate(l); }

    public void SavePlugins(IReadOnlyList<PluginEntry> order, string reason)
    {
        if (Workspace.Kind == WorkspaceKind.ModOrganizer2 && Workspace.ReadOnlyReason is { } why) throw new ReadOnlyWorkspaceException(why);
        Backups.Create(reason, Workspace.StateFiles);
        SafeFile.WriteAllText(Workspace.PluginsTxt, LoadOrder.FormatPluginsTxt(order));
        if (Workspace is ModOrganizerWorkspace) SafeFile.WriteAllText(Workspace.LoadOrderTxt!, "# This file was automatically generated by Mod Organizer.\r\n" + string.Concat(order.Select(p => p.Name + "\r\n")));
        (Workspace as StandaloneWorkspace)?.CapturePlugins();
        SetOrder(order.ToList()); Log.Info($"Plugins saved: {reason}");
    }
    public void SaveMods(IReadOnlyList<ModEntry> managedAscending, string reason)
    {
        if (Workspace.ReadOnlyReason is { } why) throw new ReadOnlyWorkspaceException(why);
        Backups.Create(reason, Workspace.StateFiles); Workspace.SaveMods(managedAscending);
        for (int i = 0; i < managedAscending.Count; i++) managedAscending[i].Priority = i;
        Mods = Mods.Where(m => m.Kind is ModKind.Game or ModKind.Unmanaged).Concat(managedAscending).ToList(); LoadPlugins(); Log.Info($"Mods saved: {reason}");
    }

    public Analysis Analyze(bool records, IProgress<(double, string)>? progress = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); var mods = Mods; var plugins = Plugins;
        var files = FileEngine.Analyze(Game, mods, plugins, Workspace.DeploymentDecidesWinners ? Workspace.DeployedFiles : null, new Sub(progress, 0, records ? 0.4 : 0.9), ct);
        var active = plugins.Where(p => p.Active && p.ParseError is null).ToList();
        var recs = records && active.Any(p => !p.IsOfficial) ? RecordEngine.Analyze(active, new Sub(progress, 0.4, 0.5), ct) : new([], new Dictionary<string, string>(), 0);
        progress?.Report((0.92, "Running diagnostics"));
        var diag = new DiagnosticEngine(this).Run(files, recs, ct);
        var status = Status(mods, files, recs, diag); LastAnalysis = new(files, recs, diag, status, sw.Elapsed, records);
        Log.Info($"Analysis: {files.Conflicts.Count} overlapping files, {recs.Conflicts.Count} overridden records, {diag.Count} diagnostics in {sw.Elapsed.TotalSeconds:F1}s");
        progress?.Report((1, "Analysis complete")); return LastAnalysis;
    }
    private static Dictionary<string, Severity> Status(IReadOnlyList<ModEntry> mods, FileConflictEngine.Result f, RecordConflictEngine.Result r, IReadOnlyList<Diagnostic> d)
    {
        var s = mods.ToDictionary(m => m.Id, m => m.Enabled ? Severity.Ok : Severity.Disabled, StringComparer.OrdinalIgnoreCase);
        void Up(string id, Severity v) { if (s.TryGetValue(id, out var c) && c != Severity.Disabled && v > c) s[id] = v; }
        foreach (var c in f.Conflicts.Where(c => c.Severity >= Severity.Warning)) foreach (var p in c.Providers.Where(p => !p.IsGame)) Up(p.Mod.Id, c.Severity == Severity.Critical && p != c.Winner ? Severity.Warning : c.Severity);
        foreach (var c in r.Conflicts.Where(c => c.Severity >= Severity.Warning)) { Up(c.Winner.Owner.Id, c.Severity); foreach (var l in c.Lost.Where(l => !l.Acknowledged)) Up(l.Loser.Owner.Id, c.Severity); }
        foreach (var x in d.Where(x => x.Severity >= Severity.Warning)) if (x.Mod is not null) Up(x.Mod.Id, x.Severity);
        return s;
    }
    private sealed class Sub(IProgress<(double, string)>? p, double from, double span) : IProgress<(double, string)> { public void Report((double, string) v) => p?.Report((from + span * v.Item1, v.Item2)); }
}
