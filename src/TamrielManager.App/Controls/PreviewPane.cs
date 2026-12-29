using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Preview;

namespace TamrielManager.App.Controls;

/// <summary>Shows any game file: textures, meshes, scripts, text, string tables, audio headers, or a hex dump.</summary>
public sealed class PreviewPane : Border
{
    private int _version; private readonly TextBlock _title = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = FontWeights.SemiBold, FontSize = 13 }, _info = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 8) }; private readonly ContentControl _host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    public PreviewPane()
    {
        CornerRadius = new(8); Padding = new(12); SetResourceReference(BackgroundProperty, "Surface"); _title.SetResourceReference(TextBlock.ForegroundProperty, "Ink"); _info.SetResourceReference(TextBlock.ForegroundProperty, "Ink2");
        var d = new DockPanel(); DockPanel.SetDock(_title, Dock.Top); DockPanel.SetDock(_info, Dock.Top); d.Children.Add(_title); d.Children.Add(_info); d.Children.Add(_host); Child = d; Clear();
    }
    public void Clear(string message = "Select a file to preview it.") { _version++; _title.Text = ""; _info.Text = message; _host.Content = null; }

    public async Task ShowAsync(FileProvider? f)
    {
        if (f is null) { Clear(); return; } int v = ++_version; _title.Text = Path.GetFileName(f.Path); _title.ToolTip = f.Path; _info.Text = "Loading…"; _host.Content = null; var s = App.Vm.Session!; var ext = Path.GetExtension(f.Path).ToLowerInvariant(); string where = $"{f.Source.Label} · {f.Size:N0} bytes";
        try
        {
            if (f.Size > 400L << 20) { _info.Text = where + "\nThis file is too large to preview."; return; } if (ext is ".bsa" or ".ba2") { _info.Text = where + "\nOpen this archive in the Archive Browser."; return; }
            var data = await Task.Run(() => s.FileEngine.Read(f)); if (v != _version) return;
            switch (ext)
            {
                case ".dds": { var img = await Task.Run(() => DdsPreview.Decode(data)); if (v != _version) return; _info.Text = $"{where}\n{img.Width} × {img.Height}, {img.Format}, {img.MipCount} mip levels"; _host.Content = ImageView(img); break; }
                case ".png" or ".jpg" or ".bmp" or ".gif" or ".tif": { var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = new MemoryStream(data); b.EndInit(); _info.Text = $"{where}\n{b.PixelWidth} × {b.PixelHeight}"; _host.Content = new Image { Source = b, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }; break; }
                case ".nif" or ".bto" or ".btr": { var m = await NifPreview.LoadAsync(data, App.Vm.Paths.Temp); if (v != _version) return; _info.Text = $"{where}\n{m.Info}"; var view = new MeshView(m); _host.Content = view; await view.LoadTexturesAsync(f); break; }
                case ".pex": _info.Text = where + "\nStructure of the compiled script. Bytecode is not decompiled."; Text(await Task.Run(() => PexReader.Describe(data))); break;
                case ".strings" or ".dlstrings" or ".ilstrings": { var l = await Task.Run(() => TextPreview.Strings(data, ext).ToList()); if (v != _version) return; _info.Text = $"{where}\n{l.Count:N0} strings"; Text(string.Join("\n", l.Take(5000).Select(x => $"{x.Id:X8}  {x.Text.ReplaceLineEndings(" ")}"))); break; }
                case ".wav" or ".xwm" when data.Length > 44: { _info.Text = $"{where}\n{(ext == ".wav" ? "WAV" : "xWMA")} audio, {BitConverter.ToUInt16(data, 22)} channel(s), {BitConverter.ToInt32(data, 24):N0} Hz"; if (ext == ".wav") { var b = new Button { Content = "Play", HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top }; System.Media.SoundPlayer? p = null; b.Click += (_, _) => { if (p is null) { try { p = new(new MemoryStream(data)); p.Play(); b.Content = "Stop"; } catch (InvalidOperationException e) { _info.Text = e.Message; } } else { p.Stop(); p = null; b.Content = "Play"; } }; b.Unloaded += (_, _) => p?.Stop(); _host.Content = b; } else Text(TextPreview.Hex(data)); break; }
                default: if (TextPreview.IsText(f.Path)) { _info.Text = where; Text(await Task.Run(() => TextPreview.Decode(data))); } else { _info.Text = where + "\nNo visual preview for this format. First bytes:"; Text(TextPreview.Hex(data)); } break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn($"Preview of {f.Path}: {e.GetBaseException().Message}"); if (v == _version) { _info.Text = $"{where}\nPreview failed: {e.GetBaseException().Message}"; _host.Content = null; } }
    }
    private void Text(string t) { var b = new TextBox { Text = t, IsReadOnly = true, AcceptsReturn = true, FontFamily = (FontFamily)FindResource("MonoFont"), FontSize = 12, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, BorderThickness = new(0), VerticalContentAlignment = VerticalAlignment.Top }; b.SetResourceReference(Control.BackgroundProperty, "Bg"); _host.Content = b; }
    public static BitmapSource Bitmap(ImagePreview i, bool alpha) { var b = BitmapSource.Create(i.Width, i.Height, 96, 96, alpha ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, i.Bgra, i.Width * 4); b.Freeze(); return b; }
    private static UIElement ImageView(ImagePreview i)
    {
        var im = new Image { Source = Bitmap(i, false), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly }; RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality); var c = new CheckBox { Content = "Show transparency", Margin = new(0, 8, 0, 0) }; c.Click += (_, _) => im.Source = Bitmap(i, c.IsChecked == true);
        var d = new DockPanel(); DockPanel.SetDock(c, Dock.Bottom); d.Children.Add(c); d.Children.Add(im); return d;
    }
}

