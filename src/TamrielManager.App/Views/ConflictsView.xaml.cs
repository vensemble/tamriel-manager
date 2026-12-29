using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using TamrielManager.App.Controls;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Records;

namespace TamrielManager.App.Views;

public partial class ConflictsView : PageBase, IDemo
{
    private bool _loading; private int _rec;
    public ConflictsView()
    {
        InitializeComponent(); foreach (var i in new[] { "Any impact", "Functional", "Visual", "Audio", "Interface", "Settings" }) FImpact.Items.Add(i); FImpact.SelectedIndex = 0; var f = Debounce(ApplyF); FSearch.TextChanged += (_, _) => f(); FKind.SelectionChanged += (_, _) => ApplyF(); FImpact.SelectionChanged += (_, _) => ApplyF(); var r = Debounce(ApplyR); RSearch.TextChanged += (_, _) => r(); RKind.SelectionChanged += (_, _) => ApplyR(); RCat.SelectionChanged += (_, _) => ApplyR();
        FGrid.SelectionChanged += (_, _) => ShowFile(FGrid.SelectedItem as FileConflict); RGrid.SelectionChanged += async (_, _) => await ShowRecord(RGrid.SelectedItem as RecordConflict); Vm.ConflictFilterRequested += Filter; PrevB.Clear("Select an overridden version on the left to compare it here.");
        foreach (var (s, t) in new[] { (Severity.Critical, "Serious"), (Severity.Warning, "Needs attention"), (Severity.Info, "Intentional or harmless") }) { var l = SevLine(s, t); l.Margin = new(0, 0, 20, 0); MapLegend.Children.Add(l); } MapLegend.Children.Add(Text("Thicker lines mean more overlaps.", "Dim", new(0, 2, 0, 0)));
        Map.EdgeSelected += e => { MapText.Text = ConflictMap.Describe(e); MapOpen.IsEnabled = true; _open = () => Vm.ShowConflicts(e.Files > 0 ? $"Files:pair={e.Winner.Name}|{e.Loser.Name}" : "Records:mod=" + e.Winner.Name); }; Map.NodeSelected += m => { MapText.Text = m.Name; MapOpen.IsEnabled = true; _open = () => Vm.ShowConflicts("Files:mod=" + m.Name); }; MapOpen.Click += (_, _) => _open?.Invoke();
        FGrid.ContextMenu = new ContextMenu(); FGrid.ContextMenuOpening += (_, e) => { if (FGrid.SelectedItem is not FileConflict c) { e.Handled = true; return; } var m = new ContextMenu(); m.Items.Add(Item("Copy path", () => Clipboard.SetText(c.Path))); foreach (var p in c.Providers) m.Items.Add(Item($"Show in Explorer: {p.Source.Label}", () => Reveal(p.FullPath))); FGrid.ContextMenu = m; };
    }
    private Action? _open; private (string W, string L)? _pair;
    private void Filter(string f)
    {
        var p = f.Split(':', 2); var arg = p.Length > 1 ? p[1] : ""; _pair = null; Tabs.SelectedItem = p[0] == "Records" ? RTab : p[0] == "Map" ? MTab : FTab; _loading = true; if (p[0] == "Files") { FImpact.SelectedIndex = 0; FSearch.Text = arg.StartsWith("mod=") ? arg[4..] : ""; FKind.SelectedIndex = arg == "Vanilla" ? 2 : arg.StartsWith("mod=") || arg.StartsWith("pair=") ? 5 : 0; if (arg.StartsWith("pair=")) { var x = arg[5..].Split('|'); _pair = (x[0], x[1]); } }
        else if (p[0] == "Records") { RSearch.Text = arg.StartsWith("plugin=") ? arg[7..] : arg.StartsWith("mod=") ? arg[4..] : ""; RKind.SelectedIndex = arg.Contains('=') ? 5 : 0; RCat.SelectedItem = RCat.Items.Contains(arg) ? arg : "Any type"; } _loading = false; ApplyF(); ApplyR();
    }
    protected override void Refresh() { _loading = true; var a = Vm.AnalysisResult; var cat = RCat.SelectedItem as string ?? "Any type"; RCat.Items.Clear(); RCat.Items.Add("Any type"); foreach (var c in a?.Records.Conflicts.Select(c => c.Category).Distinct().Order() ?? Enumerable.Empty<string>()) RCat.Items.Add(c); RCat.SelectedItem = RCat.Items.Contains(cat) ? cat : "Any type"; _loading = false; ApplyF(); ApplyR(); Map.Set(a); MapOpen.IsEnabled = false; MapText.Text = Map.Hidden > 0 ? $"Showing the {ConflictMap.MaxNodes} mods with the most overlaps. {Map.Hidden} more are hidden." : "Select a mod or a line to see what overlaps."; MapEmpty.Text = !Map.IsEmpty ? "" : a is null ? "Run an analysis to build the map." : "No mods override each other."; }
    private void ApplyF()
    {
        if (_loading || FGrid is null) return; var all = Vm.AnalysisResult?.Files.Conflicts ?? []; var q = FSearch.Text.Trim(); var im = FImpact.SelectedIndex > 0 ? (string)FImpact.SelectedItem : null;
        var l = all.Where(c => FKind.SelectedIndex switch { 0 => c.MultiMod && c.Kind != FileConflictKind.Identical, 1 => c.Severity >= Severity.Warning, 2 => c.Original is not null && !c.Winner.IsGame && c.Kind != FileConflictKind.Identical, 3 => c.Kind == FileConflictKind.Patch, 4 => c.Kind == FileConflictKind.Identical, _ => true }).Where(c => im is null || c.Impact == im).Where(c => q.Length == 0 || Has(c.Path, q) || c.Providers.Any(p => Has(p.Mod.Name, q))).Where(c => _pair is not { } x || c.Winner.Mod.Name == x.W && c.Losers.Any(y => y.Mod.Name == x.L)).ToList(); FGrid.ItemsSource = l; FCount.Text = Vm.AnalysisResult is null ? "No analysis yet" : $"{l.Count:N0} files" + (_pair is { } pr ? $" where {pr.W} overrides {pr.L}" : ""); if (FGrid.SelectedItem is null) ShowFile(null);
    }
    private void ApplyR()
    {
        if (_loading || RGrid is null) return; var a = Vm.AnalysisResult; var q = RSearch.Text.Trim(); var cat = RCat.SelectedIndex > 0 ? (string)RCat.SelectedItem : null;
        var l = (a?.Records.Conflicts ?? []).Where(c => RKind.SelectedIndex switch { 0 => c.Severity >= Severity.Warning, 1 => c.Severity == Severity.Critical, 2 => c.Kind == RecordConflictKind.Intentional, 3 => c.Kind == RecordConflictKind.Harmless, 4 => c.Kind == RecordConflictKind.Identical, _ => true }).Where(c => cat is null || c.Category == cat).Where(c => q.Length == 0 || Has(c.EditorId, q) || Has(c.Name, q) || Has(c.FormKey, q) || c.Chain.Any(p => Has(p.Plugin.Name, q) || Has(p.Plugin.Owner.Name, q))).ToList(); RGrid.ItemsSource = l; RCount.Text = a is null ? "No analysis yet" : !a.RecordsIncluded ? "Record analysis is turned off in Settings" : $"{l.Count:N0} records"; if (RGrid.SelectedItem is null) _ = ShowRecord(null);
    }
    private void ShowFile(FileConflict? c)
    {
        FDetail.Children.Clear(); PrevB.Clear("Choose an overridden version to compare it here."); if (c is null) { FDetail.Children.Add(Text("Select a file to see every version of it.", "Dim")); PrevA.Clear(); return; }
        FDetail.Children.Add(Text(c.Path, "H2")); FDetail.Children.Add(SevLine(c.Severity, c.Explanation)); FDetail.Children.Add(Text("Versions, winner first", "H2", new(0, 12, 0, 6)));
        foreach (var p in c.Providers.Reverse())
        {
            var win = p == c.Winner; var d = new DockPanel { Margin = new(0, 3, 0, 3) }; var b = new Button { Content = win ? "In use" : "Compare", Style = (Style)FindResource("Link"), Margin = new(8, 0, 0, 0), IsEnabled = !win }; b.Click += async (_, _) => await PrevB.ShowAsync(p); DockPanel.SetDock(b, Dock.Right); d.Children.Add(b); var t = Text(p.Mod.Name + (p.IsGame ? "  (original)" : ""), "Body", new(0)); if (win) t.FontWeight = FontWeights.SemiBold; var s = new StackPanel(); s.Children.Add(t); var info = Text($"{p.Container}  ·  {p.Size:N0} bytes" + (p.Mod.Kind == ModKind.Managed && p.Source.ArchivePath is null ? $"  ·  priority {p.Mod.Priority}" : ""), "Dim", new(0)); s.Children.Add(info); d.Children.Add(s); FDetail.Children.Add(d);
            _ = Task.Run(() => Vm.Session!.FileEngine.Hash(p)).ContinueWith(h => { if (h.IsCompletedSuccessfully) info.Text += $"  ·  SHA-256 {h.Result[..12]}"; }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        _ = PrevA.ShowAsync(c.Winner); if (c.Losers.FirstOrDefault() is { } first) _ = PrevB.ShowAsync(first);
    }
    private async Task ShowRecord(RecordConflict? c)
    {
        int v = ++_rec; RDetail.Children.Clear(); FieldGrid.Columns.Clear(); FieldGrid.ItemsSource = null; if (c is null) { RDetail.Children.Add(Text("Select a record to compare every version field by field.", "Dim")); return; }
        RDetail.Children.Add(Text($"{c.TypeText}   {c.EditorId}", "H2")); var e = SevLine(c.Severity, c.Explanation); e.Margin = new(0, 2, 0, 10); RDetail.Children.Add(e); IReadOnlyList<DecodedRecord> vs; try { vs = await Task.Run(() => Vm.Session!.RecordEngine.DecodeChain(c)); } catch (Exception x) when (x is IOException or InvalidDataException) { RDetail.Children.Add(Text(x.Message, "Dim")); return; }
        if (v != _rec) return; var names = vs.SelectMany(x => x.Fields.Select(f => f.Name)).Distinct().ToList(); var rows = names.Select(n => { var vals = vs.Select(x => x.Fields.FirstOrDefault(f => f.Name == n)?.Text ?? "").ToArray(); return new FieldRow(n, vals, vals.Distinct().Count() > 1, c.Lost.Where(l => l.Field == n && !l.Acknowledged).Select(l => l.Loser.Name).ToHashSet()); }).OrderByDescending(r => r.Lost.Count > 0).ThenByDescending(r => r.Diff).ToList();
        FieldGrid.Columns.Add(Col("Field", "Name", 190, -1, c)); for (int i = 0; i < vs.Count; i++) FieldGrid.Columns.Add(Col(c.Chain[i].Plugin.Name + (i == vs.Count - 1 ? "  (wins)" : i == 0 ? "  (original)" : ""), $"Values[{i}]", 240, i, c)); FieldGrid.Columns[^1].MinWidth = 240; FieldGrid.Columns[^1].Width = new(1, DataGridLengthUnitType.Star); FieldGrid.ItemsSource = rows;
    }
    public sealed record FieldRow(string Name, string[] Values, bool Diff, HashSet<string> Lost);
    private sealed class CellBrush(int i, string plugin) : OneWay { public override object Convert(object? v, Type t, object? p, System.Globalization.CultureInfo c) => v is FieldRow r ? r.Lost.Contains(plugin) ? Application.Current.FindResource("DiffDel") : r.Lost.Count > 0 && i == r.Values.Length - 1 ? Application.Current.FindResource("DiffAdd") : i > 0 && r.Values[i] != r.Values[0] ? Application.Current.FindResource("DiffMark") : Brushes.Transparent : Brushes.Transparent; }
    private static DataGridTextColumn Col(string h, string path, double w, int i, RecordConflict c)
    { var s = new Style(typeof(TextBlock)); s.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap)); s.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4))); s.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 160.0)); s.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(path))); var col = new DataGridTextColumn { Header = h, Binding = new Binding(path), Width = w, MinWidth = i < 0 ? 170 : 130, ElementStyle = s }; if (i >= 0) { var cs = new Style(typeof(DataGridCell), (Style)Application.Current.FindResource(typeof(DataGridCell))); cs.Setters.Add(new Setter(Control.BackgroundProperty, new Binding { Converter = new CellBrush(i, c.Chain[i].Plugin.Name) })); col.CellStyle = cs; } return col; }
    public IReadOnlyList<string> DemoStates => ["Files", "Records", "Map"];
    public async Task ShowDemo(string n) { Filter(n); await Task.Delay(100); if (n == "Files") { FGrid.SelectedItem = FGrid.Items.Cast<FileConflict>().LastOrDefault(c => c.Path.EndsWith(".dds") && !c.Path.Contains("_")); await Task.Delay(1500); } else if (n == "Records") { RGrid.SelectedItem = RGrid.Items.Cast<RecordConflict>().LastOrDefault(); await Task.Delay(1500); } }
}
