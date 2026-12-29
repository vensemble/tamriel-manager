using System.Runtime.InteropServices;
using System.Text.Json;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;

namespace TamrielManager.Core.Workspaces;

public sealed class DeployedFile
{
    public string Mod { get; set; } = ""; public string Source { get; set; } = ""; public long Size { get; set; } public DateTime ModifiedUtc { get; set; }
    /// <summary>Where the user's pre-existing file was moved, if this deployment displaced one.</summary>
    public string? Displaced { get; set; }
}
public sealed class DeployManifest { public string DataPath { get; set; } = ""; public Dictionary<string, DeployedFile> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase); }
public sealed record DeployPlan(IReadOnlyList<string> Remove, IReadOnlyDictionary<string, DeployedFile> Add, IReadOnlyList<string> Displace, IReadOnlyList<string> UserModified, IReadOnlyList<string> Blocked)
{ public bool IsEmpty => Remove.Count == 0 && Add.Count == 0; }

/// <summary>
/// Puts the winning loose files into Data using hard links (copies across volumes). Original game files are never replaced,
/// user files are moved aside and restored later, and every step is journalled so an interrupted run can be rolled back.
/// </summary>
public sealed class Deployer
{
    private readonly GameInstall _game; private readonly string _state, _mods;
    public string ManifestPath => Path.Combine(_state, "deployment.json");
    private string JournalPath => Path.Combine(_state, "deployment.journal");
    private string DisplacedDir => Path.Combine(_state, "displaced");
    private string RescuedDir => Path.Combine(_state, "rescued");
    public DeployManifest Manifest { get; private set; }

    public Deployer(GameInstall game, string stateDir, string modsPath)
    {
        _game = game; _state = stateDir; _mods = modsPath; Directory.CreateDirectory(stateDir);
        Manifest = Load();
    }
    private DeployManifest Load()
    {
        var m = Json.Load<DeployManifest>(ManifestPath) ?? new DeployManifest { DataPath = _game.DataPath };
        m.Files = new(m.Files, StringComparer.OrdinalIgnoreCase); return m;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateHardLinkW(string newFile, string existing, IntPtr sec);

    /// <summary>Files that must never go to Data.</summary>
    public static bool IsDeployable(string rel) => !(rel.IndexOf('\\') < 0 && Path.GetFileName(rel).ToLowerInvariant() is "meta.ini" or "tamriel-meta.json")
        && !rel.StartsWith("fomod\\", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".mohidden", StringComparison.OrdinalIgnoreCase) && !rel.EndsWith(".tm-tmp", StringComparison.OrdinalIgnoreCase);

    public DeployPlan Plan(IEnumerable<ModEntry> ascending)
    {
        var want = new Dictionary<string, DeployedFile>(StringComparer.OrdinalIgnoreCase); var blocked = new List<string>();
        foreach (var m in ascending.Where(m => m.Enabled && m.Kind == ModKind.Managed))
            foreach (var f in m.Files.Where(f => IsDeployable(f.RelativePath)))
                if (OfficialContent.IsOfficialFile(_game, f.RelativePath)) blocked.Add($"{m.Name}: {f.RelativePath}");
                else want[f.RelativePath] = new DeployedFile { Mod = m.Id, Source = Path.Combine(m.RootPath, f.RelativePath), Size = f.Size, ModifiedUtc = f.ModifiedUtc };
        var remove = new List<string>(); var changed = new List<string>();
        foreach (var (rel, old) in Manifest.Files)
        {
            var target = Path.Combine(_game.DataPath, rel); var i = new FileInfo(target);
            bool intact = i.Exists && i.Length == old.Size && i.LastWriteTimeUtc == old.ModifiedUtc;
            if (want.TryGetValue(rel, out var w) && intact && w.Source.Equals(old.Source, StringComparison.OrdinalIgnoreCase) && w.Size == old.Size && w.ModifiedUtc == old.ModifiedUtc) { want.Remove(rel); continue; }
            if (i.Exists && !intact) changed.Add(rel);
            remove.Add(rel);
        }
        var displace = want.Keys.Where(r => !Manifest.Files.ContainsKey(r) && File.Exists(Path.Combine(_game.DataPath, r))).ToList();
        return new(remove, want, displace, changed, blocked);
    }

    private sealed record Step(string Op, string A, string? B);

    public void Apply(DeployPlan plan, IProgress<(double, string)>? progress = null)
    {
        if (GameRunning()) throw new InvalidOperationException("Skyrim is running. Close the game before deploying.");
        if (NeedsRecovery) throw new InvalidOperationException("A previous deployment did not finish. Recover it first.");
        int total = plan.Remove.Count + plan.Add.Count, n = 0;
        var next = new Dictionary<string, DeployedFile>(Manifest.Files, StringComparer.OrdinalIgnoreCase);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"); var trash = Path.Combine(_state, "removed-" + stamp);
        using (var journal = new StreamWriter(new FileStream(JournalPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true })
        {
            // Write-ahead: the step is recorded before it happens, and undoing a step that never ran is a no-op.
            void Do(Step s, Action a) { journal.WriteLine(JsonSerializer.Serialize(s)); a(); }
            void Move(string from, string to) => Do(new("move", from, to), () => { Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); });
            try
            {
                foreach (var rel in plan.Remove)
                {
                    var target = SafeFile.CombineInside(_game.DataPath, rel); var old = next[rel];
                    if (File.Exists(target)) Move(target, Path.Combine(plan.UserModified.Contains(rel) ? Path.Combine(RescuedDir, stamp) : trash, rel));
                    if (old.Displaced is { } d && File.Exists(d) && !plan.Add.ContainsKey(rel)) Move(d, target);
                    next.Remove(rel);
                    if ((++n & 63) == 0) progress?.Report(((double)n / total, "Removing outdated links"));
                }
                foreach (var (rel, f) in plan.Add)
                {
                    var target = SafeFile.CombineInside(_game.DataPath, rel); SafeFile.CombineInside(_mods, Path.GetRelativePath(_mods, f.Source));
                    f.Displaced = Manifest.Files.TryGetValue(rel, out var prev) ? prev.Displaced : null;
                    if (File.Exists(target))
                    {
                        var side = Path.Combine(DisplacedDir, stamp, rel); Move(target, side); f.Displaced ??= side;
                    }
                    Do(new("link", target, null), () =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        if (!CreateHardLinkW(target, f.Source, IntPtr.Zero)) File.Copy(f.Source, target);
                    });
                    next[rel] = f; if ((++n & 63) == 0) progress?.Report(((double)n / total, "Linking " + rel));
                }
            }
            catch (Exception e)
            {
                Log.Error("Deployment failed; rolling back", e); journal.Dispose(); Recover();
                throw new IOException($"Deployment failed and was rolled back. Nothing changed in Data. Cause: {e.Message}", e);
            }
            Manifest = new DeployManifest { DataPath = _game.DataPath, Files = next }; Json.Save(ManifestPath, Manifest);
            journal.Dispose();
        }
        File.Delete(JournalPath);
        // Only links/copies this application created end up here; their sources are still in staging.
        if (Directory.Exists(trash)) Directory.Delete(trash, true);
        RemoveEmptyFolders(plan.Remove);
        Log.Info($"Deployed: {plan.Add.Count} added, {plan.Remove.Count} removed, {plan.Displace.Count} user files moved aside, {plan.UserModified.Count} modified files rescued.");
    }

