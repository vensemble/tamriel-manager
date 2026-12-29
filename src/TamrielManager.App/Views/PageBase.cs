using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using TamrielManager.App.ViewModels;

namespace TamrielManager.App.Views;

public interface IPage { void Detach(); }
/// <summary>Refreshes when session data changes, but only while visible; otherwise on next display.</summary>
public abstract class PageBase : UserControl, IPage
{
    protected static MainViewModel Vm => App.Vm; private bool _dirty = true;
    protected PageBase() { DataContext = Vm; Margin = new(24, 58, 24, 0); Vm.Updated += OnUpdated; Loaded += (_, _) => Flush(); }
    private void OnUpdated() { _dirty = true; if (IsLoaded) Flush(); }
    private void Flush() { if (!_dirty) return; _dirty = false; Refresh(); }
    protected abstract void Refresh(); public virtual void Detach() => Vm.Updated -= OnUpdated;
    /// <summary>Runs an action shortly after the last call; used for search boxes.</summary>
    protected static Action Debounce(Action a) { var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) }; t.Tick += (_, _) => { t.Stop(); a(); }; return () => { t.Stop(); t.Start(); }; }
    protected static bool Has(string? text, string q) => text?.Contains(q, StringComparison.OrdinalIgnoreCase) == true;
    protected static MenuItem Item(string header, Action click, string? gesture = null) { var m = new MenuItem { Header = header, InputGestureText = gesture ?? "" }; m.Click += (_, _) => click(); return m; }
    protected static void OpenFolder(string path) { if (Directory.Exists(path)) System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true }); }
    protected static void Reveal(string file) { if (File.Exists(file)) System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\""); }
    protected TextBlock Text(string s, string style = "Body", Thickness? m = null) => new() { Text = s, Style = (Style)FindResource(style), Margin = m ?? new(0, 0, 0, 4) };
    protected DockPanel SevLine(Severity s, string text, Action? click = null)
    { var p = new DockPanel { Margin = new(0, 2, 0, 2) }; p.Children.Add(new TextBlock { Text = Controls.Sev.Glyph(s), Foreground = Controls.Sev.Brush(s), Style = (Style)FindResource("Icon"), FontSize = 13, Margin = new(0, 3, 8, 0), VerticalAlignment = VerticalAlignment.Top }); var t = Text(text, "Body", new(0)); p.Children.Add(t); if (click is not null) { p.Cursor = System.Windows.Input.Cursors.Hand; p.Background = System.Windows.Media.Brushes.Transparent; p.MouseLeftButtonUp += (_, _) => click(); } return p; }
}
