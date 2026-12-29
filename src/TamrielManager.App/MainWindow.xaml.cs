using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using TamrielManager.App.Controls;
using TamrielManager.App.ViewModels;
using TamrielManager.App.Views;
using Page = TamrielManager.App.ViewModels.Page;

namespace TamrielManager.App;

public sealed record PaletteItem(string Name, string Kind, string Glyph, Action Run);

public partial class MainWindow : Window
{
    private readonly Dictionary<Page, UserControl> _views = []; private readonly List<NavItem> _nav = []; private bool _compact; private static MainViewModel Vm => App.Vm; public UserControl? CurrentView => Host.Content as UserControl;
    private static bool Motion => SystemParameters.ClientAreaAnimation && !Dialogs.Silent;
    // Grouped by what people do: manage the setup, understand it, look inside it.
    private static readonly (Page P, string Name, string Glyph, bool Gap)[] Items = [(Page.Dashboard, "Dashboard", "\uE80F", false), (Page.Mods, "Mod Manager", "\uE74C", true), (Page.Plugins, "Plugin Manager", "\uEA86", false), (Page.Profiles, "Profiles", "\uE77B", false), (Page.Conflicts, "Conflict Analyzer", "\uE8AB", true), (Page.Diagnostics, "Diagnostics", "\uE9D9", false), (Page.Compare, "Mod Comparison", "\uE89A", false), (Page.Files, "File Explorer", "\uEC50", true), (Page.Archives, "Archive Browser", "\uE7B8", false), (Page.Settings, "Settings", "\uE713", false)];