/// <summary>Orbit viewer for mesh geometry. Drag to rotate, wheel to zoom, right-drag to pan.</summary>
public sealed class MeshView : Border
{
    private readonly PerspectiveCamera _cam = new() { FieldOfView = 40, UpDirection = new(0, 0, 1) }; private readonly List<(GeometryModel3D G, MeshShape S)> _parts = []; private double _yaw = 0.7, _pitch = 0.35, _dist; private Point3D _target; private Point _last;
    public MeshView(MeshPreview m)
    {
        SetResourceReference(BackgroundProperty, "Viewport"); CornerRadius = new(6); ClipToBounds = true; ToolTip = "Drag to rotate, wheel to zoom, right-drag to pan"; var group = new Model3DGroup(); group.Children.Add(new AmbientLight(Color.FromRgb(90, 90, 95))); group.Children.Add(new DirectionalLight(Color.FromRgb(200, 196, 188), new(-1, -1, -1.2))); group.Children.Add(new DirectionalLight(Color.FromRgb(70, 76, 88), new(1, 1, 0.4))); var box = Rect3D.Empty;
        foreach (var s in m.Shapes.OrderBy(x => x.Transparent))
        {
            var g = new MeshGeometry3D { Positions = new(s.Positions.Length / 3), TriangleIndices = new(s.Triangles) }; for (int i = 0; i < s.Positions.Length; i += 3) g.Positions.Add(new(s.Positions[i], s.Positions[i + 1], s.Positions[i + 2])); if (s.Uvs.Length > 0) { var p = new PointCollection(s.Uvs.Length / 2); for (int i = 0; i < s.Uvs.Length; i += 2) p.Add(new(s.Uvs[i], s.Uvs[i + 1])); g.TextureCoordinates = p; }
            g.Freeze(); var mat = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(178, 176, 170))); var gm = new GeometryModel3D(g, mat) { BackMaterial = mat }; group.Children.Add(gm); _parts.Add((gm, s)); box.Union(g.Bounds);
        }
        if (box.IsEmpty) { Child = new TextBlock { Text = "This file contains no visible geometry.", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; return; }
        _target = new(box.X + box.SizeX / 2, box.Y + box.SizeY / 2, box.Z + box.SizeZ / 2); _dist = Math.Max(1, new Vector3D(box.SizeX, box.SizeY, box.SizeZ).Length) * 1.5; var v = new Viewport3D { Camera = _cam }; v.Children.Add(new ModelVisual3D { Content = group }); Child = v; Place();
        MouseDown += (_, e) => { _last = e.GetPosition(this); CaptureMouse(); }; MouseUp += (_, _) => ReleaseMouseCapture(); MouseWheel += (_, e) => { _dist *= e.Delta > 0 ? 0.88 : 1.14; Place(); e.Handled = true; };
        MouseMove += (_, e) => { if (!IsMouseCaptured) return; var p = e.GetPosition(this); var d = p - _last; _last = p; if (e.RightButton == MouseButtonState.Pressed) { var f = _cam.LookDirection; f.Normalize(); var r = Vector3D.CrossProduct(f, new(0, 0, 1)); r.Normalize(); var u = Vector3D.CrossProduct(r, f); _target += (-r * d.X + u * d.Y) * _dist * 0.0018; } else { _yaw -= d.X * 0.01; _pitch = Math.Clamp(_pitch + d.Y * 0.01, -1.5, 1.5); } Place(); };
    }
    private void Place() { var o = new Vector3D(Math.Cos(_pitch) * Math.Sin(_yaw), -Math.Cos(_pitch) * Math.Cos(_yaw), Math.Sin(_pitch)) * _dist; _cam.Position = _target + o; _cam.LookDirection = -o; _cam.NearPlaneDistance = _dist * 0.01; _cam.FarPlaneDistance = _dist * 20; }
    /// <summary>Uses the diffuse texture the game would load, preferring the mod the mesh came from.</summary>
    public async Task LoadTexturesAsync(FileProvider mesh)
    {
        foreach (var t in _parts.Where(p => p.S.Texture.Length > 0 && p.S.Uvs.Length > 0).GroupBy(p => p.S.Texture, StringComparer.OrdinalIgnoreCase))
            try
            {
                var path = t.Key.Replace('/', '\\').TrimStart('\\'); if (path.StartsWith("data\\", StringComparison.OrdinalIgnoreCase)) path = path[5..]; if (!path.StartsWith("textures\\", StringComparison.OrdinalIgnoreCase)) path = "textures\\" + path;
                var img = await Task.Run(() => App.Vm.FindFile(path, mesh.Mod) is { } f ? DdsPreview.Decode(App.Vm.Session!.FileEngine.Read(f)) : null); if (img is null) continue; var br = new ImageBrush(PreviewPane.Bitmap(img, t.All(x => x.S.Transparent))) { ViewportUnits = BrushMappingMode.Absolute, TileMode = TileMode.Tile }; br.Freeze(); foreach (var (g, _) in t) g.Material = g.BackMaterial = new DiffuseMaterial(br);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { Log.Warn($"Texture {t.Key}: {e.GetBaseException().Message}"); }
    }
}
