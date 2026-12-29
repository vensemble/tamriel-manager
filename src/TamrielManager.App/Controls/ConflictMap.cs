using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.App.Controls;

public sealed record MapEdge(ModEntry Winner, ModEntry Loser, int Files, int Records, Severity Severity) { public int Total => Files + Records; }

/// <summary>Mods on a circle, linked when one overrides another. Line width = number of overlaps, colour = worst severity.</summary>
public sealed class ConflictMap : FrameworkElement
{
    public const int MaxNodes = 40; private List<ModEntry> _nodes = []; private List<MapEdge> _edges = []; private readonly Dictionary<string, Point> _pos = []; private readonly Dictionary<string, Severity> _worst = []; private object? _hover; private readonly ToolTip _tip = new();
    public int Hidden { get; private set; } public event Action<MapEdge>? EdgeSelected; public event Action<ModEntry>? NodeSelected; public object? Selected { get; set; } public bool IsEmpty => _edges.Count == 0;
    public ConflictMap() { ToolTip = _tip; ToolTipService.SetInitialShowDelay(this, 100); ClipToBounds = true; }

    public static List<MapEdge> Edges(Analysis a)
    {
        var d = new Dictionary<(string, string), (ModEntry W, ModEntry L, int F, int R, Severity S)>();
        void Add(ModEntry w, ModEntry l, int f, int r, Severity s) { if (w.Id == l.Id || w.Kind == ModKind.Game || l.Kind == ModKind.Game) return; var k = (w.Id, l.Id); var o = d.GetValueOrDefault(k, (w, l, 0, 0, Severity.Disabled)); d[k] = (w, l, o.Item3 + f, o.Item4 + r, s > o.Item5 ? s : o.Item5); }
        foreach (var c in a.Files.Conflicts.Where(c => c.MultiMod && c.Kind != FileConflictKind.Identical)) foreach (var l in c.Losers.Select(l => l.Mod).DistinctBy(m => m.Id)) Add(c.Winner.Mod, l, 1, 0, c.Severity);
        foreach (var c in a.Records.Conflicts.Where(c => c.Lost.Count > 0)) foreach (var g in c.Lost.GroupBy(l => l.Loser.Owner.Id)) Add(c.Winner.Owner, g.First().Loser.Owner, 0, 1, g.All(x => x.Acknowledged) ? Severity.Info : c.Severity);
        return d.Values.Select(v => new MapEdge(v.W, v.L, v.F, v.R, v.S)).ToList();
    }
    public void Set(Analysis? a)
    {
        var e = a is null ? [] : Edges(a); var weight = new Dictionary<string, (ModEntry M, int N)>(); foreach (var x in e) foreach (var m in new[] { x.Winner, x.Loser }) weight[m.Id] = (m, weight.GetValueOrDefault(m.Id).N + x.Total);
        _nodes = weight.Values.OrderByDescending(v => v.N).Take(MaxNodes).Select(v => v.M).OrderBy(m => m.Priority).ToList(); Hidden = weight.Count - _nodes.Count; _worst.Clear(); foreach (var x in e) foreach (var m in new[] { x.Winner, x.Loser }) if (x.Severity > _worst.GetValueOrDefault(m.Id)) _worst[m.Id] = x.Severity; // includes overlaps with hidden mods
        var ids = _nodes.Select(n => n.Id).ToHashSet(); _edges = e.Where(x => ids.Contains(x.Winner.Id) && ids.Contains(x.Loser.Id)).OrderBy(x => x.Severity).ToList(); Selected = null; InvalidateVisual();
    }
    private Point Center => new(ActualWidth / 2, ActualHeight / 2);
    private Point[] Curve(MapEdge e) { var a = _pos[e.Winner.Id]; var b = _pos[e.Loser.Id]; var c = Center; var k = new Point((a.X + b.X) / 2 * 0.45 + c.X * 0.55, (a.Y + b.Y) / 2 * 0.45 + c.Y * 0.55); return [a, k, b]; }
    protected override void OnRender(DrawingContext d)
    {
        d.DrawRectangle(Brushes.Transparent, null, new(RenderSize)); if (_nodes.Count == 0 || ActualWidth < 100) return; _pos.Clear(); double rx = Math.Max(40, ActualWidth / 2 - 190), ry = Math.Max(40, ActualHeight / 2 - 40);
        for (int i = 0; i < _nodes.Count; i++) { var t = -Math.PI / 2 + 2 * Math.PI * i / _nodes.Count; _pos[_nodes[i].Id] = new(Center.X + rx * Math.Cos(t), Center.Y + ry * Math.Sin(t)); }
        var focus = _hover ?? Selected; bool Lit(MapEdge e) => focus is null || ReferenceEquals(focus, e) || focus is ModEntry m && (e.Winner == m || e.Loser == m);
        foreach (var e in _edges.OrderBy(Lit))
        {
            var p = Curve(e); var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(p[0], false, false); c.QuadraticBezierTo(p[1], p[2], true, true); } g.Freeze();
            d.PushOpacity(Lit(e) ? 0.9 : 0.12); d.DrawGeometry(null, new Pen(Sev.Brush(e.Severity), Math.Clamp(1.5 + Math.Log2(e.Total), 1.5, 8)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, g); d.Pop();
        }
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip; var ink = (Brush)FindResource("Ink"); var surf = (Brush)FindResource("Surface"); var face = new Typeface((FontFamily)FindResource("UiFont"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var taken = new List<Rect>(); // labels that would overlap an earlier one are left to the tooltip
        foreach (var n in _nodes.OrderBy(n => focus == n ? 0 : 1))
        {
            var p = _pos[n.Id]; var worst = _worst.GetValueOrDefault(n.Id, Severity.Ok); bool lit = focus is null || focus == n || _edges.Any(e => Lit(e) && (e.Winner == n || e.Loser == n));
            d.PushOpacity(lit ? 1 : 0.3); d.DrawEllipse(Sev.Brush(worst), new Pen(surf, 2), p, 7, 7); var ft = new FormattedText(n.Name, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, 12.5, ink, dpi) { MaxTextWidth = 170, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            var cos = (p.X - Center.X) / rx; double x = cos > 0.15 ? p.X + 12 : cos < -0.15 ? p.X - 12 - ft.Width : p.X - ft.Width / 2, y = Math.Abs(cos) <= 0.15 ? (p.Y < Center.Y ? p.Y - 12 - ft.Height : p.Y + 12) : p.Y - ft.Height / 2; var box = new Rect(x - 2, y + 2, ft.Width + 4, Math.Max(1, ft.Height - 4)); if (!taken.Any(box.IntersectsWith)) { taken.Add(box); d.DrawText(ft, new(x, y)); } d.Pop();
        }
    }
    private object? Hit(Point m)
    {
        foreach (var n in _nodes) if (_pos.TryGetValue(n.Id, out var p) && (p - m).Length < 14) return n; MapEdge? best = null; double bd = 7;
        foreach (var e in _edges) { if (!_pos.ContainsKey(e.Winner.Id)) continue; var c = Curve(e); for (int i = 0; i <= 40; i++) { double t = i / 40.0, u = 1 - t; var q = new Point(u * u * c[0].X + 2 * u * t * c[1].X + t * t * c[2].X, u * u * c[0].Y + 2 * u * t * c[1].Y + t * t * c[2].Y); var l = (q - m).Length; if (l < bd) { bd = l; best = e; } } }
        return best;
    }
    public static string Num(int n, string one) => $"{n:N0} {one}{(n == 1 ? "" : "s")}";
    public static string Describe(MapEdge e) => $"{e.Winner.Name} overrides {e.Loser.Name}: {Num(e.Files, "file")}, {Num(e.Records, "record")}";
    protected override void OnMouseMove(MouseEventArgs e) { var h = Hit(e.GetPosition(this)); if (h == _hover) return; _hover = h; Cursor = h is null ? Cursors.Arrow : Cursors.Hand; _tip.Content = h switch { ModEntry m => $"{m.Name}: overrides {_edges.Count(x => x.Winner == m)} mods, overridden by {_edges.Count(x => x.Loser == m)}", MapEdge x => Describe(x), _ => "Hover a mod or line for details" }; InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _hover = null; InvalidateVisual(); }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { Selected = Hit(e.GetPosition(this)); InvalidateVisual(); if (Selected is MapEdge x) EdgeSelected?.Invoke(x); else if (Selected is ModEntry m) NodeSelected?.Invoke(m); }
}
