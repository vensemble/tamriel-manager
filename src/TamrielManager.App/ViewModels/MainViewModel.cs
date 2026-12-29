using System.Collections.ObjectModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Detection;
using TamrielManager.Core.Diagnostics;
using TamrielManager.Core.Install;
using TamrielManager.Core.Loot;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Records;
using TamrielManager.Core.Workspaces;
using TamrielManager.App.Views;

namespace TamrielManager.App.ViewModels;

public enum Page { Dashboard, Mods, Plugins, Conflicts, Files, Archives, Compare, Diagnostics, Profiles, Settings }

public sealed partial class ModRow(ModEntry mod) : ObservableObject
{
    public ModEntry Mod { get; } = mod;
    [ObservableProperty] private Severity _status = mod.Enabled ? Severity.Ok : Severity.Disabled;
    [ObservableProperty] private int _wins; [ObservableProperty] private int _losses; [ObservableProperty] private int _records;
    public string Name => Mod.Name; public bool Enabled => Mod.Enabled; public int Priority => Mod.Priority; public string Category => Mod.Category; public string Version => Mod.Version;
    public int FileCount => Mod.Files.Count; public double SizeMb => Mod.TotalSize / 1048576.0; public DateTime? Installed => Mod.InstallDate; public bool CanToggle => Mod.Kind == ModKind.Managed; public bool IsSeparator => Mod.Kind == ModKind.Separator;
    // Separators have no numbers of their own.
    public int? WinsShown => IsSeparator ? null : Wins; public int? LossesShown => IsSeparator ? null : Losses; public int? RecordsShown => IsSeparator ? null : Records; public int? FilesShown => IsSeparator ? null : FileCount; public double? SizeShown => IsSeparator ? null : SizeMb;
    public string KindText => Mod.Kind switch { ModKind.Unmanaged => "Manual install", ModKind.Overwrite => "MO2 overwrite", ModKind.Separator => "Separator", _ => "Managed" };
    public string PriorityText => Mod.Kind is ModKind.Managed or ModKind.Overwrite ? Mod.Priority.ToString() : "";
}
public sealed partial class PluginRow(PluginEntry p) : ObservableObject
{
    public PluginEntry P { get; } = p; [ObservableProperty] private Severity _status = p.Active ? Severity.Ok : Severity.Disabled; [ObservableProperty] private int _conflicts;
    public string Name => P.Name; public bool Active => P.Active; public bool CanToggle => !P.IsImplicit; public string IndexText => P.IndexText; public string TypeText => P.TypeText; public string Owner => P.Owner.Name; public int LoadIndex => P.LoadIndex;
    public int MasterCount => P.Masters.Count; public uint Records => P.Header?.DeclaredRecords ?? 0; public string Author => P.Header?.Author ?? ""; public string HeaderVersion => P.Header?.Version.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "";
}

public sealed partial class MainViewModel : ObservableObject
{
    private readonly SemaphoreSlim _gate = new(1, 1); private CancellationTokenSource? _analysis; private FolderWatcher? _watch;
    public AppPaths Paths { get; } = new(); public AppSettings Settings { get; private set; }
    [ObservableProperty] private ModSession? _session; [ObservableProperty] private Analysis? _analysisResult;
    [ObservableProperty] private bool _isBusy; [ObservableProperty] private double _progress; [ObservableProperty] private string _status = "Starting"; [ObservableProperty] private Page _page;
    [ObservableProperty] private string? _openError; [ObservableProperty] private bool _deployPending;
    public RowList<ModRow> Mods { get; } = []; public RowList<PluginRow> Plugins { get; } = []; public ObservableCollection<string> Profiles { get; } = [];
    public string ActiveProfile { get => Session?.Workspace.ActiveProfile ?? ""; set { if (value is { Length: > 0 } && Session is not null && value != Session.Workspace.ActiveProfile) _ = SwitchProfileAsync(value); } }
    public bool IsStandalone => Session?.Workspace.Kind == WorkspaceKind.Standalone; public bool HasSession => Session is not null;
    /// <summary>Raised on the UI thread whenever scan or analysis data changed.</summary>
    public event Action? Updated; public event Action<string>? ConflictFilterRequested; public event Action<IReadOnlyList<ModEntry>>? CompareRequested; public event Action<Severity?>? ModFilterRequested; public event Action<string>? DiagnosticFilterRequested;
    /// <summary>Short confirmation of something that just happened.</summary>
    public event Action<string, Severity>? Toast; public event Action<ModEntry>? ModFindRequested; public event Action<string>? PluginFindRequested;
    /// <summary>Pages subscribe when created; called before all pages are recreated so old ones can be collected.</summary>
    public void ClearPageRequests() { ConflictFilterRequested = null; CompareRequested = null; ModFilterRequested = null; DiagnosticFilterRequested = null; ModFindRequested = null; PluginFindRequested = null; }
    public void FindMod(ModEntry m) { Page = Page.Mods; ModFindRequested?.Invoke(m); } public void FindPlugin(string name) { Page = Page.Plugins; PluginFindRequested?.Invoke(name); }

