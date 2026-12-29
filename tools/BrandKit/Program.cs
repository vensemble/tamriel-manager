using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TamrielManager.App.Controls;

// Renders the brand mark to app.ico (all Windows sizes) and logo.png. Usage: BrandKit <app.ico> <logo.png>
internal static class Program
{
    [STAThread] private static void Main(string[] a)
    {
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]; var png = sizes.Select(Png).ToList(); using var w = new BinaryWriter(File.Create(a[0]));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length); int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++) { w.Write((byte)sizes[i]); w.Write((byte)sizes[i]); w.Write((short)0); w.Write((short)1); w.Write((short)32); w.Write(png[i].Length); w.Write(offset); offset += png[i].Length; } // 256 is stored as 0
        foreach (var p in png) w.Write(p); File.WriteAllBytes(a[1], Png(512));
    }
    private static byte[] Png(int size)
    {
        var v = new DrawingVisual(); using (var d = v.RenderOpen()) Mark.Draw(d, size); var b = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); b.Render(v); var e = new PngBitmapEncoder(); e.Frames.Add(BitmapFrame.Create(b)); using var m = new MemoryStream(); e.Save(m); return m.ToArray();
    }
}
