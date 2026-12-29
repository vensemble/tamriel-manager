using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TamrielManager.Core.Install;

namespace TamrielManager.App.Views;

/// <summary>Themed replacements for message boxes.</summary>
public class DialogWindow : Window
{
    protected readonly StackPanel Buttons = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 20, -8, 0) }; protected readonly ContentControl Body = new() { Focusable = false };
    protected DialogWindow(string title, double width = 480)
    {
        Title = title; Width = width; SizeToContent = SizeToContent.Height; MaxHeight = 760; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; Width = width + 48; FontFamily = (FontFamily)FindResource("UiFont"); if (Application.Current.MainWindow is { IsVisible: true } m && m != this) Owner = m;
        var d = new DockPanel(); var h = new TextBlock { Text = title, Style = (Style)FindResource("H1"), FontSize = 23, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 12) }; DockPanel.SetDock(h, Dock.Top); DockPanel.SetDock(Buttons, Dock.Bottom); d.Children.Add(h); d.Children.Add(Buttons); d.Children.Add(Body);
        var card = new Border { Child = d, CornerRadius = new(14), Padding = new(26, 22, 26, 22), Margin = new(24), BorderThickness = new(1), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 32, ShadowDepth = 8, Direction = 270, Opacity = 0.4 }, RenderTransformOrigin = new(0.5, 0.5) }; card.SetResourceReference(Border.BackgroundProperty, "Surface"); card.SetResourceReference(Border.BorderBrushProperty, "Line"); Content = card;
        h.MouseLeftButtonDown += (_, e) => { if (e.ButtonState == System.Windows.Input.MouseButtonState.Pressed) DragMove(); }; var main = Owner as MainWindow; Closed += (_, _) => main?.Dim(false);
        Loaded += (_, _) => { main?.Dim(true); if (Dialogs.Silent || !SystemParameters.ClientAreaAnimation) return; var t = new ScaleTransform(); card.RenderTransform = t; var a = new System.Windows.Media.Animation.DoubleAnimation(0.96, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } }; t.BeginAnimation(ScaleTransform.ScaleXProperty, a); t.BeginAnimation(ScaleTransform.ScaleYProperty, a); };
    }
    protected Button Add(string text, bool primary, Action click, bool cancel = false) { var b = new Button { Content = text, Style = (Style)FindResource(primary ? "Primary" : "Btn"), IsDefault = primary, IsCancel = cancel, MinWidth = 88 }; b.Click += (_, _) => click(); Buttons.Children.Add(b); return b; }
}
public static class Dialogs
{
    /// <summary>Set by the screenshot mode so nothing can block.</summary>
    /// <summary>No windows are shown; messages go to the log and confirmations are answered by <see cref="Answer"/> (default: no).</summary>
    public static bool Silent; internal static Func<string, bool>? Answer;
    private sealed class Message : DialogWindow
    {
        public Message(string title, string text, string? action, bool danger) : base(title)
        {
            Body.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 480, Content = new TextBlock { Text = text, Style = (Style)FindResource("Body") } };
            if (action is null) Add("Close", true, () => DialogResult = true, true); else { var b = Add(action, !danger, () => DialogResult = true); if (danger) { b.SetResourceReference(Control.BackgroundProperty, "SevCritical"); b.Foreground = Brushes.White; } Add("Cancel", false, () => DialogResult = false, true); }
        }
    }
    private sealed class Prompt : DialogWindow { public readonly TextBox Box = new(); public Prompt(string title, string label, string value) : base(title, 420) { var s = new StackPanel(); s.Children.Add(new TextBlock { Text = label, Style = (Style)FindResource("Dim"), Margin = new(0, 0, 0, 6) }); Box.Text = value; s.Children.Add(Box); Body.Content = s; Add("OK", true, () => { if (Box.Text.Trim().Length > 0) DialogResult = true; }); Add("Cancel", false, () => DialogResult = false, true); Loaded += (_, _) => { Box.Focus(); Box.SelectAll(); }; } }
    public static void Info(string title, string text) { if (!Silent) new Message(title, text, null, false).ShowDialog(); else Log.Info($"[dialog] {title}: {text}"); }
    public static void Error(string title, string text) => Info(title, text + "\n\nDetails are in the log (Settings).");
    public static bool Confirm(string title, string text, string action, bool danger = false) => Silent ? Answer?.Invoke(title) == true : new Message(title, text, action, danger).ShowDialog() == true;
    public static string? Ask(string title, string label, string value = "") { var p = new Prompt(title, label, value); return p.ShowDialog() == true ? p.Box.Text.Trim() : null; }
}

