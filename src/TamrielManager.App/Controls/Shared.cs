using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace TamrielManager.App.Controls;

public static class Sev
{
    public static Brush Brush(Severity s) => (Brush)Application.Current.FindResource("Sev" + s);
    public static string Glyph(Severity s) => s switch { Severity.Ok => "\uE73E", Severity.Info => "\uE946", Severity.Warning => "\uE7BA", Severity.Critical => "\uEB90", _ => "\uECCA" };
    public static string Text(Severity s) => s switch { Severity.Ok => "No detected problems", Severity.Info => "Information: intentional or harmless", Severity.Warning => "Needs attention", Severity.Critical => "Serious problem", _ => "Disabled or inactive" };
}
public abstract class OneWay : IValueConverter { public abstract object Convert(object? v, Type t, object? p, CultureInfo c); public object ConvertBack(object v, Type t, object p, CultureInfo c) => Binding.DoNothing; }
public sealed class SeverityBrushConverter : OneWay { public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is Severity s ? Sev.Brush(s) : Brushes.Transparent; }
public sealed class SeverityGlyphConverter : OneWay { public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is Severity s ? Sev.Glyph(s) : ""; }
public sealed class SeverityTextConverter : OneWay { public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is Severity s ? Sev.Text(s) : ""; }
public sealed class NotConverter : OneWay { public override object Convert(object? v, Type t, object? p, CultureInfo c) => v is not true; }
/// <summary>Visible for true / non-null / non-empty / non-zero. Parameter "not" inverts.</summary>
public sealed class VisibleWhenConverter : OneWay
{
    public override object Convert(object? v, Type t, object? p, CultureInfo c)
    { bool on = v switch { null => false, bool b => b, string s => s.Length > 0, int i => i != 0, ICollection l => l.Count > 0, _ => true }; return (p as string == "not" ? !on : on) ? Visibility.Visible : Visibility.Collapsed; }
}

/// <summary>Remembers column width, order and visibility per grid, and adds a "choose columns" menu to the header.</summary>
public static class GridState
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.RegisterAttached("Key", typeof(string), typeof(GridState), new(null, OnKey));
    public static void SetKey(DependencyObject o, string v) => o.SetValue(KeyProperty, v); public static string GetKey(DependencyObject o) => (string)o.GetValue(KeyProperty);
    private static void OnKey(DependencyObject o, DependencyPropertyChangedEventArgs e)
    {
        if (o is not DataGrid g) return; bool done = false;
        g.Loaded += (_, _) =>
        {
            if (done) return; done = true; var key = "grid:" + GetKey(g);
            if (App.Vm.Settings.Layout.TryGetValue(key, out var s))
                foreach (var part in s.Split(';')) { var f = part.Split(','); if (f.Length != 4 || !int.TryParse(f[0], out var i) || i >= g.Columns.Count) continue; var c = g.Columns[i]; if (!int.TryParse(f[1], out var d) || d < 0 || d >= g.Columns.Count) continue; c.DisplayIndex = d; // a negative index was saved from a grid that was never shown, so its widths are meaningless
 if (f[2] != "*" && double.TryParse(f[2], CultureInfo.InvariantCulture, out var w) && w > 8) c.Width = w; c.Visibility = f[3] == "1" ? Visibility.Visible : Visibility.Collapsed; }
            var menu = new ContextMenu(); foreach (var c in g.Columns) { var h = c.Header as string; if (string.IsNullOrEmpty(h)) continue; var mi = new MenuItem { Header = h, IsCheckable = true, IsChecked = c.Visibility == Visibility.Visible, StaysOpenOnClick = true }; mi.Click += (_, _) => { c.Visibility = mi.IsChecked ? Visibility.Visible : Visibility.Collapsed; }; menu.Items.Add(mi); }
            var st = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader), (Style)Application.Current.FindResource(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader))); st.Setters.Add(new Setter(FrameworkElement.ContextMenuProperty, menu)); g.ColumnHeaderStyle = st;
        };
        Saving += () => { if (done && g.Columns.All(c => c.DisplayIndex >= 0) && g.ActualWidth > 0) App.Vm.Settings.Layout["grid:" + GetKey(g)] = string.Join(';', g.Columns.Select((c, i) => $"{i},{c.DisplayIndex},{(c.Width.IsStar ? "*" : c.ActualWidth.ToString("0", CultureInfo.InvariantCulture))},{(c.Visibility == Visibility.Visible ? 1 : 0)}")); };
    }
    private static event Action? Saving; public static void SaveAll() => Saving?.Invoke();
    /// <summary>Saves, then lets go of grids that are about to be replaced.</summary>
    public static void Release() { SaveAll(); Saving = null; }
}

