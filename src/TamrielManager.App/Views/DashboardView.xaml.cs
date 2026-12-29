using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using TamrielManager.App.Controls;
using TamrielManager.Core.Plugins;

namespace TamrielManager.App.Views;

public partial class DashboardView : PageBase
{
    public DashboardView() { InitializeComponent(); Margin = new(0); Folder.Click += (_, _) => { if (Vm.Session is { } s) OpenFolder(s.Game.RootPath); }; ReviewBtn.Click += (_, _) => Vm.Page = ViewModels.Page.Diagnostics; Bar.SegmentClicked += s => Vm.ShowMods(s.Severity); }
    protected override void Refresh()
    {
        Tiles.Children.Clear(); Inventory.Children.Clear(); Issues.Children.Clear(); Legend.Children.Clear(); Slots.Children.Clear(); Types.Children.Clear(); var s = Vm.Session; var a = Vm.AnalysisResult; Folder.IsEnabled = s is not null; if (s is null) { Headline.Text = "No Skyrim setup is open"; GameText.Text = Vm.OpenError ?? "Choose your game in Settings."; Sky.SetState(null); ReviewBtn.IsEnabled = false; return; }
        GameText.Text = $"{s.Game.EditionText}  ·  {s.Workspace.Title}  ·  {s.Workspace.ActiveProfile}"; GameText.ToolTip = s.Game.RootPath;
        var mods = Vm.Mods.Where(m => !m.IsSeparator).ToList(); int on = mods.Count(m => m.Enabled), crit = a?.Diagnostics.Count(d => d.Severity == Severity.Critical) ?? 0, warn = a?.Diagnostics.Count(d => d.Severity == Severity.Warning) ?? 0, missing = a?.Diagnostics.Count(d => d.Category == "Missing requirement") ?? 0;
        Headline.Text = a is null ? (Vm.IsBusy || Vm.Settings.AutoAnalyze ? "Reading your setup" : "Run an analysis to check your setup") : crit > 0 ? $"{crit} serious problem{(crit == 1 ? "" : "s")} to fix" : warn > 0 ? $"Playable, with {warn} thing{(warn == 1 ? "" : "s")} to review" : mods.Count == 0 ? "Ready for your first mod" : "All clear"; ReviewBtn.IsEnabled = a is not null; ReviewBtn.Visibility = a is not null && crit + warn > 0 ? Visibility.Visible : Visibility.Collapsed;
        Sky.SetState(a is null ? null : crit > 0 ? Severity.Critical : warn > 0 ? Severity.Warning : Severity.Ok);
        Tile("Critical errors", a is null ? null : crit, Severity.Critical, () => Vm.ShowDiagnostics("Critical")); Tile("Missing requirements", a is null ? null : missing, Severity.Critical, () => Vm.ShowDiagnostics("Missing requirement")); Tile("Possible issues", a is null ? null : warn, Severity.Warning, () => Vm.ShowDiagnostics("Warning"));
        Tile("Files in conflict", a?.FileConflictCount, Severity.Warning, () => Vm.ShowConflicts("Files"), "Files that several mods provide in different versions"); Tile("Record conflicts", a?.RecordsIncluded == true ? a.RecordConflictCount : null, Severity.Warning, () => Vm.ShowConflicts("Records"), "Plugin records where one mod discards another mod's changes");
        Fact(mods.Count, "installed mods", () => Vm.ShowMods(null)); Fact(on, "enabled", () => Vm.ShowMods(null)); Fact(mods.Count - on, "disabled", () => Vm.ShowMods(Severity.Disabled)); Fact(s.Plugins.Count(p => p.Active), $"of {s.Plugins.Count:N0} plugins active", () => Vm.Page = ViewModels.Page.Plugins); if (a is not null) Fact(a.VanillaFilesReplaced, "original files replaced", () => Vm.ShowConflicts("Files:Vanilla"), "Mods replacing game files is normal. This is only for information.");
        var top = a?.Diagnostics.Where(d => d.Severity >= Severity.Warning).Take(8).ToList() ?? [];
        foreach (var d in top)
        {
            var l = SevLine(d.Severity, d.Title); var t = (TextBlock)l.Children[1]; l.Children.Remove(t); var st = new StackPanel(); st.Children.Add(t); st.Children.Add(Text(d.Subject, "Dim", new(0))); l.Children.Add(st);
            var b = new Button { Content = l, Style = (Style)FindResource("Btn"), Template = TileTemplate(), Padding = new(10, 6, 10, 6), Margin = new(0), Background = System.Windows.Media.Brushes.Transparent, ToolTip = d.Explanation }; b.Click += (_, _) => Vm.ShowDiagnostics(d.Category); Issues.Children.Add(b);
        }
        if (top.Count == 0) Issues.Children.Add(Text(a is null ? "Results appear here when the analysis is done." : mods.Count == 0 ? "Drop a mod archive onto this window to install it, or choose your Mod Organizer 2 or Vortex setup in Settings." : "Nothing needs your attention.", "Dim", new(10, 0, 10, 0)));
        var seg = new[] { (Severity.Ok, "No problems"), (Severity.Info, "Information"), (Severity.Warning, "Needs attention"), (Severity.Critical, "Serious"), (Severity.Disabled, "Disabled") }.Select(x => new Segment(x.Item2, mods.Count(m => m.Status == x.Item1), x.Item1)).ToList(); Bar.Set(seg); foreach (var x in seg.Where(x => x.Value > 0)) { var l = SevLine(x.Severity, $"{x.Label}  {x.Value:N0}", () => Vm.ShowMods(x.Severity)); l.Margin = new(0, 0, 18, 4); Legend.Children.Add(l); } if (mods.Count == 0) Legend.Children.Add(Text("No mods installed yet.", "Dim"));
        Meter(Slots, "Full plugins", s.Plugins.Count(p => p.Active && !p.IsLight), LoadOrder.MaxFull); Meter(Slots, "Light plugins", s.Plugins.Count(p => p.Active && p.IsLight), LoadOrder.MaxLight);
        var by = a?.Records.Conflicts.Where(c => c.Severity >= Severity.Warning).GroupBy(c => c.Category).Select(g => (g.Key, N: g.Count())).OrderByDescending(g => g.N).Take(6).ToList() ?? []; foreach (var (k, n) in by) Meter(Types, k, n, by[0].N, false, () => Vm.ShowConflicts("Records:" + k)); TypesBox.Visibility = by.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
    private void Tile(string label, int? value, Severity s, Action click, string? tip = null)
    {
        var p = new StackPanel(); var n = new CountText { Style = (Style)FindResource("H1"), FontSize = 36, FontWeight = FontWeights.Normal }; n.Set(value); p.Children.Add(n); var h = new StackPanel { Orientation = Orientation.Horizontal }; if (value > 0) h.Children.Add(new TextBlock { Text = Sev.Glyph(s), Foreground = Sev.Brush(s), Style = (Style)FindResource("Icon"), FontSize = 12, Margin = new(0, 1, 6, 0) }); h.Children.Add(Text(label, "Dim", new(0))); p.Children.Add(h);
        var b = new Button { Content = p, Style = (Style)FindResource("Btn"), Template = TileTemplate(), Padding = new(14, 6, 14, 10), Margin = new(0), ToolTip = tip, Background = System.Windows.Media.Brushes.Transparent }; System.Windows.Automation.AutomationProperties.SetName(b, $"{label}: {value?.ToString() ?? "not analyzed"}"); b.Click += (_, _) => click(); Tiles.Children.Add(b);
    }
    private void Fact(int n, string text, Action click, string? tip = null)
    {
        var t = new TextBlock { FontSize = 13 }; t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2"); var r = new System.Windows.Documents.Run(n.ToString("N0") + " ") { FontWeight = FontWeights.SemiBold }; r.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Ink"); t.Inlines.Add(r); t.Inlines.Add(text);
        var b = new Button { Content = t, Style = (Style)FindResource("Btn"), Template = TileTemplate(), Padding = new(8, 4, 8, 4), Margin = new(-8, 0, 22, 0), Background = System.Windows.Media.Brushes.Transparent, ToolTip = tip }; b.Click += (_, _) => click(); Inventory.Children.Add(b);
    }
    private static ControlTemplate? _t; private static ControlTemplate TileTemplate() => _t ??= (ControlTemplate)System.Windows.Markup.XamlReader.Parse("""<ControlTemplate TargetType="Button" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"><Border x:Name="B" Background="{TemplateBinding Background}" CornerRadius="8" Padding="{TemplateBinding Padding}" BorderThickness="1" BorderBrush="Transparent"><ContentPresenter/></Border><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="B" Property="Background" Value="{DynamicResource Hover}"/></Trigger><Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="B" Property="BorderBrush" Value="{DynamicResource Accent}"/></Trigger></ControlTemplate.Triggers></ControlTemplate>""");
    private void Meter(Panel to, string label, int n, int max, bool limit = true, Action? click = null)
    {
        var d = new DockPanel { Margin = new(0, 4, 0, 2) }; var v = Text(limit ? $"{n:N0} of {max:N0}" : $"{n:N0}", "Dim", new(0)); DockPanel.SetDock(v, Dock.Right); d.Children.Add(v); d.Children.Add(Text(label, "Body", new(0))); var track = new Grid { Height = 6, Margin = new(0, 2, 0, 6) }; var f = max == 0 ? 0 : Math.Min(1, (double)n / max); track.ColumnDefinitions.Add(new() { Width = new(f, GridUnitType.Star) }); track.ColumnDefinitions.Add(new() { Width = new(1 - f, GridUnitType.Star) });
        var bg = new Border { CornerRadius = new(3) }; bg.SetResourceReference(Border.BackgroundProperty, "Raised"); Grid.SetColumnSpan(bg, 2); track.Children.Add(bg); var fill = new Border { CornerRadius = new(3) }; fill.SetResourceReference(Border.BackgroundProperty, limit && f > 0.98 ? "SevCritical" : limit && f > 0.9 ? "SevWarning" : "Ink2"); track.Children.Add(fill); var s = new StackPanel { Background = System.Windows.Media.Brushes.Transparent, ToolTip = $"{label}: {v.Text}" }; s.Children.Add(d); s.Children.Add(track); if (click is not null) { s.Cursor = Cursors.Hand; s.MouseLeftButtonUp += (_, _) => click(); } to.Children.Add(s);
    }
}
