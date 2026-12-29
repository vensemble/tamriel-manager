using Microsoft.Win32;
using TamrielManager.Core.Conflicts;

namespace TamrielManager.App.Views;

public partial class ArchivesView : PageBase, IDemo
{
    public sealed record Arc(string Name, string Info, FileSource Source); private List<FileRow> _rows = []; private readonly List<Arc> _extra = []; private int _v;
    public ArchivesView()
    {
        InitializeComponent(); Arcs.SelectionChanged += async (_, _) => await Load(); var f = Debounce(Apply); Search.TextChanged += (_, _) => f(); Files.SelectionChanged += async (_, _) => await Preview.ShowAsync(Files.SelectedItems.Count == 1 ? ((FileRow)Files.SelectedItem).File : null);
        OpenBtn.Click += (_, _) => { var d = new OpenFileDialog { Filter = "Game archives|*.bsa;*.ba2" }; if (d.ShowDialog() != true) return; var m = new ModEntry { Id = "::file", Name = "Opened file", RootPath = Path.GetDirectoryName(d.FileName)!, Kind = ModKind.Unmanaged, Enabled = true }; var a = new Arc(Path.GetFileName(d.FileName), "Opened manually", new FileSource { Mod = m, ArchivePath = d.FileName }); _extra.Add(a); Refresh(); Arcs.SelectedItem = a; }; ExtractBtn.Click += async (_, _) => await Extract();
    }
    protected override async void Refresh()
    {
        var keep = (Arcs.SelectedItem as Arc)?.Source.ArchivePath; var src = await Task.Run(() => Vm.Sources); var l = src.Where(s => s.ArchivePath is not null).OrderBy(s => s.Mod.Kind == ModKind.Game).ThenBy(s => s.ArchiveName).Select(s => new Arc(s.ArchiveName!, $"{s.Mod.Name}  ·  {new FileInfo(s.ArchivePath!).Length / 1048576.0:N0} MB" + (s.Problem is not null ? "  ·  damaged" : s.Loaded ? "" : "  ·  not loaded by the game"), s)).Concat(_extra).ToList(); Arcs.ItemsSource = l; Arcs.SelectedItem = l.FirstOrDefault(a => a.Source.ArchivePath == keep);
    }
    private async Task Load()
    {
        int v = ++_v; _rows = []; Preview.Clear(); if (Arcs.SelectedItem is not Arc a) { Apply(); return; } Count.Text = "Reading…";
        try { var r = await Task.Run(() => a.Source.Problem is { } p ? throw new InvalidDataException(p) : Vm.Session!.FileEngine.FilesOf(a.Source).Select(f => new FileRow(f, true, null)).OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToList()); if (v == _v) { _rows = r; Apply(); } } catch (Exception e) when (e is not OutOfMemoryException) { Apply(); Preview.Clear("This archive cannot be read: " + e.GetBaseException().Message); }
    }
    private void Apply() { var q = Search.Text.Trim(); var l = q.Length == 0 ? _rows : _rows.Where(r => Has(r.Path, q)).ToList(); Files.ItemsSource = l; Count.Text = _rows.Count == 0 ? "" : $"{l.Count:N0} files"; }
    private async Task Extract()
    {
        var l = Files.SelectedItems.Cast<FileRow>().ToList(); if (l.Count == 0) { Dialogs.Info("Nothing selected", "Select one or more files in the list first. Ctrl+A selects all."); return; } var d = new OpenFolderDialog { Title = $"Extract {l.Count:N0} files to" }; if (d.ShowDialog() != true) return; var data = Vm.Session!.Game.DataPath;
        if ((d.FolderName + "\\").StartsWith(data + "\\", StringComparison.OrdinalIgnoreCase)) { Dialogs.Info("Choose another folder", "Files are not extracted into the game folder, because loose files would override your mods."); return; } int exist = l.Count(r => File.Exists(Path.Combine(d.FolderName, r.Path))); if (exist > 0 && !Dialogs.Confirm("Replace existing files?", $"{exist:N0} files already exist in this folder.", "Replace", true)) return;
        ExtractBtn.IsEnabled = false; try { var n = await Task.Run(() => { int k = 0; foreach (var r in l) { var t = SafeFile.CombineInside(d.FolderName, r.Path); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.WriteAllBytes(t, Vm.Session!.FileEngine.Read(r.File)); k++; } return k; }); Vm.Status = $"Extracted {n:N0} files"; Log.Info($"Extracted {n} files to {d.FolderName}"); } catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Dialogs.Error("Extraction stopped", e.Message); } finally { ExtractBtn.IsEnabled = true; }
    }
    public IReadOnlyList<string> DemoStates => ["Browse"]; public async Task ShowDemo(string n) { Arcs.SelectedItem = Arcs.Items.Cast<Arc>().FirstOrDefault(a => a.Name == "Skyrim - Misc.bsa"); await Task.Delay(800); Files.SelectedIndex = Math.Max(0, Files.Items.Cast<FileRow>().ToList().FindIndex(f => f.Path.EndsWith(".pex"))); await Task.Delay(500); }
}