/// <summary>Row drag-and-drop for a DataGrid. The callback receives the dragged items and the item they were dropped before (null = end).</summary>
public sealed class RowDrag
{
    private Point _start; private object? _hit; private const string Fmt = "tm-rows"; private DataGridRow? _mark;
    public RowDrag(DataGrid g, Func<string?> blocked, Action<IReadOnlyList<object>, object?> dropped)
    {
        g.AllowDrop = true;
        g.PreviewMouseLeftButtonDown += (_, e) => { _start = e.GetPosition(g); _hit = Up<CheckBox>(e.OriginalSource) is null ? Up<DataGridRow>(e.OriginalSource)?.Item : null; };
        g.PreviewMouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed || _hit is null || (e.GetPosition(g) - _start).Length < 8) return;
            if (blocked() is { } why) { App.Vm.Status = why; return; } var items = g.SelectedItems.Contains(_hit) ? g.SelectedItems.Cast<object>().ToList() : [_hit]; _hit = null; DragDrop.DoDragDrop(g, new DataObject(Fmt, items), DragDropEffects.Move); Mark(null, false);
        };
        g.DragOver += (_, e) => { if (!e.Data.GetDataPresent(Fmt)) return; e.Effects = DragDropEffects.Move; e.Handled = true; var r = Up<DataGridRow>(e.OriginalSource); Mark(r, r is not null && e.GetPosition(r).Y > r.ActualHeight / 2); };
        g.DragLeave += (_, _) => Mark(null, false);
        g.Drop += (_, e) =>
        {
            if (e.Data.GetData(Fmt) is not List<object> l) return; e.Handled = true; var r = Up<DataGridRow>(e.OriginalSource); object? before = r?.Item;
            if (r is not null && e.GetPosition(r).Y > r.ActualHeight / 2) { var i = g.Items.IndexOf(r.Item) + 1; before = i < g.Items.Count ? g.Items[i] : null; } Mark(null, false); dropped(l, before);
        };
    }
    private void Mark(DataGridRow? r, bool below) { if (_mark is not null) { _mark.BorderThickness = new(0); _mark.ClearValue(Control.OpacityProperty); } _mark = r; if (r is null) return; r.Opacity = 0.6; r.ToolTip = null; _ = below; }
    internal static T? Up<T>(object? o) where T : DependencyObject { var d = o as DependencyObject; while (d is not null and not T) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d); return d as T; }
}

public sealed record Segment(string Label, int Value, Severity Severity);
/// <summary>Single stacked bar with 2px surface gaps. The legend beside it carries labels and values.</summary>
public sealed class StatusBar : FrameworkElement
{
    private IReadOnlyList<Segment> _s = []; private readonly ToolTip _tip = new(); public event Action<Segment>? SegmentClicked;
    public StatusBar() { Height = 18; ToolTip = _tip; ToolTipService.SetInitialShowDelay(this, 80); Cursor = Cursors.Hand; }
    public void Set(IReadOnlyList<Segment> s) { _s = s.Where(x => x.Value > 0).ToList(); InvalidateVisual(); }
    private IEnumerable<(Segment S, Rect R)> Layout()
    { double t = _s.Sum(x => x.Value), gap = 2 * Math.Max(0, _s.Count - 1), x = 0; foreach (var s in _s) { var w = Math.Max(4, (ActualWidth - gap) * s.Value / t); yield return (s, new Rect(x, 0, Math.Max(0, Math.Min(w, ActualWidth - x)), ActualHeight)); x += w + 2; } }
    protected override void OnRender(DrawingContext d)
    { d.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); d.PushClip(new RectangleGeometry(new(RenderSize), 4, 4)); if (_s.Count == 0) d.DrawRectangle((Brush)FindResource("Raised"), null, new(RenderSize)); foreach (var (s, r) in Layout()) d.DrawRectangle(Sev.Brush(s.Severity), null, r); d.Pop(); }
    protected override void OnMouseMove(MouseEventArgs e) { var h = Layout().FirstOrDefault(x => x.R.Contains(e.GetPosition(this))).S; _tip.Content = h is null ? "No data" : $"{h.Label}: {h.Value:N0}"; }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { if (Layout().FirstOrDefault(x => x.R.Contains(e.GetPosition(this))).S is { } s) SegmentClicked?.Invoke(s); }
}
