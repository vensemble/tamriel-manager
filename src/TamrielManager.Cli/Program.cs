using TamrielManager.Core.Detection;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Preview;
using TamrielManager.Core.Workspaces;

// Read-only command line front end: detect | analyze [--mo2 path\ModOrganizer.ini] [--game path] [--no-records]
if (args is [NifPreview.WorkerSwitch, var i, var o]) return NifPreview.RunWorker(i, o);
string? Opt(string n) { var k = Array.IndexOf(args, n); return k >= 0 && k + 1 < args.Length ? args[k + 1] : null; }
var paths = new AppPaths(); Log.Init(paths.Logs);
switch (args.FirstOrDefault())
{
    case "detect":
        foreach (var g in GameDetector.DetectAll()) Console.WriteLine($"{g}\n  store {g.Store}, language {g.Language}, {g.CreationClubPlugins} Creation Club plugins, {g.IniArchives.Count} INI archives");
        foreach (var m in ModOrganizerWorkspace.FindInstances()) Console.WriteLine($"MO2: {m}");
        return 0;
    case "analyze":
        var settings = Json.Load<AppSettings>(paths.Settings) ?? new AppSettings();
        if (Opt("--mo2") is { } mo2) { settings.Workspace = WorkspaceKind.ModOrganizer2; settings.Mo2Ini = mo2; }
        if (Opt("--game") is { } game) settings.GamePath = game;
        var sw = System.Diagnostics.Stopwatch.StartNew(); var s = ModSession.Open(settings, paths); s.Refresh();
        Console.WriteLine($"{s.Game}\n{s.Workspace.Title}\nScan {sw.ElapsedMilliseconds} ms: {s.Mods.Count} entries, {s.Mods.Sum(m => m.Files.Count)} files, {s.Plugins.Count} plugins");
        foreach (var p in s.Plugins) Console.WriteLine($"  {p.IndexText,-7}{(p.Active ? "*" : " ")} {p.Name,-34} {p.TypeText,-14} {p.Owner.Name}");
        var a = s.Analyze(!args.Contains("--no-records"));
        Console.WriteLine($"\nAnalysis {a.Elapsed.TotalSeconds:F1}s: {a.FileConflictCount} file conflicts, {a.VanillaFilesReplaced} original files replaced, {a.RecordConflictCount} record conflicts, {a.Records.VanillaOverrides} original records overridden");
        foreach (var c in a.Files.Conflicts.Take(25)) Console.WriteLine($"  [{c.Severity}/{c.Kind}] {c.Path}\n      {string.Join(" -> ", c.Providers.Select(p => p.Source.Label))}\n      {c.Explanation}");
        foreach (var c in a.Records.Conflicts.Take(25)) { Console.WriteLine($"  [{c.Severity}/{c.Kind}] {c.TypeText} {c.EditorId} \"{c.Name}\" [{c.FormKey}]\n      {c.PluginsText}\n      {c.Explanation}"); foreach (var l in c.Lost.Take(4)) Console.WriteLine($"        {l.Field}: {l.Loser.Name} = {l.LoserValue.ReplaceLineEndings(" | ")}  =>  {l.WinnerValue.ReplaceLineEndings(" | ")} {l.Detail}"); }
        foreach (var d in a.Diagnostics) Console.WriteLine($"  ({d.Severity}) {d.Category} - {d.Subject}: {d.Title}. {d.Explanation}");
        Console.WriteLine($"Peak memory {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB"); return 0;
    default: Console.WriteLine("tamriel-cli detect | analyze [--mo2 ModOrganizer.ini] [--game folder] [--no-records]"); return 1;
}