    public bool NeedsRecovery => File.Exists(JournalPath);
    /// <summary>Undoes journalled steps in reverse order.</summary>
    public int Recover()
    {
        if (!NeedsRecovery) return 0;
        var steps = new List<Step>();
        foreach (var l in File.ReadLines(JournalPath)) try { steps.Add(JsonSerializer.Deserialize<Step>(l)!); } catch (JsonException) { break; } // torn last line
        steps.Reverse(); int undone = 0;
        foreach (var s in steps)
            if (s.Op == "link" && File.Exists(s.A)) { File.Delete(s.A); undone++; }
            else if (s.Op == "move" && File.Exists(s.B) && !File.Exists(s.A)) { Directory.CreateDirectory(Path.GetDirectoryName(s.A)!); File.Move(s.B!, s.A); undone++; }
        File.Delete(JournalPath); Manifest = Load(); Log.Warn($"Recovered an interrupted deployment ({undone} steps undone)."); return undone;
    }
    private void RemoveEmptyFolders(IEnumerable<string> removed)
    {
        foreach (var d in removed.Select(Path.GetDirectoryName).Where(d => !string.IsNullOrEmpty(d)).Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(d => d!.Length))
            for (var cur = d; !string.IsNullOrEmpty(cur); cur = Path.GetDirectoryName(cur))
            {
                var full = Path.Combine(_game.DataPath, cur);
                if (!Directory.Exists(full)) continue; if (Directory.EnumerateFileSystemEntries(full).Any()) break; Directory.Delete(full);
            }
    }
    public static bool GameRunning() => System.Diagnostics.Process.GetProcessesByName("SkyrimSE").Length > 0;
}
