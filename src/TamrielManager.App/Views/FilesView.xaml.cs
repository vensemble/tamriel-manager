using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using TamrielManager.App.Controls;
using TamrielManager.Core.Conflicts;

namespace TamrielManager.App.Views;

public sealed class FolderNode(string name) { public string Name { get; } = name; public SortedDictionary<string, FolderNode> Kids { get; } = new(StringComparer.OrdinalIgnoreCase); public List<FileRow> Files { get; } = []; }
public sealed record FileRow(FileProvider File, bool Active, string? OverriddenBy)
{
    public string Path => File.Path; public string Name => System.IO.Path.GetFileName(File.Path); public string Type => FileTypes.Describe(File.Path); public long Size => File.Size; public string From => File.Source.Label;
    public DateTime Modified => System.IO.File.GetLastWriteTime(File.FullPath); // archive entries carry no date, so the archive's own date is shown
    public Severity Severity => !File.Source.Loaded || !File.Mod.Enabled ? Severity.Disabled : OverriddenBy is not null ? Severity.Warning : Severity.Ok; public string State => !File.Mod.Enabled ? "Mod disabled" : !File.Source.Loaded ? "Archive not loaded" : OverriddenBy is null ? "In use" : $"Overridden by {OverriddenBy}";
    /// <summary>Builds the folder tree; for the combined view only the winning copy of every path is listed.</summary>
    public static (FolderNode Root, int Count) Build(IEnumerable<FileProvider> files, Func<string, FileProvider?> winner, bool onlyWinners)
    {
        var root = new FolderNode("Data"); int n = 0; var cache = new Dictionary<string, FolderNode>(StringComparer.OrdinalIgnoreCase) { [""] = root }; FolderNode Dir(string d) { if (cache.TryGetValue(d, out var x)) return x; var p = Dir(System.IO.Path.GetDirectoryName(d) ?? ""); var name = System.IO.Path.GetFileName(d); if (!p.Kids.TryGetValue(name, out x)) p.Kids[name] = x = new(name); return cache[d] = x; }
        foreach (var f in files) { var w = winner(f.Path); bool on = w is null || w.Source == f.Source; if (onlyWinners && !on) continue; Dir(System.IO.Path.GetDirectoryName(f.Path) ?? "").Files.Add(new(f, on, on ? null : w!.Mod.Name)); n++; } return (root, n);
    }
    public static TreeViewItem Node(FolderNode f, bool open = false) { var t = new TreeViewItem { Header = f.Name, Tag = f }; if (f.Kids.Count > 0) t.Items.Add("…"); void Fill() { if (t.Items.Count == 1 && t.Items[0] is string) { t.Items.Clear(); foreach (var k in f.Kids.Values) t.Items.Add(Node(k)); } } t.Expanded += (_, _) => Fill(); if (open) { Fill(); t.IsExpanded = true; } return t; }
    public static IEnumerable<FileRow> All(FolderNode f) => f.Files.Concat(f.Kids.Values.SelectMany(All));
}
public partial class FilesView : PageBase, IDemo
{
    private FolderNode? _root; private int _v; private bool _loading; private sealed record Choice(string Label, ModEntry? Mod, bool Game) { public override string ToString() => Label; }
    public FilesView()
    {
        InitializeComponent(); Source.SelectionChanged += async (_, _) => { if (!_loading) await Load(); }; var f = Debounce(Find); Search.TextChanged += (_, _) => f(); Tree.SelectedItemChanged += (_, _) => { if (Search.Text.Length == 0) List(); }; Grid1.SelectionChanged += async (_, _) => await Preview.ShowAsync((Grid1.SelectedItem as FileRow)?.File); Grid1.ContextMenu = new ContextMenu();
        Grid1.ContextMenuOpening += (_, e) => { if (Grid1.SelectedItem is not FileRow r) { e.Handled = true; return; } var m = new ContextMenu(); m.Items.Add(Item("Save a copy…", () => SaveCopy(r.File))); m.Items.Add(Item("Show in Explorer", () => Reveal(r.File.FullPath))); m.Items.Add(Item("Copy path", () => System.Windows.Clipboard.SetText(r.Path))); m.Items.Add(Item("Show conflicts for this file", () => Vm.ShowConflicts("Files:mod=" + r.Path))); Grid1.ContextMenu = m; };
    }
    internal static void SaveCopy(FileProvider f) { var d = new SaveFileDialog { FileName = System.IO.Path.GetFileName(f.Path) }; if (d.ShowDialog() != true) return; if (d.FileName.StartsWith(Vm.Session!.Game.DataPath, StringComparison.OrdinalIgnoreCase)) { Dialogs.Info("Choose another folder", "Copies are not saved into the game folder, to protect your installation."); return; } try { File.WriteAllBytes(d.FileName, Vm.Session!.FileEngine.Read(f)); Vm.Status = "Saved " + d.FileName; } catch (IOException e) { Dialogs.Error("The copy was not saved", e.Message); } }
    protected override async void Refresh()
    {
        _loading = true; var keep = (Source.SelectedItem as Choice)?.Label; Source.Items.Clear(); Source.Items.Add(new Choice("Everything the game sees", null, false)); Source.Items.Add(new Choice("Original game files", null, true)); foreach (var m in Vm.Session?.Mods.Where(m => m.IsMod).OrderBy(m => m.Name) ?? Enumerable.Empty<ModEntry>()) Source.Items.Add(new Choice(m.Name, m, false)); Source.SelectedItem = Source.Items.Cast<Choice>().FirstOrDefault(c => c.Label == keep) ?? Source.Items[0]; _loading = false; await Load();
    }
    private async Task Load()
    {
        if (Vm.Session is not { } s || Source.SelectedItem is not Choice c) return; int v = ++_v; Count.Text = "Reading archives…"; Tree.Items.Clear(); Grid1.ItemsSource = null;
        try
        {
            var (root, n) = await Task.Run(() =>
            {
                var src = Vm.Sources; var win = new Dictionary<string, FileProvider>(StringComparer.OrdinalIgnoreCase); foreach (var x in src.Where(x => x.Loaded)) foreach (var f in s.FileEngine.FilesOf(x)) win[f.Path] = f; if (s.Workspace.DeploymentDecidesWinners) foreach (var k in Vm.AnalysisResult?.Files.Conflicts ?? []) win[k.Path] = k.Winner; IEnumerable<FileProvider> files = c.Mod is null && !c.Game ? win.Values : c.Game ? src.Where(x => x.Mod.Kind == ModKind.Game).SelectMany(s.FileEngine.FilesOf) : (src.Any(x => x.Mod.Id == c.Mod!.Id) ? src.Where(x => x.Mod.Id == c.Mod!.Id) : [new FileSource { Mod = c.Mod! }]).SelectMany(s.FileEngine.FilesOf);
                return FileRow.Build(files, p => win.GetValueOrDefault(p), c.Mod is null && !c.Game);
            }); if (v != _v) return; _root = root; Count.Text = $"{n:N0} files"; var t = FileRow.Node(root, true); Tree.Items.Add(t); t.IsSelected = true; if (Search.Text.Length > 0) Find(); else List();
        }
        catch (Exception e) when (e is IOException or InvalidDataException) { Count.Text = e.Message; }
    }
    private void List() => Grid1.ItemsSource = (Tree.SelectedItem as TreeViewItem)?.Tag is FolderNode f ? f.Files.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToList() : null;
    private void Find() { if (_root is null) return; var q = Search.Text.Trim(); if (q.Length < 2) { List(); return; } var l = FileRow.All(_root).Where(r => Has(r.Path, q)).Take(5000).ToList(); Grid1.ItemsSource = l; Count.Text = l.Count == 5000 ? "First 5,000 matches" : $"{l.Count:N0} matches"; }
    public IReadOnlyList<string> DemoStates => ["Texture", "Mesh"];
    public async Task ShowDemo(string n) { for (int i = 0; i < 60 && _root is null; i++) await Task.Delay(100); Search.Text = n == "Mesh" ? @"meshes\weapons\iron\" : @"textures\weapons\iron\"; await Task.Delay(500); Grid1.SelectedIndex = n == "Mesh" ? Math.Max(0, Grid1.Items.Cast<FileRow>().ToList().FindIndex(r => r.Name.Contains("sword"))) : 0; await Task.Delay(2000); }
}