/// <summary>Plain install (pick the content folder) or a scripted FOMOD installer.</summary>
public sealed class InstallDialog : DialogWindow
{
    private readonly StagedPackage _pkg; private readonly FomodInstaller? _f; private readonly string _mods; private int _step = -1; private readonly Stack<int> _history = new(); private readonly TextBox _name = new(); private readonly CheckBox _enable = new() { Content = "Enable the mod and its plugins after installing", IsChecked = true, Margin = new(0, 12, 0, 0) }; private string? _root;
    private readonly TextBlock _err = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 0) };
    public string ModName => _name.Text.Trim(); public bool EnableAfter => _enable.IsChecked == true; public string? ContentRoot => _f is null ? _root : null; public IReadOnlyList<FomodFile>? Files { get; private set; }
    public InstallDialog(StagedPackage pkg, FomodInstaller? f, string modsPath) : base(f?.ModuleName ?? "Install mod", 700)
    { _pkg = pkg; _f = f; _mods = modsPath; _root = pkg.DataRoot; _name.Text = pkg.SuggestedName; _err.SetResourceReference(TextBlock.ForegroundProperty, "SevCritical"); First(); }
    private TextBlock T(string s, string style = "Dim") => new() { Text = s, Style = (Style)FindResource(style), Margin = new(0, 0, 0, 6) };
    private void First()
    {
        _step = -1; _err.Text = ""; var s = new StackPanel(); s.Children.Add(T("Mod name")); if (_name.Parent is Panel p) p.Children.Remove(_name); s.Children.Add(_name); if (_enable.Parent is Panel p2) p2.Children.Remove(_enable); s.Children.Add(_enable);
        if (_f is null)
        {
            var info = T(""); info.Margin = new(0, 14, 0, 6); void Show() => info.Text = _root is null ? "The mod layout was not recognised. Select the folder that belongs in Data." : $"Content folder: {(_root == _pkg.TempDir ? "(top level)" : Path.GetRelativePath(_pkg.TempDir, _root))}"; Show(); s.Children.Add(info);
            var tree = new TreeView { Height = 260 }; tree.Items.Add(Node(new DirectoryInfo(_pkg.TempDir), 0)); tree.SelectedItemChanged += (_, e) => { if (e.NewValue is TreeViewItem { Tag: string d }) { _root = d; Show(); } }; s.Children.Add(tree);
        }
        else { var c = T($"This mod includes an installer with {_f.Steps.Count} step{(_f.Steps.Count == 1 ? "" : "s")}."); c.Margin = new(0, 14, 0, 0); s.Children.Add(c); if (_f.ModuleRequirementError() is { } e) _err.Text = e; }
        Detach(_err); s.Children.Add(_err); Body.Content = s; Nav(false);
    }
    private static void Detach(FrameworkElement e) { if (e.Parent is Panel p) p.Children.Remove(e); }
    private static TreeViewItem Node(DirectoryInfo d, int depth) { var n = new TreeViewItem { Header = depth == 0 ? "(top level)" : d.Name, Tag = d.FullName, IsExpanded = depth < 2 }; foreach (var x in d.EnumerateDirectories().Take(400)) n.Items.Add(Node(x, depth + 1)); foreach (var f in d.EnumerateFiles().Take(100)) n.Items.Add(new TreeViewItem { Header = f.Name, Opacity = 0.6 }); return n; }
    private int NextVisible(int from) { for (int i = from + 1; i < (_f?.Steps.Count ?? 0); i++) if (_f!.IsVisible(i)) return i; return -1; }
    private void Nav(bool back)
    {
        Buttons.Children.Clear(); if (back) Add("Back", false, () => { var p = _history.Pop(); if (p < 0) First(); else Step(p, false); }); bool last = _f is null || NextVisible(_step) < 0; Add(last ? "Install" : "Next", true, () => Next(last)); Add("Cancel", false, () => DialogResult = false, true);
    }
    internal void Advance() => Next(NextVisible(_step) < 0);
    private void Next(bool last)
    {
        _err.Text = ""; if (ModName.Length == 0) { _err.Text = "Enter a name."; return; }
        try { if (Directory.Exists(Path.Combine(_mods, SafeFile.SanitizeName(ModName)))) { _err.Text = "A mod with this name already exists. Choose another name, or uninstall the existing mod first."; if (_step >= 0) First(); return; } } catch (ArgumentException e) { _err.Text = e.Message; return; }
        if (_step >= 0 && _f!.Validate(_step) is { } v) { _err.Text = v; return; } if (_f is null && _root is null) { _err.Text = "Select the content folder first."; return; }
        if (last) { Files = _f?.Resolve(); DialogResult = true; return; } _history.Push(_step); Step(NextVisible(_step), true);
    }
    private void Step(int i, bool defaults)
    {
        _step = i; if (defaults) _f!.ApplyDefaults(i); var st = _f!.Steps[i]; var flags = _f.FlagsBefore(i); var left = new StackPanel(); left.Children.Add(T(st.Name, "H2")); var desc = T("", "Body"); var img = new Image { MaxHeight = 220, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new(0, 0, 0, 10) };
        foreach (var g in st.Groups)
        {
            var h = T(g.Name + g.Type switch { FomodGroupType.SelectExactlyOne => " (choose one)", FomodGroupType.SelectAtLeastOne => " (choose at least one)", FomodGroupType.SelectAtMostOne => " (choose up to one)", FomodGroupType.SelectAll => " (all required)", _ => "" }); h.Margin = new(0, 12, 0, 4); left.Children.Add(h); var gn = Guid.NewGuid().ToString();
            foreach (var o in g.Options)
            {
                var type = _f.TypeOf(o, flags); System.Windows.Controls.Primitives.ToggleButton b = g.Type == FomodGroupType.SelectExactlyOne ? new RadioButton { GroupName = gn } : new CheckBox(); b.Content = o.Name + (type == FomodOptionType.Recommended ? "  (recommended)" : type == FomodOptionType.NotUsable ? "  (not available)" : ""); b.IsChecked = o.Selected; b.Margin = new(0, 2, 0, 2); b.IsEnabled = type is not (FomodOptionType.NotUsable or FomodOptionType.Required) && g.Type != FomodGroupType.SelectAll;
                b.Checked += (_, _) => { o.Selected = true; if (g.Type == FomodGroupType.SelectAtMostOne) foreach (var c in left.Children.OfType<CheckBox>().Where(c => c != b && c.Tag is FomodOption x && g.Options.Contains(x))) c.IsChecked = false; Nav(true); }; b.Unchecked += (_, _) => { o.Selected = false; Nav(true); }; b.Tag = o;
                b.MouseEnter += (_, _) => { desc.Text = o.Description; img.Source = null; if (o.Image is { Length: > 0 }) try { var p = SafeFile.CombineInside(_pkg.Root, o.Image.Replace('/', '\\')); if (File.Exists(p)) { var bi = new System.Windows.Media.Imaging.BitmapImage(); bi.BeginInit(); bi.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; bi.UriSource = new Uri(p); bi.DecodePixelWidth = 600; bi.EndInit(); img.Source = bi; } } catch (Exception e) when (e is IOException or NotSupportedException or InvalidDataException or ArgumentException) { Log.Warn($"Installer image: {e.Message}"); } }; left.Children.Add(b);
            }
        }
        var grid = new Grid { Height = 430 }; grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); grid.ColumnDefinitions.Add(new() { Width = new(20) }); grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); grid.Children.Add(new ScrollViewer { Content = left, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }); var r = new StackPanel(); r.Children.Add(img); r.Children.Add(desc); var rs = new ScrollViewer { Content = r, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetColumn(rs, 2); grid.Children.Add(rs);
        var s = new StackPanel(); s.Children.Add(grid); Detach(_err); s.Children.Add(_err); Body.Content = s; Nav(true);
    }
}