    public MainViewModel()
    {
        Log.Init(Paths.Logs); Settings = Json.Load<AppSettings>(Paths.Settings) ?? new AppSettings(); Settings.ModInfo = new(Settings.ModInfo, StringComparer.OrdinalIgnoreCase);
    }
    public void SaveSettings() => Json.Save(Paths.Settings, Settings);

    // ---- operation plumbing ----
    private async Task<bool> Exclusive(string title, Action<IProgress<(double, string)>> work)
    {
        _analysis?.Cancel(); await _gate.WaitAsync(); IsBusy = true; Status = title; Progress = 0;
        try { var p = Reporter(); await Task.Run(() => work(p)); return true; }
        catch (OperationCanceledException) { return false; }
        catch (Exception e) { Log.Error(title, e); Status = "Failed: " + title; Dialogs.Error(title + " failed", e.Message); return false; }
        finally { IsBusy = false; _gate.Release(); }
    }
    private IProgress<(double, string)> Reporter() => new Throttled(new Progress<(double, string)>(v => { if (IsBusy) { Progress = v.Item1; Status = v.Item2; } }));
    private sealed class Throttled(IProgress<(double, string)> inner) : IProgress<(double, string)>
    { private long _last; public void Report((double, string) v) { var n = Environment.TickCount64; if (n - Interlocked.Read(ref _last) < 60 && v.Item1 < 1) return; Interlocked.Exchange(ref _last, n); inner.Report(v); } }

