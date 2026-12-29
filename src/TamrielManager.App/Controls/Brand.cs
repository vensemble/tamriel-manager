using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace TamrielManager.App.Controls;

/// <summary>
/// The dashboard's sky. The aurora takes the colour of the most serious finding, so the state of the setup is visible at a
/// glance (the headline always says it in words too). Rendered into a tiny bitmap at a low rate, so it costs almost nothing.
/// </summary>
public sealed class Horizon : FrameworkElement
{
    private const int W = 200, H = 64; private readonly WriteableBitmap _bmp = new(W, H, 96, 96, PixelFormats.Pbgra32, null); private readonly byte[] _px = new byte[W * H * 4]; private readonly DispatcherTimer _timer; private double _t = 40;
    private Color _a = Color.FromRgb(90, 130, 170), _b = Color.FromRgb(70, 90, 160), _ta, _tb;
    public Horizon()
    {
        _ta = _a; _tb = _b; RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality); ClipToBounds = true; IsHitTestVisible = false; _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) }; _timer.Tick += (_, _) => { if (Window.GetWindow(this) is { IsActive: false }) return; _t += 0.05; Step(0.06); };
        IsVisibleChanged += (_, _) => { if (IsVisible && SystemParameters.ClientAreaAnimation) _timer.Start(); else _timer.Stop(); }; Unloaded += (_, _) => _timer.Stop();
    }
    /// <summary>Null while nothing is known yet.</summary>
    public void SetState(Severity? s)
    {
        (_ta, _tb) = s switch { Severity.Critical => (Color.FromRgb(240, 86, 78), Color.FromRgb(140, 60, 150)), Severity.Warning => (Color.FromRgb(246, 186, 78), Color.FromRgb(196, 84, 120)), null => (Color.FromRgb(90, 130, 170), Color.FromRgb(70, 90, 160)), _ => (Color.FromRgb(88, 226, 190), Color.FromRgb(84, 108, 214)) };
        Step(SystemParameters.ClientAreaAnimation && IsVisible && !Views.Dialogs.Silent ? 0.06 : 1);
    }
    private static Color Mix(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    private static double Noise(double x) { double i = Math.Floor(x), f = x - i; f = f * f * (3 - 2 * f); static double R(double n) { var v = Math.Sin(n * 127.1) * 43758.5453; return v - Math.Floor(v); } return R(i) * (1 - f) + R(i + 1) * f; }
    private void Step(double ease)
    {
        _a = ease >= 1 ? _ta : Mix(_a, _ta, ease); _b = ease >= 1 ? _tb : Mix(_b, _tb, ease); Array.Clear(_px); bool light = App.Vm.Settings.LightTheme;
        for (int layer = 0; layer < 2; layer++) for (int x = 0; x < W; x++)
            {
                double u = (double)x / W, mask = Math.Clamp((u - 0.16) / 0.45, 0, 1); mask *= mask * (3 - 2 * mask); if (mask <= 0) continue; double p = _t * (layer == 0 ? 0.10 : 0.07) + layer * 9;
                double edge = H * (0.60 - layer * 0.16 + 0.13 * Math.Sin(u * 5.2 + p) + 0.06 * Math.Sin(u * 12.5 - p * 1.7)), rays = 0.45 + 0.75 * Noise(u * 26 + p * 1.6 + layer * 40) * (0.5 + Noise(u * 70 - p * 2)), tall = H * (0.42 + 0.22 * Noise(u * 7 - p));
                for (int y = 0; y < H; y++)
                {
                    double up = edge - y, i = up >= 0 ? Math.Exp(-up / tall * 2.1) : Math.Exp(up / 1.6); i *= rays * mask * (layer == 0 ? 0.85 : 0.5) * (light ? 0.75 : 1); if (i < 0.012) continue; var c = Mix(_a, _b, Math.Clamp(up / tall * 1.1, 0, 1)); int o = (y * W + x) * 4; i = Math.Min(1, i);
                    _px[o] = (byte)Math.Min(255, _px[o] + c.B * i); _px[o + 1] = (byte)Math.Min(255, _px[o + 1] + c.G * i); _px[o + 2] = (byte)Math.Min(255, _px[o + 2] + c.R * i); _px[o + 3] = (byte)Math.Max(Math.Max(_px[o], _px[o + 1]), Math.Max(_px[o + 2], Math.Min(255, _px[o + 3] + 255 * i)));
                }
            }
        _bmp.WritePixels(new(0, 0, W, H), _px, W * 4, 0);
    }
    protected override void OnRender(DrawingContext d)
    {
        double w = ActualWidth, h = ActualHeight; if (w < 10) return; bool light = App.Vm.Settings.LightTheme; static Color C(string s) => (Color)ColorConverter.ConvertFromString(s); var ground = ((SolidColorBrush)FindResource("Bg")).Color;
        d.DrawRectangle(new LinearGradientBrush(light ? C("#C9DADF") : C("#070C13"), light ? C("#F0EDE2") : C("#142A36"), 90), null, new(0, 0, w, h));
        if (!light) for (int i = 0; i < 90; i++) { double x = Noise(i * 13.7 + 0.5) * w * 1.2 - w * 0.1, y = Noise(i * 7.3 + 90.5) * h * 0.7; var r = 0.5 + Noise(i * 3.1) * 0.7; d.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(40 + 130 * Noise(i * 5.9)), 220, 235, 245)), null, new(x, y), r, r); }
        d.DrawImage(_bmp, new(0, 0, w, h * 0.98)); var far = light ? C("#A9BEC5") : C("#1D3B47");
        for (int k = 0; k < 3; k++)
        {
            var c = k == 2 ? ground : Mix(far, ground, k * 0.55); double baseY = h * (0.66 + k * 0.115), amp = h * (0.36 - k * 0.09); int n = 90; var g = new StreamGeometry();
            using (var x = g.Open()) { x.BeginFigure(new(0, h), true, true); for (int i = 0; i <= n; i++) { double u = (double)i / n * Math.Max(1, w / 1100), v = u * (4.2 + k * 2.3) + k * 31.7; double r = 1 - Math.Abs(2 * Noise(v) - 1); double y = baseY - amp * (0.72 * r * r + 0.2 * (1 - Math.Abs(2 * Noise(v * 2.7 + 5) - 1)) + 0.08 * Noise(v * 8)) + h * 0.13; x.LineTo(new(w * i / n, y), true, false); } x.LineTo(new(w, h), true, false); }
            g.Freeze(); d.DrawGeometry(new SolidColorBrush(c), null, g);
        }
        d.DrawRectangle(new LinearGradientBrush(ground with { A = 0 }, ground, 90), null, new(0, h * 0.86, w, h * 0.14 + 1));
    }
}

