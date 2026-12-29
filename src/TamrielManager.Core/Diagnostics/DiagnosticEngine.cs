using System.Text.RegularExpressions;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Loot;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Records;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.Core.Diagnostics;

public sealed record Diagnostic(Severity Severity, string Category, string Title, string Explanation, string Recommendation, ModEntry? Mod = null, string? Plugin = null, IReadOnlyList<string>? Details = null)
{ public string Subject => Plugin ?? Mod?.Name ?? "Setup"; }

/// <summary>Rule based checks. Diagnostics only describe problems; nothing here changes files.</summary>
public sealed class DiagnosticEngine(ModSession s)
{
    private readonly List<Diagnostic> _d = [];
    private void Add(Severity sev, string cat, string title, string why, string fix, ModEntry? mod = null, string? plugin = null, IReadOnlyList<string>? details = null) => _d.Add(new(sev, cat, title, why, fix, mod, plugin, details));

    public IReadOnlyList<Diagnostic> Run(FileConflictEngine.Result files, RecordConflictEngine.Result recs, CancellationToken ct)
    {
        foreach (var step in new Action[] { LoadOrderRules, () => PluginFormat(), () => Archives(files), Installations, Skse, () => FileRules(files), () => RecordRules(recs, files), () => Unreadable(recs), Loot })
        {
            ct.ThrowIfCancellationRequested();
            try { step(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            { Infrastructure.Log.Error("A diagnostic step failed", e); Add(Severity.Warning, "Analysis", "One check could not be completed", e.Message, "See the log for details, then run the analysis again."); }
        }
        return _d.OrderByDescending(d => d.Severity).ThenBy(d => d.Category).ThenBy(d => d.Subject).ToList();
    }
    private static string Num(int n, string one, string? many = null) => $"{n:N0} {(n == 1 ? one : many ?? one + "s")}";
    private PluginEntry? P(string n) => s.Plugins.FirstOrDefault(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase));

    private void LoadOrderRules()
    {
        foreach (var i in s.LoadOrderIssues)
        {
            var (title, fix) = i.Kind switch
            {
                LoadOrderIssueKind.MissingMaster => ($"Missing master: {i.Other}", $"Install the mod that provides {i.Other}, or disable {i.Plugin}."),
                LoadOrderIssueKind.InactiveMaster => ($"Inactive master: {i.Other}", $"Activate {i.Other} in the Plugin Manager, or disable {i.Plugin}."),
                LoadOrderIssueKind.MasterLoadsLater => ($"Loads before its master {i.Other}", "Use “Sort” in the Plugin Manager, or drag the plugin below its master."),
                LoadOrderIssueKind.Cycle => ("Circular master dependency", "These plugins cannot be ordered correctly. Reinstall them or check for mismatched versions."),
                LoadOrderIssueKind.FullLimit => ("Too many full plugins", "Disable or merge plugins, or use versions flagged as light (ESPFE)."),
                LoadOrderIssueKind.LightLimit => ("Too many light plugins", "Disable some light plugins."),
                LoadOrderIssueKind.Unreadable => ("Plugin cannot be read", "The file is damaged or not a Skyrim plugin. Reinstall its mod."),
                _ => ("Invalid load order", "Use “Sort” in the Plugin Manager.")
            };
            var installedElsewhere = i.Kind == LoadOrderIssueKind.MissingMaster ? s.Mods.FirstOrDefault(m => !m.Enabled && m.Files.Any(f => f.RelativePath.Equals(i.Other, StringComparison.OrdinalIgnoreCase))) : null;
            if (installedElsewhere is not null) fix = $"{i.Other} is part of the disabled mod “{installedElsewhere.Name}”. Enable that mod, or disable {i.Plugin}.";
            Add(Severity.Critical, i.Kind is LoadOrderIssueKind.MissingMaster or LoadOrderIssueKind.InactiveMaster ? "Missing requirement" : "Load order", title, i.Message, fix, P(i.Plugin)?.Owner, i.Plugin.Length > 0 ? i.Plugin : null);
        }
    }
    private void PluginFormat()
    {
        foreach (var p in s.Plugins.Where(p => p.Active && !p.IsOfficial && p.Header is not null))
        {
            var h = p.Header!;
            if (h.Version > 1.705f && !s.Game.SupportsHeader171)
                Add(Severity.Critical, "Compatibility", "Plugin needs a newer game version", $"{p.Name} uses plugin format {h.Version:0.00}, which game version {s.Game.Version} cannot load.", "Update the game to 1.6.1130 or later, or install Backported Extended ESL Support.", p.Owner, p.Name);
            else if (h.FormVersion is > 0 and < 44)
                Add(Severity.Warning, "Compatibility", "Plugin was made for the original Skyrim (LE)", $"{p.Name} has form version {h.FormVersion}; Special Edition plugins use 44. Unconverted plugins can lose data or cause instability.", "Look for a Special Edition version, or load and re-save the plugin in the SE Creation Kit.", p.Owner, p.Name);
            if (p.IsLight && Path.GetExtension(p.Name).ToLowerInvariant() != ".esm")
            {
                RecordIndex ix; try { ix = s.RecordEngine.Index(p); } catch (Exception e) when (e is IOException or InvalidDataException) { continue; }
                uint self = (uint)h.Masters.Count; uint min = h.Version > 1.705f ? 0u : 0x800u;
                var bad = ix.Records.Where(r => r.FormId >> 24 >= self && ((r.FormId & 0xFFFFFF) > 0xFFF || (r.FormId & 0xFFFFFF) < min)).ToList();
                if (bad.Count > 0) Add(Severity.Critical, "Compatibility", "Light plugin contains FormIDs outside the allowed range", $"{p.Name} is flagged light but {bad.Count} of its new records use FormIDs the engine cannot address. They will collide with other plugins or disappear.", "Compact the FormIDs with SSEEdit (not in an ongoing save), or remove the light flag.", p.Owner, p.Name, bad.Take(50).Select(b => $"{b.TypeName} {b.FormId:X8}").ToList());
            }
        }
    }
    private void Archives(FileConflictEngine.Result files)
    {
        foreach (var a in files.Sources.Where(x => x.ArchivePath is not null && x.Mod.Kind != ModKind.Game))
        {
            if (a.Problem is not null) { Add(Severity.Critical, "Damaged file", $"Archive cannot be read: {a.ArchiveName}", a.Problem, "Reinstall the mod; the download may be incomplete.", a.Mod); continue; }
            var g = s.Archives.Get(a.ArchivePath!);
            if (g.Format == "BA2") Add(Severity.Warning, "Compatibility", $"Fallout 4 archive in a Skyrim mod: {a.ArchiveName}", "Skyrim cannot load BA2 archives.", "Check that this mod is meant for Skyrim Special Edition.", a.Mod);
            else if (g.Version != 105) Add(Severity.Critical, "Compatibility", $"Archive uses the original Skyrim format: {a.ArchiveName}", $"BSA version {g.Version} is for Skyrim LE. Special Edition expects 105 and may crash or show missing assets.", "Install the Special Edition version of this mod.", a.Mod);
            else if (!a.Loaded) Add(Severity.Warning, "Installation", $"Archive is never loaded: {a.ArchiveName}", "The game only opens an archive when an active plugin has the same name, so its contents are missing in game.", "Activate the matching plugin, or reinstall the mod if it is missing.", a.Mod);
        }
    }
    private void Installations()
    {
        foreach (var m in s.Mods.Where(m => m.Kind == ModKind.Managed))
        {
            var sev = m.Enabled ? Severity.Warning : Severity.Info;
            var real = m.Files.Where(f => Deployer.IsDeployable(f.RelativePath)).ToList();
            if (real.Count == 0) { Add(sev, "Installation", "Mod folder is empty", $"“{m.Name}” contains no usable files, so it does nothing.", "Reinstall or remove it. MO2 output folders that are filled later can be ignored.", m); continue; }
            if (real.All(f => f.RelativePath.Contains('\\')) && real.Any(f => f.RelativePath.StartsWith("Data\\", StringComparison.OrdinalIgnoreCase)))
                Add(sev, "Installation", "Files are nested one level too deep", $"“{m.Name}” has a Data folder inside the mod folder, so the game sees Data\\Data\\… and ignores it.", "Move the contents of the inner Data folder up one level, or reinstall the mod.", m);
            else if (m.Files.Any(f => f.RelativePath.EndsWith("fomod\\ModuleConfig.xml", StringComparison.OrdinalIgnoreCase)) && !real.Any(f => !f.RelativePath.Contains('\\') || Install.ModInstaller.FindDataRoot(m.RootPath) == m.RootPath))
                Add(sev, "Installation", "Installer was unpacked but never run", $"“{m.Name}” still contains its scripted installer and no files in the expected places.", "Install the original archive with the installer so the right options are applied.", m);
        }
        if (s.Workspace is StandaloneWorkspace w)
        {
            if (w.Deployer.NeedsRecovery) Add(Severity.Critical, "Deployment", "A deployment was interrupted", "The previous deployment did not finish, so Data may be in a mixed state.", "Open Profiles & Backups and choose “Recover deployment”.");
            else if (!w.Deployer.Plan(s.Mods).IsEmpty) Add(Severity.Warning, "Deployment", "Changes are not deployed yet", "The game folder does not match your current mod selection.", "Press “Deploy” in the Mod Manager before starting the game.");
            if (w.Deployer.Plan(s.Mods).Blocked is { Count: > 0 } b) Add(Severity.Warning, "Deployment", "Some files were withheld", "These mod files would replace original game files, which this application never does.", "Check whether the mod was packaged correctly.", details: b);
        }
    }
    private void Skse()
    {
        var mods = s.Mods.Where(m => m.Enabled).ToList(); var dlls = new Dictionary<string, (ModEntry M, string Path)>(StringComparer.OrdinalIgnoreCase); var libs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods) foreach (var f in m.Files.Where(f => f.RelativePath.StartsWith("SKSE\\Plugins\\", StringComparison.OrdinalIgnoreCase)))
        {
            var n = f.RelativePath[13..]; if (n.Contains('\\')) continue;
            if (n.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) dlls[n] = (m, Path.Combine(m.RootPath, f.RelativePath)); else if (n.StartsWith("version", StringComparison.OrdinalIgnoreCase) && n.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) libs.Add(n);
        }
        if (dlls.Count == 0) return; var v = s.Game.Version; bool ae = s.Game.IsAnniversaryRuntime;
        var loader = Directory.EnumerateFiles(s.Game.RootPath, "skse64_*.dll").Select(Path.GetFileNameWithoutExtension).Where(n => Regex.IsMatch(n!, @"^skse64_\d+_\d+_\d+$")).ToList();
        if (!File.Exists(Path.Combine(s.Game.RootPath, "skse64_loader.exe"))) Add(Severity.Critical, "Missing requirement", "SKSE64 is not installed", $"{dlls.Count} SKSE plugins are enabled but skse64_loader.exe is not in the game folder. None of them will work.", $"Install the SKSE64 build for game version {v} and start the game through its loader.", details: dlls.Keys.Order().ToList());
        else if (!loader.Contains($"skse64_{v.Major}_{v.Minor}_{v.Build}")) Add(Severity.Critical, "Compatibility", "SKSE64 does not match the game version", $"The game is {v}, but SKSE provides {string.Join(", ", loader)}.", "Install the SKSE64 build that matches your game version.");
        var need = new List<string>();
        foreach (var (name, (mod, path)) in dlls)
        {
            SkseDll? d; try { d = SkseInspector.Inspect(path); } catch (IOException e) { Infrastructure.Log.Warn($"{path}: {e.Message}"); continue; }
            if (d is null) continue; // helper library, not an SKSE plugin
            if (ae && !d.HasVersionData) Add(Severity.Critical, "Compatibility", "SKSE plugin is for the older 1.5.97 game", $"{name} has no version data for 1.6+ games. SKSE will refuse to load it on {v}.", "Install the Anniversary Edition version of this mod.", mod, details: [path]);
            else if (!ae && !d.HasQuery) Add(Severity.Critical, "Compatibility", "SKSE plugin is for 1.6+ games only", $"{name} cannot load on {v}.", "Install the 1.5.97 version of this mod.", mod, details: [path]);
            else if (ae && !d.UsesAddressLibrary && !d.UsesSignatures && !d.Compatible.Any(c => c.Major == v.Major && c.Minor == v.Minor && c.Build == v.Build))
                Add(Severity.Critical, "Compatibility", "SKSE plugin does not support this game version", $"{name} only declares support for {string.Join(", ", d.Compatible.Select(c => c.ToString(3)))}; the game is {v}.", "Update the mod, or check whether it supports your game version.", mod, details: [path]);
            if (d.UsesAddressLibrary) need.Add(name);
        }
        var lib = ae ? $"versionlib-{v.Major}-{v.Minor}-{v.Build}-{Math.Max(0, v.Revision)}.bin" : $"version-{v.Major}-{v.Minor}-{v.Build}-{Math.Max(0, v.Revision)}.bin";
        if (need.Count > 0 && !libs.Contains(lib)) Add(Severity.Critical, "Missing requirement", "Address Library does not cover this game version", $"{need.Count} SKSE plugins need {lib}, which no enabled mod provides.", "Install or update “Address Library for SKSE Plugins”.", details: need.Order().ToList());
    }
    private void FileRules(FileConflictEngine.Result files)
    {
        foreach (var g in files.Conflicts.Where(c => c.Kind == FileConflictKind.Broken).GroupBy(c => c.Winner.Mod))
            Add(Severity.Critical, "Damaged file", $"{Num(g.Count(), "empty file")} hiding working versions", $"“{g.Key.Name}” wins with 0-byte files.", "Reinstall this mod.", g.Key, details: g.Select(c => c.Path).Take(200).ToList());
        foreach (var g in files.Conflicts.Where(c => c.Kind == FileConflictKind.Overwrite && c.Impact == "Functional").GroupBy(c => (W: c.Winner.Mod, L: c.Losers.First(l => !l.IsGame && l.Mod.Id != c.Winner.Mod.Id).Mod)))
            Add(Severity.Warning, "Overwrite", $"{Num(g.Count(), "functional file")} overwritten", $"“{g.Key.W.Name}” replaces scripts, behaviors or SKSE files from “{g.Key.L.Name}”, and the versions differ.", "Check both mod pages for a compatibility patch or a recommended install order. Make sure the required version wins.", g.Key.W, details: g.Select(c => c.Path).Take(200).ToList());
        var dup = files.Conflicts.Where(c => c.Kind == FileConflictKind.Identical && c.MultiMod).ToList();
        if (dup.Count > 0) Add(Severity.Info, "Duplicates", $"{dup.Count:N0} identical files are installed more than once", $"They use {dup.Sum(c => c.Winner.Size * (c.Providers.Count(p => !p.IsGame) - 1)) / 1048576.0:N1} MB of extra space but cause no conflict.", "No action is needed.", details: dup.Select(c => $"{c.Path}  ({string.Join(", ", c.Providers.Where(p => !p.IsGame).Select(p => p.Mod.Name))})").Take(200).ToList());
        // Every file of an enabled mod is overwritten: the mod is redundant.
        var winners = files.Conflicts.ToDictionary(c => c.Path, c => c.Winner.Mod.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var m in s.Mods.Where(m => m.Enabled && m.Kind == ModKind.Managed))
        {
            var f = m.Files.Where(x => Deployer.IsDeployable(x.RelativePath)).ToList();
            if (f.Count > 0 && f.All(x => winners.TryGetValue(x.RelativePath, out var w) && w != m.Id)) Add(Severity.Info, "Overwrite", "Mod is completely overwritten", $"Every file in “{m.Name}” is replaced by another mod, so it has no effect.", "Raise its priority or disable it.", m);
        }
    }
    private void RecordRules(RecordConflictEngine.Result recs, FileConflictEngine.Result files)
    {
        foreach (var g in recs.Conflicts.Where(c => c.Kind == RecordConflictKind.Critical).GroupBy(c => c.Winner))
            Add(Severity.Critical, "Record conflict", Num(g.Count(), "high-risk record conflict"), $"{g.Key.Name} discards quest, script or navmesh edits, or deletes records that other plugins change.", "Open the Conflict Analyzer for details. Look for a compatibility patch, or adjust the load order.", g.Key.Owner, g.Key.Name, g.Select(c => $"{c.TypeText} {c.EditorId} [{c.FormKey}]: {c.Explanation}").Take(200).ToList());
        foreach (var g in recs.Conflicts.Where(c => c.Kind == RecordConflictKind.Conflict && c.Lost.Any(l => !l.Acknowledged)).SelectMany(c => c.Lost.Where(l => !l.Acknowledged).Select(l => l.Loser).Distinct().Select(l => (c, l))).GroupBy(x => (W: x.c.Winner, L: x.l)))
            Add(Severity.Warning, "Record conflict", $"May need a patch: {g.Key.L.Name}", $"{g.Key.W.Name} overrides changes from {g.Key.L.Name} in {Num(g.Count(), "record")}.", "Search for a compatibility patch between these mods, or create one in SSEEdit.", g.Key.W.Owner, g.Key.W.Name, g.Select(x => $"{x.c.TypeText} {x.c.EditorId} [{x.c.FormKey}]").Take(200).ToList());
        // NPC whose winning plugin and winning FaceGen come from different mods → dark face / mismatched head.
        if (recs.Conflicts.Any(c => c.Type == "NPC_" && c.MultiMod))
        {
            var face = new Dictionary<string, FileProvider>(StringComparer.OrdinalIgnoreCase);
            foreach (var src in files.Sources.Where(x => x.Loaded && x.Mod.Kind != ModKind.Game)) foreach (var f in s.FileEngine.FilesOf(src)) if (f.Path.StartsWith(@"meshes\actors\character\facegendata\facegeom\", StringComparison.OrdinalIgnoreCase)) face[f.Path] = f;
            foreach (var c in recs.Conflicts.Where(c => c.Type == "NPC_" && c.MultiMod))
            {
                var k = c.FormKey.Split(':', 2); if (!face.TryGetValue($@"meshes\actors\character\facegendata\facegeom\{k[1]}\00{k[0]}.nif", out var f) || f.Mod.Id == c.Winner.Owner.Id) continue;
                if (!c.Lost.Any(l => l.Loser.Owner.Id == f.Mod.Id && Regex.IsMatch(l.Field, "Head|Face|Hair|Texture|Tint|Weight|Race|Worn"))) continue;
                Add(Severity.Warning, "Record conflict", $"NPC face mismatch: {(c.Name.Length > 0 ? c.Name : c.EditorId)}", $"The NPC record comes from {c.Winner.Name}, but the face mesh comes from “{f.Mod.Name}”. This usually causes a dark or wrong-coloured face.", $"Let the same mod win both: load {f.Mod.Name}'s plugin later, or give “{c.Winner.Owner.Name}” the higher install priority.", c.Winner.Owner, c.Winner.Name, [f.Path]);
            }
        }
        var idx = s.Plugins.Where(p => p.Active && !p.IsOfficial && p.ParseError is null);
        foreach (var p in idx)
        {
            RecordIndex ix; try { ix = s.RecordEngine.Index(p); } catch (Exception e) when (e is IOException or InvalidDataException) { continue; }
            int own = ix.Header.Masters.Count; var del = ix.Records.Where(r => r.Deleted && r.FormId >> 24 < own).ToList();
            var refs = del.Where(r => RecordTypes.IsReference(r.TypeName)).ToList(); var nav = del.Where(r => r.TypeName == "NAVM").ToList();
            if (nav.Count > 0) Add(Severity.Critical, "Dangerous edit", $"{Num(nav.Count, "navigation mesh", "navigation meshes")} deleted", $"{p.Name} deletes navmeshes from its masters. Other mods or NPCs that use them can crash the game.", "Look for an updated version or a navmesh fix for this mod.", p.Owner, p.Name, nav.Select(r => $"NAVM {r.FormId:X8}").Take(100).ToList());
            if (refs.Count > 0) Add(Severity.Warning, "Dangerous edit", $"{Num(refs.Count, "reference")} deleted", $"{p.Name} deletes placed objects instead of disabling them. Another mod that touches the same objects can crash.", "Clean the plugin with SSEEdit (“Undelete and Disable References”), unless the author advises against it.", p.Owner, p.Name, refs.Select(r => $"{r.TypeName} {r.FormId:X8}").Take(100).ToList());
        }
        foreach (var g in recs.Conflicts.Where(c => c.Kind == RecordConflictKind.Identical).GroupBy(c => c.Winner).Where(g => g.Count() >= 10))
            Add(Severity.Info, "Cleanup", $"{g.Count()} overrides identical to the original", $"{g.Key.Name} copies records without changing them. If another mod edits these records, loading this plugin later would undo those edits.", "Usually harmless. SSEEdit can remove them (“Remove Identical to Master records”).", g.Key.Owner, g.Key.Name);
    }
    private void Unreadable(RecordConflictEngine.Result recs)
    {
        foreach (var (name, why) in recs.UnreadablePlugins) Add(Severity.Critical, "Damaged file", "Plugin is damaged", $"{name}: {why}", "Reinstall the mod that contains this plugin.", P(name)?.Owner, name);
    }
    private void Loot()
    {
        if (s.Masterlist is not { } ml) return;
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in s.Mods.Where(m => m.Enabled)) foreach (var f in m.Files) files[f.RelativePath] = Path.Combine(m.RootPath, f.RelativePath);
        var eval = new ConditionEvaluator(s.Game, files, s.Plugins);
        foreach (var p in s.Plugins.Where(p => p.Active && !p.IsImplicit))
        {
            if (ml.Get(p.Name) is not { } e) continue;
            foreach (var m in e.Messages.Where(m => m.Text.Length > 0 && eval.Check(m.Condition) == true))
                Add(m.Type switch { "error" => Severity.Critical, "warn" => Severity.Warning, _ => Severity.Info }, "LOOT", $"LOOT note for {p.Name}", Regex.Replace(m.Text, @"\[([^\]]+)\]\([^)]+\)", "$1"), "Follow the advice from the LOOT community masterlist.", p.Owner, p.Name);
            foreach (var r in e.Req.Where(r => eval.Check(r.Condition) == true && eval.Check($"file(\"{r.Name}\")") == false))
                Add(Severity.Critical, "Missing requirement", $"Requires {r.Display ?? r.Name}", $"According to LOOT, {p.Name} needs {r.Name}, which is not installed.", r.Detail ?? "Install the required mod.", p.Owner, p.Name);
            foreach (var i in e.Inc.Where(i => eval.Check(i.Condition) == true && (LoadOrder.IsPluginFile(i.Name) ? eval.Check($"active(\"{i.Name}\")") : eval.Check($"file(\"{i.Name}\")")) == true))
                Add(Severity.Critical, "Compatibility", $"Incompatible with {i.Display ?? i.Name}", $"LOOT lists {p.Name} and {i.Name} as incompatible.", i.Detail ?? "Keep only one of them active.", p.Owner, p.Name);
            if (e.Dirty.Count > 0) { var crc = Crc32.OfFile(p.FilePath); if (e.Dirty.FirstOrDefault(d => d.Crc == crc) is { } d) Add(Severity.Warning, "Cleanup", "Plugin has known dirty edits", $"{p.Name}: {d.Itm} identical records, {d.Udr} deleted references, {d.Nav} deleted navmeshes.", $"Clean it with {Regex.Replace(d.Util, @"\[([^\]]+)\]\([^)]+\)", "$1")}.", p.Owner, p.Name); }
        }
    }
}