    public async Task OpenAsync()
    {
        OpenError = null; ModSession? s = null; string? err = null; _watch?.Dispose(); _analysis?.Cancel(); await _gate.WaitAsync(); IsBusy = true; Status = "Looking for Skyrim";
        try { s = await Task.Run(() => { var x = ModSession.Open(Settings, Paths); x.Refresh(Reporter()); return x; }); }
        catch (Exception e) { Log.Error("Opening the setup failed", e); err = e.Message; }
        finally { IsBusy = false; _gate.Release(); }
        Session = s; AnalysisResult = null; OpenError = err; Status = err is null ? "Ready" : "No setup is open"; Rebuild();
        if (s is null) { Page = Page.Settings; return; }
        StartWatching(); await AnalyzeIfAuto();
    }
    private void StartWatching()
    {
        _watch?.Dispose(); _watch = null; if (Session is null || !Settings.WatchFolders) return;
        _watch = new FolderWatcher([Session.Workspace.ModsPath, Session.Game.DataPath, Path.GetDirectoryName(Session.Workspace.PluginsTxt)!], () => App.Current.Dispatcher.InvokeAsync(async () => { if (IsBusy) return; Toast?.Invoke("Files changed on disk. The list was refreshed.", Severity.Info); await RefreshAsync(); }));
    }
    private void Rebuild()
    {
        var a = AnalysisResult; var wins = new Dictionary<string, int>(); var losses = new Dictionary<string, int>(); var recs = new Dictionary<string, int>();
        void Inc(Dictionary<string, int> d, string k) => d[k] = d.GetValueOrDefault(k) + 1;
        if (a is not null)
        {
            foreach (var c in a.Files.Conflicts.Where(c => c.MultiMod && c.Kind != FileConflictKind.Identical)) { if (!c.Winner.IsGame) Inc(wins, c.Winner.Mod.Id); foreach (var l in c.Losers.Where(l => !l.IsGame).Select(l => l.Mod.Id).Distinct()) if (l != c.Winner.Mod.Id) Inc(losses, l); }
            foreach (var c in a.Records.Conflicts.Where(c => c.Severity >= Severity.Warning)) foreach (var id in c.Lost.Where(l => !l.Acknowledged).Select(l => l.Loser.Owner.Id).Append(c.Winner.Owner.Id).Distinct()) Inc(recs, id);
        }
        Mods.Replace((Session?.Mods.Where(m => m.Kind != ModKind.Game) ?? []).Select(m => new ModRow(m) { Status = a?.ModStatus.GetValueOrDefault(m.Id, Severity.Disabled) ?? (m.Enabled ? Severity.Ok : Severity.Disabled), Wins = wins.GetValueOrDefault(m.Id), Losses = losses.GetValueOrDefault(m.Id), Records = recs.GetValueOrDefault(m.Id) }));
        var issues = Session?.LoadOrderIssues.Select(i => i.Plugin).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? []; var pc = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var worst = new Dictionary<string, Severity>(StringComparer.OrdinalIgnoreCase); void Up(string? n, Severity s) { if (n is not null && s > worst.GetValueOrDefault(n)) worst[n] = s; }
        foreach (var c in a?.Records.Conflicts.Where(c => c.Severity >= Severity.Warning) ?? []) foreach (var n in c.Lost.Where(l => !l.Acknowledged).Select(l => l.Loser.Name).Append(c.Winner.Name).Distinct()) { Inc(pc, n); Up(n, c.Severity); }
        foreach (var d in a?.Diagnostics.Where(d => d.Severity >= Severity.Warning) ?? []) Up(d.Plugin, d.Severity);
        Plugins.Replace((Session?.Plugins ?? []).Select(p => new PluginRow(p) { Status = !p.Active ? Severity.Disabled : issues.Contains(p.Name) ? Severity.Critical : worst.GetValueOrDefault(p.Name) is var w && w > Severity.Ok ? w : Severity.Ok, Conflicts = pc.GetValueOrDefault(p.Name) }));
        if (Session is { } ses) { var ms = ses.Mods; var ps = ses.Plugins; _sources = new(() => ses.FileEngine.BuildSources(ses.Game, ms, ps)); }
        Profiles.Clear(); foreach (var p in Session?.Workspace.Profiles ?? []) Profiles.Add(p);
        _ = UpdateDeployPending();
        OnPropertyChanged(nameof(ActiveProfile)); OnPropertyChanged(nameof(IsStandalone)); OnPropertyChanged(nameof(HasSession)); Updated?.Invoke();
    }