    public MainWindow()
    {
        InitializeComponent(); DataContext = Vm;
        foreach (var (p, n, g, gap) in Items) { var r = new NavItem { Content = n, Glyph = g, GroupName = "nav", DataContext = p, Margin = new(0, gap ? 14 : 0, 0, 0) }; r.Checked += (_, _) => Vm.Page = p; _nav.Add(r); (p == Page.Settings ? NavBottom : Nav).Children.Add(r); }
        Vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(Vm.Page)) Show(Vm.Page); }; Vm.Toast += ShowToast;
        bool filling = false; ProfileBox.SelectionChanged += (_, _) => { if (!filling && ProfileBox.SelectedItem is string s0) Vm.ActiveProfile = s0; };
        Vm.Updated += () => { WorkspaceText.Text = Vm.Session?.Workspace.Title ?? "No setup open"; WorkspaceText.ToolTip = WorkspaceText.Text; filling = true; ProfileBox.ItemsSource = Vm.Profiles.ToList(); ProfileBox.SelectedItem = Vm.ActiveProfile; filling = false; Badges(); };
        if (Vm.Settings.Layout.TryGetValue("window", out var s) && s.Split(',') is { Length: 4 } f && f.Take(3).Select(x => double.TryParse(x, CultureInfo.InvariantCulture, out var d) ? d : 0).ToArray() is var n2 && n2[0] >= MinWidth) { Width = Math.Min(n2[0], SystemParameters.VirtualScreenWidth); Height = Math.Min(n2[1], SystemParameters.VirtualScreenHeight); if (f[3] == "1") WindowState = WindowState.Maximized; }
        if (Vm.Settings.Layout.GetValueOrDefault("rail") == "compact") SetCompact(true, false);
        RailBtn.Click += (_, _) => SetCompact(!_compact, true); FindBtn.Click += (_, _) => OpenPalette(); ThemeBtn.Click += (_, _) => App.Current.SetTheme(!Vm.Settings.LightTheme);
        MinBtn.Click += (_, _) => WindowState = WindowState.Minimized; MaxBtn.Click += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; CloseBtn.Click += (_, _) => Close();
        // A maximized window without a system frame extends past the screen edge by the resize border.
        StateChanged += (_, _) => { Root.Margin = new(WindowState == WindowState.Maximized ? 7 : 0); MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922"; };
        AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) => { if (e.OriginalSource is ScrollViewer { Tag: "page" } v) TitleFill.Opacity = Math.Clamp((v.VerticalOffset - 60) / 80, 0, 1); }));
        PreviewKeyDown += Keys; PaletteScrim.MouseLeftButtonDown += (_, _) => ClosePalette(); PaletteText.TextChanged += (_, _) => Fill(); PaletteList.PreviewMouseLeftButtonUp += (_, e) => { if (RowDrag.Up<ListBoxItem>(e.OriginalSource)?.DataContext is PaletteItem i) Run(i); };
        DragEnter += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) DropHint.Visibility = Visibility.Visible; }; DragLeave += (_, _) => DropHint.Visibility = Visibility.Collapsed; DragOver += (_, e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.Copy; e.Handled = true; } };
        Drop += async (_, e) => { DropHint.Visibility = Visibility.Collapsed; if (e.Data.GetData(DataFormats.FileDrop) is string[] l) { e.Handled = true; Activate(); foreach (var x in l) await Vm.InstallAsync(x); } };
        SizeChanged += (_, _) => MovePill(false); Loaded += (_, _) => MovePill(false); Show(Vm.Page);
    }

    // ---- navigation ----
    private void Show(Page p)
    {
        foreach (var r in _nav) r.IsChecked = (Page)r.DataContext == p; MovePill(true);
        if (!_views.TryGetValue(p, out var v)) _views[p] = v = p switch { Page.Dashboard => new DashboardView(), Page.Mods => new ModsView(), Page.Plugins => new PluginsView(), Page.Conflicts => new ConflictsView(), Page.Files => new FilesView(), Page.Archives => new ArchivesView(), Page.Compare => new CompareView(), Page.Diagnostics => new DiagnosticsView(), Page.Profiles => new ProfilesView(), _ => new SettingsView() };
        Palette.Visibility = Visibility.Collapsed; if (Host.Content == v) return; Host.Content = v; TitleFill.Opacity = 0; if (!Motion) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut }; var t = new TranslateTransform(); v.RenderTransform = t; v.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))); t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = ease });
    }
    private void MovePill(bool animate)
    {
        var r = _nav.FirstOrDefault(n => n.IsChecked == true); bool main = r is not null && Nav.Children.Contains(r); Pill.Opacity = main ? 1 : 0; foreach (var n in NavBottom.Children.OfType<NavItem>()) if (n == r) n.SetResourceReference(BackgroundProperty, "Selected"); else n.Background = Brushes.Transparent; if (!main || !Nav.IsLoaded) return;
        Nav.UpdateLayout(); var y = r!.TranslatePoint(new(0, 0), Nav).Y; if (!Motion || !animate) { PillPos.BeginAnimation(TranslateTransform.YProperty, null); PillPos.Y = y; } else PillPos.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
    private void SetCompact(bool on, bool animate)
    {
        _compact = on; foreach (var n in _nav) { n.Compact = on; n.ToolTip = on ? n.Content : null; } BrandText.Visibility = ProfilePanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible; Vm.Settings.Layout["rail"] = on ? "compact" : "wide"; var w = on ? 64.0 : 224.0;
        if (animate && Motion) Rail.BeginAnimation(WidthProperty, new DoubleAnimation(w, TimeSpan.FromMilliseconds(200)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }); else { Rail.BeginAnimation(WidthProperty, null); Rail.Width = w; }
    }
    private void Badges()
    {
        var a = Vm.AnalysisResult; void B(Page p, int n, Severity s) { var i = _nav.First(x => (Page)x.DataContext == p); i.Badge = n > 999 ? "999+" : n > 0 ? n.ToString() : ""; i.BadgeSeverity = s; }
        int crit = a?.Diagnostics.Count(d => d.Severity == Severity.Critical) ?? 0, warn = a?.Diagnostics.Count(d => d.Severity == Severity.Warning) ?? 0; B(Page.Diagnostics, crit + warn, crit > 0 ? Severity.Critical : Severity.Warning);
        var c = a is null ? 0 : a.FileConflictCount + (a.RecordsIncluded ? a.RecordConflictCount : 0); B(Page.Conflicts, c, a?.Records.Conflicts.Any(x => x.Severity == Severity.Critical) == true ? Severity.Critical : Severity.Warning);
    }
    /// <summary>Recreates pages so brushes resolved in code follow the new theme.</summary>
    public void ReloadViews() { GridState.Release(); foreach (var v in _views.Values.OfType<IPage>()) v.Detach(); Vm.ClearPageRequests(); _views.Clear(); Host.Content = null; Show(Vm.Page); Badges(); }
    public void Dim(bool on) => DimLayer.Visibility = on ? Visibility.Visible : Visibility.Collapsed;

    // ---- keyboard and command palette ----
    private void Keys(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (Palette.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) ClosePalette(); else if (e.Key is Key.Down or Key.Up && PaletteList.Items.Count > 0) { PaletteList.SelectedIndex = (PaletteList.SelectedIndex + (e.Key == Key.Down ? 1 : -1) + PaletteList.Items.Count) % PaletteList.Items.Count; PaletteList.ScrollIntoView(PaletteList.SelectedItem); } else if (e.Key == Key.Enter && PaletteList.SelectedItem is PaletteItem i) Run(i); else return;
            e.Handled = true; return;
        }
        if (e.Key == Key.F5) Vm.RefreshCommand.Execute(null); else if (e.Key == Key.F6) Vm.AnalyzeCommand.Execute(null); else if (ctrl && e.Key is Key.K or Key.P && ctrl) OpenPalette(); else if (ctrl && e.Key == Key.B) SetCompact(!_compact, true); else if (ctrl && e.Key is >= Key.D1 and <= Key.D9) Vm.Page = Items[e.Key - Key.D1].P; else return; e.Handled = true;
    }
    private IInputElement? _back;
    public void OpenPalette(string text = "")
    {
        _back = Keyboard.FocusedElement; PaletteText.Text = text; Fill(); Palette.Visibility = Visibility.Visible; PaletteText.Focus(); PaletteText.CaretIndex = text.Length; if (!Motion) return;
        Palette.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120))); var t = new TranslateTransform(); PaletteBox.RenderTransform = t; t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-12, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }
    public void ClosePalette() { Palette.Visibility = Visibility.Collapsed; _back?.Focus(); }
    private void Run(PaletteItem i) { Palette.Visibility = Visibility.Collapsed; i.Run(); }
    private IEnumerable<PaletteItem> Candidates()
    {
        foreach (var (p, n, g, _) in Items) yield return new(n, "Page", g, () => Vm.Page = p); const string act = "\uE945";
        yield return new("Analyze now", "Action", act, () => Vm.AnalyzeCommand.Execute(null)); yield return new("Rescan folders", "Action", act, () => Vm.RefreshCommand.Execute(null)); yield return new("Sort plugins", "Action", act, () => Vm.SortPluginsCommand.Execute(null)); if (Vm.IsStandalone) yield return new("Deploy to the game folder", "Action", act, () => Vm.DeployCommand.Execute(null));
        yield return new("Show the conflict map", "Action", act, () => Vm.ShowConflicts("Map")); yield return new("Show serious problems", "Action", act, () => Vm.ShowDiagnostics("Critical")); yield return new("Switch between dark and light", "Action", act, () => App.Current.SetTheme(!Vm.Settings.LightTheme)); yield return new("Download the LOOT masterlist", "Action", act, () => Vm.DownloadMasterlistCommand.Execute(null));
        yield return new("Author: Vensemble on GitHub", "Link", "\uE8A7", () => Links.Open(Links.Author));
        foreach (var p in Vm.Profiles.Where(p => p != Vm.ActiveProfile)) yield return new($"Switch to profile {p}", "Profile", "\uE77B", () => _ = Vm.SwitchProfileAsync(p));
        foreach (var m in Vm.Mods.Where(m => !m.IsSeparator)) yield return new(m.Name, m.Enabled ? "Mod" : "Mod, disabled", "\uE74C", () => Vm.FindMod(m.Mod)); foreach (var p in Vm.Plugins) yield return new(p.Name, p.Active ? "Plugin" : "Plugin, inactive", "\uEA86", () => Vm.FindPlugin(p.Name));
    }
    private void Fill()
    {
        var q = PaletteText.Text.Trim(); var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var l = Candidates().Where(c => words.All(w => c.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase))).Select((c, i) => (c, i)).OrderBy(x => q.Length == 0 ? 0 : x.c.Name.StartsWith(q, StringComparison.CurrentCultureIgnoreCase) ? 0 : x.c.Name.Contains(" " + q, StringComparison.CurrentCultureIgnoreCase) ? 1 : 2).ThenBy(x => x.i).Select(x => x.c).Take(q.Length == 0 ? 14 : 50).ToList();
        PaletteList.ItemsSource = l; PaletteList.SelectedIndex = l.Count > 0 ? 0 : -1; PaletteEmpty.Visibility = l.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- toasts ----
    private void ShowToast(string text, Severity s)
    {
        var g = new DockPanel(); g.Children.Add(new TextBlock { Text = Sev.Glyph(s), Foreground = Sev.Brush(s), Style = (Style)FindResource("Icon"), FontSize = 15, Margin = new(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top }); g.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Body") });
        var b = new Border { Child = g, CornerRadius = new(10), Padding = new(16, 12, 16, 12), Margin = new(0, 8, 0, 0), BorderThickness = new(1), RenderTransform = new TranslateTransform(), Cursor = Cursors.Hand }; b.SetResourceReference(Border.BackgroundProperty, "Raised"); b.SetResourceReference(Border.BorderBrushProperty, "Line"); System.Windows.Automation.AutomationProperties.SetLiveSetting(b, System.Windows.Automation.AutomationLiveSetting.Polite);
        while (Toasts.Children.Count > 2) Toasts.Children.RemoveAt(0); Toasts.Children.Add(b); var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(s >= Severity.Warning ? 8 : 4) }; b.MouseEnter += (_, _) => t.Stop(); b.MouseLeave += (_, _) => t.Start(); b.MouseLeftButtonUp += (_, _) => { t.Stop(); Toasts.Children.Remove(b); };
        if (Motion) { b.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))); ((TranslateTransform)b.RenderTransform).BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }); }
        t.Tick += (_, _) => { t.Stop(); if (!Motion) { Toasts.Children.Remove(b); return; } var o = new DoubleAnimation(0, TimeSpan.FromMilliseconds(200)); o.Completed += (_, _) => Toasts.Children.Remove(b); b.BeginAnimation(OpacityProperty, o); }; t.Start();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (Dialogs.Silent) { base.OnClosing(e); return; } if (Vm.IsBusy && Vm.Status.StartsWith("Linking") && !Dialogs.Confirm("Deployment is running", "Closing now leaves it unfinished. It can be recovered the next time you start.", "Close anyway", true)) { e.Cancel = true; return; }
        var b = WindowState == WindowState.Maximized ? RestoreBounds : new Rect(Left, Top, ActualWidth, ActualHeight); GridState.SaveAll(); Vm.Settings.Layout["window"] = string.Create(CultureInfo.InvariantCulture, $"{b.Width:0},{b.Height:0},0,{(WindowState == WindowState.Maximized ? 1 : 0)}"); Vm.SaveSettings(); base.OnClosing(e);
    }
}
