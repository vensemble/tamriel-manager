using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using TamrielManager.App.Controls;
using TamrielManager.App.ViewModels;
using TamrielManager.Core.Loot;
using TamrielManager.Core.Plugins;

namespace TamrielManager.App.Views;

public partial class PluginsView : PageBase, IDemo
{
    public IReadOnlyList<string> DemoStates => ["Selected"]; public Task ShowDemo(string n) { Grid1.SelectedItem = Vm.Plugins.LastOrDefault(p => p.Name.Contains(" - ")) ?? Vm.Plugins.LastOrDefault(); return Task.CompletedTask; }
    private readonly ICollectionView _view; private HashSet<string> _keep = []; private bool _loading; private List<PluginEntry> Selected => Grid1.SelectedItems.Cast<PluginRow>().Select(r => r.P).ToList();
    public PluginsView()
    {
        InitializeComponent(); _view = new ListCollectionView(Vm.Plugins); _view.Filter = o => Match((PluginRow)o); Grid1.ItemsSource = _view; var f = Debounce(Apply); Search.TextChanged += (_, _) => f(); Show.SelectionChanged += (_, _) => Apply(); Grid1.SelectionChanged += (_, _) => { if (!_loading && !Vm.Plugins.IsReplacing) ShowDetail(); }; OnBtn.Click += async (_, _) => await Vm.SetActiveAsync(Selected, true); OffBtn.Click += async (_, _) => await Vm.SetActiveAsync(Selected, false);
        new RowDrag(Grid1, () => _view.SortDescriptions.Count == 0 || _view.SortDescriptions[0] is { PropertyName: "LoadIndex", Direction: ListSortDirection.Ascending } ? null : "Sort by Index to drag plugins.", async (l, before) => await Vm.MovePluginsAsync(l.Cast<PluginRow>().Select(r => r.P).ToList(), before is PluginRow b ? b.P.LoadIndex : Vm.Plugins.Count));
        Grid1.PreviewKeyDown += async (_, e) => { if (e.Key == System.Windows.Input.Key.Space && Selected is { Count: > 0 } s) { e.Handled = true; await Vm.SetActiveAsync(s, !s[0].Active); } }; Grid1.ContextMenu = new ContextMenu(); Vm.PluginFindRequested += n => { Search.Text = ""; Show.SelectedIndex = 0; if (Vm.Plugins.FirstOrDefault(p => p.Name == n) is { } r) { Grid1.SelectedItem = r; Grid1.ScrollIntoView(r); } };
        Grid1.ContextMenuOpening += (_, e) => { var l = Selected; if (l.Count == 0) { e.Handled = true; return; } var m = new ContextMenu(); m.Items.Add(Item("Activate", async () => await Vm.SetActiveAsync(l, true), "Space")); m.Items.Add(Item("Deactivate", async () => await Vm.SetActiveAsync(l, false))); m.Items.Add(new Separator()); m.Items.Add(Item("Load last", async () => await Vm.MovePluginsAsync(l, l[0].IsMaster ? Vm.Session!.Plugins.Count(p => p.IsImplicit || p.IsMaster) : Vm.Plugins.Count))); m.Items.Add(new Separator()); m.Items.Add(Item("Show record conflicts", () => Vm.ShowConflicts("Records:plugin=" + l[0].Name))); m.Items.Add(Item("Show file in Explorer", () => Reveal(l[0].FilePath))); m.Items.Add(Item("Copy names", () => Clipboard.SetText(string.Join("\n", l.Select(p => p.Name))))); Grid1.ContextMenu = m; };
    }
    private bool Match(PluginRow r) { if (Show.SelectedIndex switch { 1 => !r.Active, 2 => r.Active, 3 => r.Status < Severity.Warning, 4 => r.P.IsOfficial, _ => false }) return false; var q = Search.Text.Trim(); return q.Length == 0 || Has(r.Name, q) || Has(r.Owner, q) || Has(r.Author, q) || r.P.Masters.Any(m => Has(m, q)); }
    private void Apply() { _view.Refresh(); int full = Vm.Plugins.Count(p => p.Active && !p.P.IsLight), light = Vm.Plugins.Count(p => p.Active && p.P.IsLight); Count.Text = $"{full} of {LoadOrder.MaxFull} full and {light:N0} of {LoadOrder.MaxLight:N0} light plugins active"; }
    protected override void Refresh() { _loading = true; Apply(); _loading = false; foreach (var r in Vm.Plugins.Where(r => _keep.Contains(r.Name) && _view.Contains(r)).ToList()) Grid1.SelectedItems.Add(r); var ml = Vm.Session?.Masterlist; Hint.Text = "Load order decides which plugin's records win: plugins further down win. It does not affect textures or meshes, which follow install priority. " + (ml is null ? "No LOOT masterlist is available; download it in Settings for community rules." : $"LOOT masterlist: {ml.PluginCount:N0} entries, {ml.Updated:yyyy-MM-dd}."); ShowDetail(); }
    private async void Toggle(object s, RoutedEventArgs e) { var r = (PluginRow)((CheckBox)s).DataContext; await Vm.SetActiveAsync(Grid1.SelectedItems.Contains(r) ? Selected : [r.P], !r.Active); ((CheckBox)s).GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget(); }
    private void ShowDetail()
    {
        var l = Grid1.SelectedItems.Cast<PluginRow>().ToList(); _keep = l.Select(r => r.Name).ToHashSet(); Detail.Children.Clear(); if (l.Count != 1) { Detail.Children.Add(Text(l.Count == 0 ? "Select a plugin to see its details." : $"{l.Count} plugins selected", "Dim")); return; } var r = l[0]; var p = r.P; var s = Vm.Session!; void H(string t) => Detail.Children.Add(Text(t, "H2", new(0, 16, 0, 6)));
        Detail.Children.Add(Text(p.Name, "H2")); Detail.Children.Add(SevLine(r.Status, Sev.Text(r.Status))); Detail.Children.Add(Text($"{p.TypeText}  ·  {p.Size / 1024.0:N0} KB  ·  {p.Modified.ToLocalTime():yyyy-MM-dd}\nFrom {p.Owner.Name}" + (r.Author.Length > 0 ? $"\nAuthor: {r.Author}" : "") + (p.IsImplicit ? "\nThe game always loads this file; it cannot be moved or turned off." : ""), "Dim"));
        if (p.Header?.Description is { Length: > 0 } d) { H("Description"); Detail.Children.Add(Text(d)); }
        var iss = s.LoadOrderIssues.Where(i => i.Plugin.Equals(p.Name, StringComparison.OrdinalIgnoreCase)).Select(i => (Severity.Critical, i.Message)).Concat(Vm.AnalysisResult?.Diagnostics.Where(x => p.Name.Equals(x.Plugin, StringComparison.OrdinalIgnoreCase) && x.Category is not ("Load order" or "Missing requirement")).Select(x => (x.Severity, x.Title + ". " + x.Recommendation)) ?? []).Take(15).ToList(); if (iss.Count > 0) { H("Findings"); foreach (var (sv, t) in iss) { var x = SevLine(sv, t); Detail.Children.Add(x); } }
        H($"Masters ({p.Masters.Count})"); foreach (var m in p.Masters) { var e = s.Plugins.FirstOrDefault(x => x.Name.Equals(m, StringComparison.OrdinalIgnoreCase)); Detail.Children.Add(SevLine(e is null ? Severity.Critical : e.Active ? Severity.Ok : Severity.Warning, m + (e is null ? "  (not installed)" : e.Active ? "" : "  (inactive)"))); } if (p.Masters.Count == 0) Detail.Children.Add(Text("None", "Dim"));
        var dep = s.Plugins.Where(x => x.Masters.Contains(p.Name, StringComparer.OrdinalIgnoreCase)).ToList(); if (dep.Count > 0 && !p.IsOfficial) { H($"Required by ({dep.Count})"); foreach (var x in dep) Detail.Children.Add(Text(x.Name)); } if (s.Masterlist?.Get(p.Name) is { } ml) { H("LOOT"); Detail.Children.Add(Text($"Group: {ml.Group ?? "default"}" + (ml.After.Count > 0 ? $"\nLoads after: {string.Join(", ", ml.After.Take(10).Select(a => a.Name))}" : ""), "Dim")); }
    }
}