    private int _deployCheck;
    /// <summary>Comparing the plan with the disk touches every deployed file, so it runs in the background.</summary>
    private async Task UpdateDeployPending()
    {
        int v = ++_deployCheck; if (Session is not { Workspace: StandaloneWorkspace w } s) { DeployPending = false; return; } var mods = s.Mods;
        try { var r = await Task.Run(() => w.Deployer.NeedsRecovery || !w.Deployer.Plan(mods).IsEmpty); if (v == _deployCheck) DeployPending = r; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { Log.Warn($"Deployment state could not be checked: {e.Message}"); if (v == _deployCheck) DeployPending = true; }
    }

    [RelayCommand] public async Task RefreshAsync()
    {
        if (Session is not { } s) { await OpenAsync(); return; }
        if (await Exclusive("Scanning mods", p => s.Refresh(p))) { Rebuild(); await AnalyzeIfAuto(); }
    }
    private Task AnalyzeIfAuto() { if (Settings.AutoAnalyze) return AnalyzeAsync(); Status = "Ready. Run an analysis to see conflicts."; return Task.CompletedTask; }
    [RelayCommand] public async Task AnalyzeAsync()
    {
        if (Session is not { } s) return; _analysis?.Cancel(); var cts = _analysis = new CancellationTokenSource(); await _gate.WaitAsync(); if (cts.IsCancellationRequested) { _gate.Release(); return; } IsBusy = true; Status = "Analyzing";
        try { var p = Reporter(); var r = await Task.Run(() => s.Analyze(Settings.AnalyzeRecords, p, cts.Token), cts.Token); AnalysisResult = r; Status = $"Analysis finished in {r.Elapsed.TotalSeconds:F1} s"; Rebuild(); _ = TrimAsync(cts.Token); }
        catch (OperationCanceledException) { Status = "Analysis cancelled"; }
        catch (Exception e) { Log.Error("Analysis", e); Status = "Analysis failed"; Dialogs.Error("Analysis failed", e.GetBaseException().Message); }
        finally { IsBusy = false; _gate.Release(); }
    }
    /// <summary>An analysis leaves a lot of short-lived memory behind. Hand it back to Windows once things are quiet, because the game may start next.</summary>
    private static async Task TrimAsync(CancellationToken superseded)
    {
        try { await Task.Delay(2000, superseded); } catch (OperationCanceledException) { return; }
        await Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true));
    }
    [RelayCommand] private void Cancel() => _analysis?.Cancel();
    [RelayCommand] public void Go(Page p) => Page = p;
    public void ShowConflicts(string filter) { Page = Page.Conflicts; ConflictFilterRequested?.Invoke(filter); }
    public void ShowMods(Severity? s) { Page = Page.Mods; ModFilterRequested?.Invoke(s); }
    public void ShowDiagnostics(string category) { Page = Page.Diagnostics; DiagnosticFilterRequested?.Invoke(category); }
    public void Compare(IReadOnlyList<ModEntry> mods) { Page = Page.Compare; CompareRequested?.Invoke(mods); }

    private Lazy<IReadOnlyList<FileSource>> _sources = new(() => []);
    /// <summary>Every file container in rank order, including archives the game does not load.</summary>
    public IReadOnlyList<FileSource> Sources => _sources.Value;
    /// <summary>Resolves a Data-relative path like the game does, but looks in <paramref name="prefer"/> first. Call off the UI thread.</summary>
    public FileProvider? FindFile(string path, ModEntry? prefer) => Sources.Reverse().OrderBy(x => x.Mod == prefer ? 0 : 1).Where(x => x.Loaded || x.Mod == prefer && x.Problem is null).Select(x =>
        x.ArchivePath is null ? x.Mod.Files.Where(f => f.RelativePath.Equals(path, StringComparison.OrdinalIgnoreCase)).Select(f => new FileProvider(x, f.RelativePath, f.Size)).FirstOrDefault()
        : Session!.Archives.Get(x.ArchivePath) is var a && a.Contains(path) ? new FileProvider(x, path, 0, a) : null).FirstOrDefault(f => f is not null);

    // ---- mods ----
    private List<ModEntry> Managed() => Session!.Mods.Where(m => m.Kind is not (ModKind.Game or ModKind.Unmanaged)).ToList();
    private bool Writable() { if (Session?.Workspace.ReadOnlyReason is { } why) { Dialogs.Info("Mods cannot be changed here", why); return false; } return Session is not null; }
    public async Task SetEnabledAsync(IEnumerable<ModEntry> mods, bool on)
    {
        if (!Writable()) return; var l = mods.Where(m => m.Kind == ModKind.Managed && m.Enabled != on).ToList(); if (l.Count == 0) return; var s = Session!;
        var what = l.Count == 1 ? l[0].Name : $"{l.Count} mods"; await Change($"{(on ? "Enable" : "Disable")} {what}", $"{what} {(on ? "enabled" : "disabled")}", () => { foreach (var m in l) m.Enabled = on; try { s.SaveMods(Managed(), $"{(on ? "Enable" : "Disable")} {l.Count} mod(s)"); } catch { foreach (var m in l) m.Enabled = !on; throw; } });
    }
    public async Task MoveModsAsync(IReadOnlyList<ModEntry> moved, int target)
    {
        if (!Writable() || moved.Count == 0) return; var all = Managed(); var ov = all.Where(m => m.Kind == ModKind.Overwrite).ToList(); all.RemoveAll(ov.Contains); var before = all.Take(Math.Clamp(target, 0, all.Count)).Count(m => !moved.Contains(m));
        var l = all.Where(m => !moved.Contains(m)).ToList(); l.InsertRange(before, moved.OrderBy(m => m.Priority)); l.AddRange(ov); var s = Session!; await Change("Change install priority", "Install priority changed", () => s.SaveMods(l, "Change install priority"));
    }
    private async Task Change(string title, string done, Action work) { _watch?.Pause(); try { if (await Exclusive(title, _ => work())) { Toast?.Invoke(done, Severity.Ok); Rebuild(); await AnalyzeIfAuto(); } else Rebuild(); } finally { _watch?.Resume(); } }

    public async Task InstallAsync(string source)
    {
        if (!Writable()) return; var s = Session!; StagedPackage? pkg = null; Directory.CreateDirectory(Paths.Temp);
        if (!await Exclusive($"Reading {Path.GetFileName(source)}", p => pkg = ModInstaller.Stage(source, Paths.Temp, p)) || pkg is null) return;
        using (pkg)
        {
            FomodInstaller? f = null; if (pkg.FomodConfig is not null) try { f = new FomodInstaller(pkg.FomodConfig, n => s.Plugins.FirstOrDefault(x => x.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) is { } pl ? pl.Active ? "Active" : "Inactive" : s.Mods.Any(m => m.Enabled && m.Files.Any(x => x.RelativePath.Equals(n, StringComparison.OrdinalIgnoreCase))) ? "Active" : "Missing", s.Game.Version); }
                catch (Exception e) when (e is System.Xml.XmlException or InvalidDataException) { Log.Error("Installer script could not be read", e); Dialogs.Info("Installer script is damaged", $"{e.Message}\n\nYou can still install the files manually."); }
            var d = new InstallDialog(pkg, f, s.Workspace.ModsPath) { Owner = App.Current.MainWindow }; if (d.ShowDialog() != true) { Status = "Installation cancelled"; return; }
            await Change($"Installing {d.ModName}", $"{d.ModName} installed", () =>
            {
                ModInstaller.Commit(pkg, s.Workspace.ModsPath, d.ModName, d.ContentRoot, d.Files, s.Workspace.Kind); s.Refresh();
                var l = Managed(); var m = l.First(x => x.Id.Equals(SafeFile.SanitizeName(d.ModName), StringComparison.OrdinalIgnoreCase)); m.Enabled = d.EnableAfter; s.SaveMods(l, $"Install {d.ModName}");
                if (d.EnableAfter && s.Plugins.Any(p => p.Owner.Id == m.Id && !p.Active)) { var ps = s.Plugins.ToList(); foreach (var p in ps.Where(p => p.Owner.Id == m.Id)) p.Active = true; s.SavePlugins(ps, $"Activate plugins of {d.ModName}"); }
            });
        }
    }
    /// <summary>Replaceable so that tests do not fill the Recycle Bin.</summary>
    internal Action<string> Recycle { get; set; } = p => Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(p, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    public async Task UninstallAsync(IReadOnlyList<ModEntry> mods)
    {
        if (!Writable()) return; var l = mods.Where(m => m.Kind == ModKind.Managed).ToList(); if (l.Count == 0) return; var s = Session!; var ids = l.Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var dep = s.Plugins.Where(p => p.Active && !ids.Contains(p.Owner.Id) && p.Masters.Any(x => s.Plugins.Any(q => ids.Contains(q.Owner.Id) && q.Name.Equals(x, StringComparison.OrdinalIgnoreCase)))).Select(p => p.Name).ToList();
        var linked = (s.Workspace as StandaloneWorkspace)?.Deployer.Manifest.Files.Values.Any(f => ids.Contains(f.Mod)) == true;
        if (!Dialogs.Confirm($"Uninstall {(l.Count == 1 ? l[0].Name : l.Count + " mods")}?", "The mod folders are moved to the Recycle Bin, so you can restore them.\n\n" + string.Join("\n", l.Take(12).Select(m => "•  " + m.Name)) + (l.Count > 12 ? $"\n…and {l.Count - 12} more" : "") + (dep.Count > 0 ? $"\n\nThese active plugins depend on them and will stop working: {string.Join(", ", dep)}" : "") + (linked ? "\n\nTheir files are also removed from the game folder." : ""), "Uninstall", true)) return;
        await Change("Uninstalling", $"{(l.Count == 1 ? l[0].Name : $"{l.Count} mods")} moved to the Recycle Bin", () =>
        {
            foreach (var m in l) m.Enabled = false; s.SaveMods(Managed(), $"Uninstall {string.Join(", ", l.Select(m => m.Name).Take(5))}");
            if (linked && s.Workspace is StandaloneWorkspace w)
            {
                // Remove only these mods' links; unrelated pending changes stay pending.
                var plan = w.Deployer.Plan(s.Mods); var mine = plan.Remove.Where(r => ids.Contains(w.Deployer.Manifest.Files[r].Mod)).ToList(); var set = mine.ToHashSet(StringComparer.OrdinalIgnoreCase);
                w.Deployer.Apply(new(mine, plan.Add.Where(a => set.Contains(a.Key)).ToDictionary(StringComparer.OrdinalIgnoreCase), [], plan.UserModified, []));
            }
            foreach (var m in l) Recycle(m.RootPath); s.Refresh();
        });
    }
    public void SetModInfo(ModEntry m, string category, string notes)
    {
        if (m.Category == category && m.Notes == notes) return; m.Category = category; m.Notes = notes; Settings.ModInfo[m.Id] = new UserModInfo { Category = category, Notes = notes }; SaveSettings();
    }
    [RelayCommand] public async Task DeployAsync()
    {
        if (Session?.Workspace is not StandaloneWorkspace w) return; var s = Session;
        if (w.Deployer.NeedsRecovery) { await RecoverAsync(); return; }
        var p = w.Deployer.Plan(s.Mods); if (p.IsEmpty) { Dialogs.Info("Nothing to deploy", "The game folder already matches your mod selection."); return; }
        var text = $"{p.Add.Count:N0} files will be linked into Data and {p.Remove.Count:N0} outdated links removed.\nOriginal game files are not touched.";
        if (p.Displace.Count > 0) text += $"\n\n{p.Displace.Count:N0} existing files that are not managed here will be moved to a safe place and restored when the mod is disabled."; if (p.UserModified.Count > 0) text += $"\n\n{p.UserModified.Count:N0} deployed files were changed since the last deployment. Your versions are kept in the “rescued” folder."; if (p.Blocked.Count > 0) text += $"\n\n{p.Blocked.Count:N0} files are withheld because they would replace original game files.";
        if (!Path.GetPathRoot(w.ModsPath)!.Equals(Path.GetPathRoot(s.Game.RootPath), StringComparison.OrdinalIgnoreCase)) text += "\n\nThe mod folder is on another drive, so files are copied and use additional disk space.";
        if (!Dialogs.Confirm("Deploy to the game folder?", text, "Deploy")) return; await Change("Deploying", "The game folder matches your mod selection", () => { w.Deployer.Apply(p, Reporter()); s.Refresh(); });
    }
    [RelayCommand] public async Task RecoverAsync()
    {
        if (Session?.Workspace is not StandaloneWorkspace w || !w.Deployer.NeedsRecovery) { Dialogs.Info("Nothing to recover", "The last deployment finished normally."); return; }
        if (Dialogs.Confirm("Undo the interrupted deployment?", "The unfinished steps are reversed and your own files are put back where they were.", "Recover")) { var s = Session; await Change("Recovering", "The interrupted deployment was undone", () => { w.Deployer.Recover(); s.Refresh(); }); }
    }

    // ---- plugins ----
    private bool PluginsWritable() { if (Session?.Workspace is ModOrganizerWorkspace { ReadOnlyReason: { } why }) { Dialogs.Info("Plugins cannot be changed now", why); return false; } return Session is not null; }
    public async Task SetActiveAsync(IEnumerable<PluginEntry> plugins, bool on)
    {
        if (!PluginsWritable()) return; var s = Session!; var l = plugins.Where(p => !p.IsImplicit && p.Active != on).ToList(); if (l.Count == 0) return;
        if (on)
        {
            // Offer to bring inactive masters along; missing ones cannot be fixed here.
            var need = new HashSet<PluginEntry>(); var q = new Queue<PluginEntry>(l); var missing = new List<string>();
            while (q.TryDequeue(out var p)) foreach (var m in p.Masters) { var e = s.Plugins.FirstOrDefault(x => x.Name.Equals(m, StringComparison.OrdinalIgnoreCase)); if (e is null) missing.Add($"{p.Name} needs {m}"); else if (!e.Active && !l.Contains(e) && need.Add(e)) q.Enqueue(e); }
            if (missing.Count > 0 && !Dialogs.Confirm("Activate with missing masters?", "The game crashes on startup when a master is missing:\n\n" + string.Join("\n", missing.Distinct().Select(m => "•  " + m)), "Activate anyway", true)) { Rebuild(); return; }
            if (need.Count > 0 && Dialogs.Confirm("Activate required masters too?", string.Join("\n", need.Select(n => "•  " + n.Name)), "Activate masters")) l.AddRange(need);
        }
        else
        {
            var dep = s.Plugins.Where(p => p.Active && !l.Contains(p) && p.Masters.Any(m => l.Any(x => x.Name.Equals(m, StringComparison.OrdinalIgnoreCase)))).ToList();
            if (dep.Count > 0 && !Dialogs.Confirm("Other plugins depend on this", "These active plugins would lose a master and crash the game:\n\n" + string.Join("\n", dep.Select(d => "•  " + d.Name)), "Deactivate anyway", true)) { Rebuild(); return; }
        }
        await Change($"{(on ? "Activate" : "Deactivate")} plugins", $"{(l.Count == 1 ? l[0].Name : $"{l.Count} plugins")} {(on ? "activated" : "deactivated")}", () => { foreach (var p in l) p.Active = on; try { s.SavePlugins(s.Plugins, $"{(on ? "Activate" : "Deactivate")} {l.Count} plugin(s)"); } catch { foreach (var p in l) p.Active = !on; throw; } });
    }
    public async Task MovePluginsAsync(IReadOnlyList<PluginEntry> moved, int target)
    {
        if (!PluginsWritable() || moved.Count == 0) return; var s = Session!; var all = s.Plugins.ToList(); var at = all.Take(Math.Clamp(target, 0, all.Count)).Count(p => !moved.Contains(p)); var l = all.Where(p => !moved.Contains(p)).ToList(); l.InsertRange(at, moved.OrderBy(p => p.LoadIndex));
        if (l.SequenceEqual(all)) return; if (LoadOrder.CheckMove(l, moved.ToList()) is { } why) { Dialogs.Info("This position is not allowed", why); return; } await Change("Change load order", "Load order changed", () => s.SavePlugins(l, "Change load order"));
    }
    [RelayCommand] public async Task SortPluginsAsync()
    {
        if (!PluginsWritable()) return; var s = Session!; SortResult? r = null;
        if (!await Exclusive("Calculating load order", _ => { var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); foreach (var m in s.Mods.Where(m => m.Enabled)) foreach (var f in m.Files) files[f.RelativePath] = Path.Combine(m.RootPath, f.RelativePath); r = LoadOrder.Sort(s.Plugins, s.Masterlist?.Rules(s.Plugins, new ConditionEvaluator(s.Game, files, s.Plugins)) ?? []); }) || r is null) return;
        var by = s.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase); var order = r.Order.Select(n => by[n]).ToList(); var moved = order.Select((p, i) => (p, i)).Where(x => x.p.LoadIndex != x.i).ToList(); Status = "Ready";
        var basis = s.Masterlist is null ? "Sorted by master dependencies only. Download the LOOT masterlist in Settings for community rules." : "Sorted by master dependencies and LOOT masterlist rules."; var warn = r.Warnings.Count > 0 ? "\n\nNotes:\n" + string.Join("\n", r.Warnings.Take(8)) : "";
        if (moved.Count == 0) { Dialogs.Info("Load order is already sorted", basis + warn); return; }
        if (Dialogs.Confirm($"Move {moved.Count} plugins?", basis + "\n\n" + string.Join("\n", moved.Take(18).Select(x => $"{x.p.Name}:  {x.p.LoadIndex} → {x.i}")) + (moved.Count > 18 ? $"\n…and {moved.Count - 18} more" : "") + warn, "Apply order")) await Change("Apply sorted load order", "Load order sorted", () => s.SavePlugins(order, "Sort load order"));
    }
    [RelayCommand] private void LaunchLoot()
    {
        if (Session is null) return; var exe = Masterlist.FindLoot(Settings.LootExe); if (exe is null) { Dialogs.Info("LOOT was not found", "Install LOOT, or select LOOT.exe in Settings."); return; }
        if (Session.Workspace.Kind == WorkspaceKind.ModOrganizer2) { Dialogs.Info("Start LOOT from Mod Organizer 2", "LOOT only sees MO2's mods when MO2 launches it."); return; }
        Process.Start(new ProcessStartInfo(exe) { ArgumentList = { $"--game-path={Session.Game.RootPath}", "--game=Skyrim Special Edition" } });
    }
    [RelayCommand] private async Task DownloadMasterlistAsync()
    {
        if (!Dialogs.Confirm("Download the LOOT masterlist?", $"The community masterlist is downloaded from GitHub:\n{Masterlist.DownloadUrl}\n\nNo information about your setup is sent.", "Download")) return;
        if (await Exclusive("Downloading masterlist", _ => Masterlist.DownloadAsync(Paths).GetAwaiter().GetResult())) { Session?.ReloadMasterlist(); Status = "Masterlist updated"; Updated?.Invoke(); await AnalyzeIfAuto(); }
    }

    // ---- profiles ----
    public async Task SwitchProfileAsync(string name)
    {
        var s = Session!; await Change($"Switching to {name}", $"Now using profile {name}", () => { s.Backups.Create($"Before switching to {name}", s.Workspace.StateFiles); s.Workspace.SwitchProfile(name); s.Refresh(); }); if (s.Workspace is ModOrganizerWorkspace) { Settings.Mo2Profile = s.Workspace.ActiveProfile; SaveSettings(); }
    }
    public async Task ProfileOp(string title, Action<IWorkspace> op) { var s = Session!; await Exclusive(title, _ => { s.Backups.Create(title, s.Workspace.StateFiles); op(s.Workspace); }); Status = "Ready"; Rebuild(); }
    public async Task RestoreAsync(BackupInfo b) { var s = Session!; if (await Exclusive("Restoring backup", _ => s.Backups.Restore(b))) await OpenAsync(); }
}

