using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using TamrielManager.App.Controls;
using TamrielManager.App.ViewModels;
using TamrielManager.Core.Plugins;

namespace TamrielManager.App.Views;

public partial class ModsView : PageBase, IDemo
{
    public IReadOnlyList<string> DemoStates => ["Selected"]; public Task ShowDemo(string n) { Grid1.SelectedItem = Vm.Mods.FirstOrDefault(m => m.Status == Severity.Warning && m.Mod.Files.Count > 9); return Task.CompletedTask; }
    private readonly ICollectionView _view; private Severity? _sev; private bool _loading; private static readonly (string, Severity?)[] Statuses = [("All", null), ("Serious", Severity.Critical), ("Attention", Severity.Warning), ("Info", Severity.Info), ("OK", Severity.Ok), ("Off", Severity.Disabled)];
    private List<ModEntry> Selected => Grid1.SelectedItems.Cast<ModRow>().Select(r => r.Mod).ToList();
    public ModsView()
    {
        InitializeComponent(); _view = new ListCollectionView(Vm.Mods); _view.Filter = o => Match((ModRow)o); Grid1.ItemsSource = _view; var f = Debounce(Apply); Search.TextChanged += (_, _) => f();
        StatusF.Changed += () => { _sev = Statuses[Math.Max(0, StatusF.Selected)].Item2; Apply(); }; Vm.ModFindRequested += m => { Search.Text = ""; CatF.SelectedIndex = 0; StatusF.Selected = 0; if (Vm.Mods.FirstOrDefault(r => r.Mod.Id == m.Id) is { } r0) { Grid1.SelectedItem = r0; Grid1.ScrollIntoView(r0); } }; CatF.SelectionChanged += (_, _) => { if (!_loading) Apply(); }; Vm.ModFilterRequested += s => { Search.Text = ""; StatusF.Selected = Array.FindIndex(Statuses, x => x.Item2 == s); }; Grid1.SelectionChanged += (_, _) => { if (!_loading && Vm.Mods.Count > 0) ShowDetail(); }; // an empty list means it is being rebuilt; keep the selection to restore
        EnableBtn.Click += async (_, _) => await Vm.SetEnabledAsync(Selected, true); DisableBtn.Click += async (_, _) => await Vm.SetEnabledAsync(Selected, false); InstallBtn.Click += async (_, _) => { var d = new OpenFileDialog { Filter = "Mod archives|*.zip;*.7z;*.rar;*.fomod;*.omod|All files|*.*", Multiselect = true }; if (d.ShowDialog() == true) foreach (var x in d.FileNames) await Vm.InstallAsync(x); };
        ImportBtn.Click += async (_, _) => { var d = new OpenFolderDialog { Title = "Choose a folder that contains a mod" }; if (d.ShowDialog() == true) await Vm.InstallAsync(d.FolderName); };
        new RowDrag(Grid1, () => Vm.Session?.Workspace.ReadOnlyReason ?? (ByPriority ? null : "Sort by Priority (lowest first) to drag mods."), async (l, before) => { var all = Vm.Session!.Mods.Where(m => m.Kind is not (ModKind.Game or ModKind.Unmanaged)).ToList(); await Vm.MoveModsAsync(l.Cast<ModRow>().Select(r => r.Mod).Where(m => m.Kind is ModKind.Managed or ModKind.Separator).ToList(), before is ModRow b ? b.Mod.Kind == ModKind.Unmanaged ? 0 : all.IndexOf(b.Mod) : all.Count); });
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { Search.Focus(); e.Handled = true; } }; Grid1.PreviewKeyDown += async (_, e) => { if (e.Key == Key.Space && Selected is { Count: > 0 } s) { e.Handled = true; await Vm.SetEnabledAsync(s, !s[0].Enabled); } else if (e.Key == Key.Delete) { e.Handled = true; await Vm.UninstallAsync(Selected); } };
        Grid1.MouseDoubleClick += (_, e) => { if (RowDrag.Up<DataGridRow>(e.OriginalSource)?.Item is ModRow r) OpenFolder(r.Mod.RootPath); }; Grid1.ContextMenuOpening += (_, e) => { if (Selected.Count == 0) { e.Handled = true; return; } Grid1.ContextMenu = Menu(); }; Grid1.ContextMenu = new ContextMenu();
    }
    private bool ByPriority => _view.SortDescriptions.Count == 0 || _view.SortDescriptions[0] is { PropertyName: "Priority", Direction: ListSortDirection.Ascending };
    private bool Match(ModRow r) { if (_sev is { } s && (r.Status != s || r.IsSeparator)) return false; if (CatF.SelectedIndex > 0 && r.Category != (string)CatF.SelectedItem) return false; var q = Search.Text.Trim(); return q.Length == 0 || Has(r.Name, q) || Has(r.Category, q) || Has(r.Mod.Notes, q) || r.Mod.Files.Any(f => !f.RelativePath.Contains('\\') && LoadOrder.IsPluginFile(f.RelativePath) && Has(f.RelativePath, q)); }
    private void Apply() { _view.Refresh(); var n = _view.Cast<object>().Count(); Count.Text = n == Vm.Mods.Count ? $"{n:N0} mods" : $"{n:N0} of {Vm.Mods.Count:N0} mods"; Empty.Visibility = n == 0 ? Visibility.Visible : Visibility.Collapsed; (EmptyText.Text, EmptySub.Text) = Vm.Mods.Count == 0 ? ("No mods yet", $"Drop an archive here or use “Install mod”. Mods are stored in {Vm.Session?.Workspace.ModsPath}.") : ("No mods match", "Change the search text or the filters."); }
    protected override void Refresh()
    {
        _loading = true; var keep = Grid1.SelectedItems.Cast<ModRow>().Select(r => r.Mod.Id).ToHashSet(); var cat = CatF.SelectedItem as string; CatF.Items.Clear(); CatF.Items.Add("Any category"); foreach (var c in Vm.Mods.Select(m => m.Category).Where(c => c.Length > 0).Distinct().Order()) CatF.Items.Add(c); CatF.SelectedItem = cat is not null && CatF.Items.Contains(cat) ? cat : "Any category";
        StatusF.Set(Statuses.Select(s => (s.Item1, Vm.Mods.Count(m => !m.IsSeparator && (s.Item2 is null || m.Status == s.Item2)), s.Item2)).ToList()); Apply(); _loading = false; foreach (var r in Vm.Mods.Where(r => _keep.Contains(r.Mod.Id) || keep.Contains(r.Mod.Id)).Where(r => _view.Contains(r)).ToList()) Grid1.SelectedItems.Add(r); var ro = Vm.Session?.Workspace.ReadOnlyReason; bool w = ro is null && Vm.Session is not null; InstallBtn.IsEnabled = ImportBtn.IsEnabled = w; Hint.Text = ro ?? "Install priority decides which mod's loose files win: the highest number wins. It is separate from plugin load order. Drag rows to change it."; ShowDetail();
    }
    private HashSet<string> _keep = [];
    private async void Toggle(object s, RoutedEventArgs e) { var r = (ModRow)((CheckBox)s).DataContext; var l = Grid1.SelectedItems.Contains(r) ? Selected : [r.Mod]; await Vm.SetEnabledAsync(l, !r.Enabled); ((CheckBox)s).GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget(); }
    private ContextMenu Menu()
    {
        var l = Selected; var one = l.Count == 1 ? l[0] : null; var m = new ContextMenu(); var all = Vm.Session!.Mods.Where(x => x.Kind is not (ModKind.Game or ModKind.Unmanaged)).ToList();
        m.Items.Add(Item("Enable", async () => await Vm.SetEnabledAsync(l, true), "Space")); m.Items.Add(Item("Disable", async () => await Vm.SetEnabledAsync(l, false))); m.Items.Add(new Separator()); m.Items.Add(Item("Highest priority (wins)", async () => await Vm.MoveModsAsync(l, all.Count))); m.Items.Add(Item("Lowest priority", async () => await Vm.MoveModsAsync(l, 0)));
        m.Items.Add(Item("Set priority…", async () => { if (int.TryParse(Dialogs.Ask("Set priority", "New priority (0 is lowest)", l[0].Priority.ToString()), out var p)) await Vm.MoveModsAsync(l, p > l[0].Priority ? p + 1 : p); })); m.Items.Add(Item("Set category…", () => { if (Dialogs.Ask("Set category", "Category", l[0].Category) is { } c) { foreach (var x in l) Vm.SetModInfo(x, c, x.Notes); Refresh(); } })); m.Items.Add(new Separator());
        if (one is not null) { m.Items.Add(Item("Show conflicts", () => Vm.ShowConflicts("Files:mod=" + one.Name))); m.Items.Add(Item("Open folder", () => OpenFolder(one.RootPath))); if (one.NexusId is { } id) m.Items.Add(Item("Open Nexus page", () => System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo($"https://www.nexusmods.com/skyrimspecialedition/mods/{id}") { UseShellExecute = true }))); }
        if (l.Count > 1) m.Items.Add(Item($"Compare {l.Count} mods", () => Vm.Compare(l))); m.Items.Add(new Separator()); m.Items.Add(Item("Uninstall…", async () => await Vm.UninstallAsync(l), "Del")); return m;
    }
    private void ShowDetail()
    {
        var l = Grid1.SelectedItems.Cast<ModRow>().ToList(); EnableBtn.IsEnabled = InstallBtn.IsEnabled && l.Any(x => x.CanToggle && !x.Enabled); DisableBtn.IsEnabled = InstallBtn.IsEnabled && l.Any(x => x.CanToggle && x.Enabled); _keep = l.Select(r => r.Mod.Id).ToHashSet(); Detail.Children.Clear(); if (l.Count != 1) { Detail.Children.Add(Text(l.Count == 0 ? "Select a mod to see its details." : $"{l.Count} mods selected\n{l.Sum(x => x.FileCount):N0} files, {l.Sum(x => x.SizeMb):N1} MB", "Dim")); return; }
        var r = l[0]; var m = r.Mod; var a = Vm.AnalysisResult; Detail.Children.Add(Text(m.Name, "H2")); if (r.IsSeparator) return; Detail.Children.Add(SevLine(r.Status, Sev.Text(r.Status))); Detail.Children.Add(Text(string.Join("  ·  ", new[] { r.KindText, m.Version.Length > 0 ? "Version " + m.Version : "", $"{m.Files.Count:N0} files", $"{r.SizeMb:N1} MB" }.Where(x => x.Length > 0)), "Dim"));
        void H(string t) => Detail.Children.Add(Text(t, "H2", new(0, 16, 0, 6))); var diag = a?.Diagnostics.Where(d => d.Mod?.Id == m.Id).ToList() ?? []; if (diag.Count > 0) { H("Findings"); foreach (var d in diag.Take(12)) { var x = SevLine(d.Severity, d.Title, () => Vm.ShowDiagnostics(d.Category)); x.ToolTip = d.Explanation + "\n\n" + d.Recommendation; Detail.Children.Add(x); } }
        var ps = Vm.Session!.Plugins.Where(p => p.Owner.Id == m.Id).ToList(); if (ps.Count > 0) { H("Plugins"); foreach (var p in ps) Detail.Children.Add(Text($"{(p.Active ? p.IndexText : "inactive")}   {p.Name}")); }
        if (a is not null)
        {
            var w = a.Files.Conflicts.Where(c => c.MultiMod && c.Winner.Mod.Id == m.Id).SelectMany(c => c.Losers.Where(x => !x.IsGame && x.Mod.Id != m.Id).Select(x => x.Mod.Name).Distinct()).GroupBy(x => x).OrderByDescending(g => g.Count()).ToList(); var lo = a.Files.Conflicts.Where(c => c.Winner.Mod.Id != m.Id && c.Providers.Any(p => p.Mod.Id == m.Id)).GroupBy(c => c.Winner.Mod.Name).OrderByDescending(g => g.Count()).ToList();
            if (w.Count > 0) { H("Overrides"); foreach (var g in w.Take(15)) Detail.Children.Add(Text($"{g.Key}  ({ConflictMap.Num(g.Count(), "file")})")); } if (lo.Count > 0) { H("Overridden by"); foreach (var g in lo.Take(15)) Detail.Children.Add(Text($"{g.Key}  ({ConflictMap.Num(g.Count(), "file")})")); } if (w.Count + lo.Count > 0) { var b = new Button { Content = "Show conflicts", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 8, 0, 0) }; b.Click += (_, _) => Vm.ShowConflicts("Files:mod=" + m.Name); Detail.Children.Add(b); }
        }
        if (m.Kind == ModKind.Unmanaged) { Detail.Children.Add(Text("These files are in the game folder and no mod manager owns them. Turn their plugins on or off in the Plugin Manager.", "Dim", new(0, 14, 0, 0))); return; }
        H("Category"); var cb = new TextBox { Text = m.Category }; Detail.Children.Add(cb); H("Notes"); var nb = new TextBox { Text = m.Notes, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, VerticalContentAlignment = VerticalAlignment.Top }; Detail.Children.Add(nb); cb.LostFocus += (_, _) => Vm.SetModInfo(m, cb.Text.Trim(), nb.Text); nb.LostFocus += (_, _) => Vm.SetModInfo(m, cb.Text.Trim(), nb.Text);
    }
}