/// <summary>Navigation entry with an optional count that shows how much needs attention.</summary>
public sealed class NavItem : RadioButton
{
    private static DependencyProperty P(string n, Type t, object? v) => DependencyProperty.Register(n, t, typeof(NavItem), new(v));
    public static readonly DependencyProperty GlyphProperty = P(nameof(Glyph), typeof(string), ""), BadgeProperty = P(nameof(Badge), typeof(string), ""), BadgeSeverityProperty = P(nameof(BadgeSeverity), typeof(Severity), Severity.Disabled), CompactProperty = P(nameof(Compact), typeof(bool), false);
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); } public string Badge { get => (string)GetValue(BadgeProperty); set => SetValue(BadgeProperty, value); }
    public Severity BadgeSeverity { get => (Severity)GetValue(BadgeSeverityProperty); set => SetValue(BadgeSeverityProperty, value); } public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }
}

/// <summary>Makes a template button clear the text box around it.</summary>
public static class Clear
{
    public static readonly DependencyProperty OnProperty = DependencyProperty.RegisterAttached("On", typeof(bool), typeof(Clear), new(false, (o, _) => ((ButtonBase)o).Click += (s, _) => { if (((FrameworkElement)s).TemplatedParent is TextBox t) { t.Clear(); t.Focus(); } }));
    public static void SetOn(DependencyObject o, bool v) => o.SetValue(OnProperty, v); public static bool GetOn(DependencyObject o) => (bool)o.GetValue(OnProperty);
}

/// <summary>A figure that counts up to its new value.</summary>
public sealed class CountText : TextBlock
{
    private static readonly DependencyProperty NowProperty = DependencyProperty.Register("Now", typeof(double), typeof(CountText), new(0.0, (o, e) => ((CountText)o).Text = Math.Round((double)e.NewValue).ToString("N0")));
    public void Set(int? v) { if (v is null) { BeginAnimation(NowProperty, null); Text = "–"; return; } if (!SystemParameters.ClientAreaAnimation || Views.Dialogs.Silent) { BeginAnimation(NowProperty, null); SetValue(NowProperty, (double)v); Text = v.Value.ToString("N0"); return; } BeginAnimation(NowProperty, new DoubleAnimation(v.Value, TimeSpan.FromMilliseconds(500)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } }); Text = Math.Round((double)GetValue(NowProperty)).ToString("N0"); }
}

/// <summary>Filter chips with counts; exactly one is selected.</summary>
public sealed class ChipBar : Border
{
    private readonly WrapPanel _p = new(); private readonly string _group = Guid.NewGuid().ToString(); private int _sel; private bool _quiet; public event Action? Changed;
    public ChipBar() { CornerRadius = new(9); Child = _p; SetResourceReference(BackgroundProperty, "Raised"); HorizontalAlignment = HorizontalAlignment.Left; Height = 34; }
    public int Selected { get => _sel; set { _sel = value; if (value >= 0 && value < _p.Children.Count) ((RadioButton)_p.Children[value]).IsChecked = true; } }
    public void Set(IReadOnlyList<(string Label, int Count, Severity? Icon)> items)
    {
        _quiet = true; _p.Children.Clear();
        for (int i = 0; i < items.Count; i++)
        {
            var (l, n, s) = items[i]; var c = new StackPanel { Orientation = Orientation.Horizontal }; if (s is { } v) c.Children.Add(new TextBlock { Text = Sev.Glyph(v), Foreground = Sev.Brush(v), Style = (Style)FindResource("Icon"), FontSize = 12, Margin = new(0, 1, 6, 0) }); c.Children.Add(new TextBlock { Text = l }); var t = new TextBlock { Text = n.ToString("N0"), Margin = new(7, 0, 0, 0) }; t.SetResourceReference(TextBlock.ForegroundProperty, "Ink2"); c.Children.Add(t);
            int k = i; var r = new RadioButton { Style = (Style)FindResource("Chip"), Content = c, GroupName = _group, IsChecked = i == _sel, ToolTip = s is { } sv ? Sev.Text(sv) : null }; System.Windows.Automation.AutomationProperties.SetName(r, $"{l}, {n}"); r.Checked += (_, _) => { if (_quiet) return; _sel = k; Changed?.Invoke(); }; _p.Children.Add(r);
        }
        _quiet = false;
    }
}