/// <summary>Coalesces file system events and reports once things have been quiet for a moment.</summary>
public sealed class FolderWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _w = []; private readonly System.Threading.Timer _t; private DateTime _ignoreUntil;
    public FolderWatcher(IEnumerable<string> folders, Action changed)
    {
        _t = new(_ => { if (DateTime.UtcNow > _ignoreUntil) changed(); });
        foreach (var f in folders.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            try
            {
                var w = new FileSystemWatcher(f) { IncludeSubdirectories = true, InternalBufferSize = 65536, NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                FileSystemEventHandler h = (_, e) => { if (DateTime.UtcNow > _ignoreUntil && !e.Name!.EndsWith(".tm-tmp") && !e.Name.StartsWith(".installing-")) _t.Change(1500, Timeout.Infinite); };
                w.Created += h; w.Deleted += h; w.Changed += h; w.Renamed += (s, e) => h(s, e); w.Error += (_, _) => _t.Change(1500, Timeout.Infinite); w.EnableRaisingEvents = true; _w.Add(w);
            }
            catch (Exception e) when (e is IOException or ArgumentException) { Log.Warn($"Cannot watch {f}: {e.Message}"); }
    }
    public void Pause() => _ignoreUntil = DateTime.MaxValue; public void Resume() => _ignoreUntil = DateTime.UtcNow.AddSeconds(1);
    public void Dispose() { foreach (var w in _w) w.Dispose(); _t.Dispose(); }
}
