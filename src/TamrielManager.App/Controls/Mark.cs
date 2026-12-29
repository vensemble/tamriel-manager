using System.Windows;
using System.Windows.Media;

namespace TamrielManager.App.Controls;

/// <summary>The brand mark: stacked layers that form a mountain. The top layer is the one that wins.</summary>
public sealed class Mark : FrameworkElement
{
    protected override void OnRender(DrawingContext d) => Draw(d, Math.Min(ActualWidth, ActualHeight));
    private static Color C(string h) => (Color)ColorConverter.ConvertFromString(h);
    /// <param name="s">Edge length in pixels. Below 40 the drawing is simplified so it stays crisp.</param>
    public static void Draw(DrawingContext d, double s)
    {
        if (s <= 0) return; bool small = s < 40; d.PushTransform(new ScaleTransform(s / 256, s / 256)); var plate = new RectangleGeometry(new(8, 8, 240, 240), 58, 58); d.PushClip(plate);
        d.DrawRectangle(new LinearGradientBrush(C("#0B1A24"), C("#1B4650"), 90), null, new(0, 0, 256, 256));
        if (!small)
        {
            // Aurora: two soft veils behind the peak
            void Veil(string path, string a, string b, double o) { var g = Geometry.Parse(path); var br = new LinearGradientBrush(new GradientStopCollection { new(C(a) with { A = 0 }, 0), new(C(b), 1) }, new(0, 0), new(0, 1)) { Opacity = o }; d.DrawGeometry(br, null, g); }
            Veil("M0,0 L256,0 L256,92 C206,66 170,132 112,112 C66,96 34,128 0,140 Z", "#5E78D6", "#57D9BE", 0.55); Veil("M0,0 L256,0 L256,150 C224,118 196,150 160,132 C120,112 70,60 0,52 Z", "#8A7BE0", "#7FEBD0", 0.35);
        }
        // The snow cap: a blade that tapers to the slopes
        void Cap(double apex, double half, double inner, Brush b) { const double k = 0.92; var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new(128, apex), true, true); c.PolyLineTo([new(128 + half, apex + half * k), new(128, inner), new(128 - half, apex + half * k)], true, true); } g.Freeze(); d.DrawGeometry(b, null, g); }
        // Chevrons with one slope: darker towards the base
        void Layer(double apex, double half, double thick, Brush b)
        { const double k = 0.92; var g = new StreamGeometry(); using (var c = g.Open()) { c.BeginFigure(new(128, apex), true, true); c.PolyLineTo([new(128 + half, apex + half * k), new(128 + half, apex + half * k + thick), new(128, apex + thick), new(128 - half, apex + half * k + thick), new(128 - half, apex + half * k)], true, true); } g.Freeze(); d.DrawGeometry(b, null, g); }
        Brush G(string a, string b) => new LinearGradientBrush(C(a), C(b), 90); var over = 140.0;
        if (small) { Layer(152, over, 60, G("#2F8088", "#24626C")); Layer(102, over, 34, G("#6FC7BE", "#55A9A6")); Cap(38, 84, 92, G("#FFF8E6", "#E8DBBB")); }
        else { Layer(178, over, 90, G("#256670", "#17444E")); Layer(140, over, 28, G("#3F97A0", "#2B737E")); Layer(102, over, 28, G("#86D8CC", "#58ADAC")); Cap(44, 92, 92, G("#FFFBEF", "#E3D3AC")); }
        d.Pop(); if (!small) d.DrawGeometry(null, new Pen(new LinearGradientBrush(Color.FromArgb(70, 255, 255, 255), Color.FromArgb(12, 255, 255, 255), 90), 3), new RectangleGeometry(new(9.5, 9.5, 237, 237), 57, 57)); d.Pop();
    }
}
