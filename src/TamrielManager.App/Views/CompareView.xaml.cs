using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using TamrielManager.App.Controls;
using TamrielManager.Core.Comparison;
using TamrielManager.Core.Preview;

namespace TamrielManager.App.Views;

public sealed partial class Pick(ModEntry m) : ObservableObject { public ModEntry Mod { get; } = m; public string Name => Mod.Name; [ObservableProperty] private bool _on; }
public partial class CompareView : PageBase, IDemo
{
    private List<Pick> _picks = []; private IReadOnlyList<CompareRow> _rows = [];
    public CompareView()
    {
        InitializeComponent(); Run.Click += async (_, _) => await Compare(); var f = Debounce(List); ModSearch.TextChanged += (_, _) => f(); Show.SelectionChanged += (_, _) => Apply(); Files.SelectionChanged += async (_, _) => await ShowFile(Files.SelectedItem as CompareRow); Recs.SelectionChanged += (_, _) => ShowRecord(Recs.SelectedItem as RecordCompareRow);
        Vm.CompareRequested += async l => { Refresh(); foreach (var p in _picks) p.On = l.Any(m => m.Id == p.Mod.Id); await Compare(); };
    }
    protected override void Refresh() { var on = _picks.Where(p => p.On).Select(p => p.Mod.Id).ToHashSet(); _picks = Vm.Session?.Mods.Where(m => m.IsMod).OrderBy(m => m.Name).Select(m => new Pick(m) { On = on.Contains(m.Id) }).ToList() ?? []; List(); }
    private void List() { var q = ModSearch.Text.Trim(); Mods.ItemsSource = q.Length == 0 ? _picks : _picks.Where(p => p.On || Has(p.Name, q)).ToList(); }
    private async Task Compare()
    {
        var l = _picks.Where(p => p.On).Select(p => p.Mod).ToList(); if (l.Count < 2) { Dialogs.Info("Choose at least two mods", "Tick the mods you want to compare in the list on the left."); return; } Run.IsEnabled = false; Summary.Text = "Comparing…"; var s = Vm.Session!;
        try { var (f, r) = await Task.Run(() => (ModComparer.Files(s, l), ModComparer.Records(s, l))); _rows = f; Recs.ItemsSource = r; RTab.Header = $"Plugin records ({r.Count(x => !x.Same):N0} differ)"; Fields.ItemsSource = null; if (Show.SelectedIndex == 0 && f.All(x => x.State == CompareState.OnlyInOne)) Show.SelectedIndex = 4; Apply(); }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Error("Comparison", e); Summary.Text = ""; Dialogs.Error("Comparison failed", e.GetBaseException().Message); } finally { Run.IsEnabled = true; }
    }
    private void Apply() { if (Files is null) return; Files.ItemsSource = _rows.Where(r => Show.SelectedIndex switch { 0 => r.State != CompareState.OnlyInOne, 1 => r.State == CompareState.Different, 2 => r.State == CompareState.Identical, 3 => r.State == CompareState.OnlyInOne, _ => true }).ToList(); Summary.Text = _rows.Count == 0 ? "" : $"{_rows.Count(r => r.State == CompareState.Different):N0} different, {_rows.Count(r => r.State == CompareState.Identical):N0} identical, {_rows.Count(r => r.State == CompareState.OnlyInOne):N0} only in one mod"; }
    private async Task ShowFile(CompareRow? r)
    {
        Side.Children.Clear(); Side.ColumnDefinitions.Clear(); Diff.Visibility = Visibility.Collapsed; Side.Visibility = Visibility.Visible; if (r is null) return; var v = r.Versions.OfType<Core.Conflicts.FileProvider>().ToList(); var s = Vm.Session!; bool pex = r.Path.EndsWith(".pex", StringComparison.OrdinalIgnoreCase);
        if (v.Count == 2 && r.State == CompareState.Different && (TextPreview.IsText(r.Path) || pex) && v.All(x => x.Size < 4_000_000))
            try { string T(byte[] b) => pex ? PexReader.Describe(b) : TextPreview.Decode(b); var d = await Task.Run(() => ModComparer.Text(T(s.FileEngine.Read(v[0])), T(s.FileEngine.Read(v[1])))); if (!ReferenceEquals(Files.SelectedItem, r)) return; Diff.Columns.Clear(); Diff.Columns.Add(new DataGridTextColumn { Header = v[0].Mod.Name, Binding = new Binding("Left"), Width = new(1, DataGridLengthUnitType.Star), CellStyle = Cell('-') }); Diff.Columns.Add(new DataGridTextColumn { Header = v[1].Mod.Name, Binding = new Binding("Right"), Width = new(1, DataGridLengthUnitType.Star), CellStyle = Cell('+') }); Diff.ItemsSource = d; Diff.Visibility = Visibility.Visible; Side.Visibility = Visibility.Collapsed; return; } catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException or IOException) { Log.Warn($"Text comparison of {r.Path}: {e.Message}"); }
        for (int i = 0; i < Math.Min(v.Count, 4); i++) { Side.ColumnDefinitions.Add(new()); var p = new PreviewPane { Margin = new(i == 0 ? 0 : 5, 0, 5, 0) }; Grid.SetColumn(p, i); Side.Children.Add(p); _ = p.ShowAsync(v[i]); }
    }
    private static Style Cell(char k) { var s = new Style(typeof(DataGridCell), (Style)Application.Current.FindResource(typeof(DataGridCell))); foreach (var x in new[] { k, '~' }) { var t = new DataTrigger { Binding = new Binding("Kind"), Value = x }; t.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension(x == '~' ? "DiffMark" : k == '-' ? "DiffDel" : "DiffAdd"))); s.Triggers.Add(t); } return s; }
    private void ShowRecord(RecordCompareRow? r)
    {
        Fields.Columns.Clear(); Fields.ItemsSource = null; if (r is null) return; var wrap = new Style(typeof(TextBlock)); wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap)); wrap.Setters.Add(new Setter(MaxHeightProperty, 160.0)); wrap.Setters.Add(new Setter(MarginProperty, new Thickness(0, 4, 0, 4))); Fields.Columns.Add(new DataGridTextColumn { Header = "Field", Binding = new Binding("Name"), Width = 190, ElementStyle = wrap }); var cs = new Style(typeof(DataGridCell), (Style)FindResource(typeof(DataGridCell))); var t = new DataTrigger { Binding = new Binding("Diff"), Value = true }; t.Setters.Add(new Setter(BackgroundProperty, new DynamicResourceExtension("DiffMark"))); cs.Triggers.Add(t);
        for (int i = 0; i < r.Versions.Count; i++) Fields.Columns.Add(new DataGridTextColumn { Header = r.Versions[i].Plugin, Binding = new Binding($"Values[{i}]"), Width = 260, ElementStyle = wrap, CellStyle = cs }); Fields.Columns[^1].Width = new(1, DataGridLengthUnitType.Star); Fields.ItemsSource = r.Versions.SelectMany(v => v.Record.Fields.Select(f => f.Name)).Distinct().Select(n => { var vals = r.Versions.Select(v => v.Record.Fields.FirstOrDefault(f => f.Name == n)?.Text ?? "").ToArray(); return new ConflictsView.FieldRow(n, vals, vals.Distinct().Count() > 1, []); }).OrderByDescending(x => x.Diff).ToList();
    }
    public IReadOnlyList<string> DemoStates => ["Images", "Text", "Records"];
    public async Task ShowDemo(string n) { if (n == "Records") { foreach (var p in _picks) p.On = p.Name is "Balanced Blades" or "Rare Loot"; } else foreach (var p in _picks) p.On = n == "Text" ? p.Name is "Clean Interface" or "Readable Map" : p.Name is "Rugged Iron" or "Silver Edge Weapons"; await Compare(); Tabs.SelectedItem = n == "Records" ? RTab : FTab; await Task.Delay(300); if (n == "Records") Recs.SelectedIndex = 0; else Files.SelectedItem = Files.Items.Cast<CompareRow>().FirstOrDefault(r => n == "Text" ? r.Path.EndsWith(".ini") : r.Path.EndsWith("ironclaymore.dds")); await Task.Delay(1500); }
}
