using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TamrielManager.App.ViewModels;

namespace TamrielManager.App.Views;

/// <summary>Developer aid: <c>--screenshots folder [--pages Mods,Files]</c> renders every page of the current setup off-screen to PNG files.</summary>
internal static class Screenshots
{
    public static async Task Run(MainWindow w, string dir, string[]? pages)
    {
        Directory.CreateDirectory(dir); w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = -20000; w.Top = 0; w.Width = 1480; w.Height = 940; w.ShowActivated = false; w.ShowInTaskbar = false; w.Show(); await App.Vm.OpenAsync();
        foreach (var p in Enum.GetValues<Page>().Where(p => pages is null || pages.Contains(p.ToString()))) { App.Vm.Page = p; await Task.Delay(250); if (w.CurrentView is IDemo d) foreach (var name in d.DemoStates) { await d.ShowDemo(name); await Task.Delay(200); Save(w, Path.Combine(dir, $"{p}-{name}.png")); } else Save(w, Path.Combine(dir, $"{p}.png")); }
        if (pages is null || pages.Contains("Palette")) await Palette(w, dir, "house");
    }
    /// <summary>Renders the command palette with a query.</summary>
    public static async Task Palette(MainWindow w, string dir, string query) { App.Vm.Page = Page.Dashboard; w.OpenPalette(query); await Task.Delay(300); Save(w, Path.Combine(dir, "Palette.png")); w.ClosePalette(); }
    /// <summary>Renders the installer dialog's first page for an archive, without installing anything.</summary>
    public static async Task Installer(string archive, string dir)
    {
        Directory.CreateDirectory(dir); Directory.CreateDirectory(App.Vm.Paths.Temp); using var pkg = Core.Install.ModInstaller.Stage(archive, App.Vm.Paths.Temp); var f = pkg.FomodConfig is null ? null : new Core.Install.FomodInstaller(pkg.FomodConfig, _ => "Missing", new(1, 6, 1170, 0));
        var d = new InstallDialog(pkg, f, dir) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, ShowActivated = false, ShowInTaskbar = false }; d.Show(); await Task.Delay(400); Save(d, Path.Combine(dir, "Install-1.png")); if (f is not null) { d.Advance(); await Task.Delay(400); Save(d, Path.Combine(dir, "Install-2.png")); } d.Close();
    }
    private static void Save(Window w, string file)
    { w.UpdateLayout(); var e = (FrameworkElement)w.Content; var b = new RenderTargetBitmap((int)(e.ActualWidth * 1.5), (int)(e.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32); b.Render(e); var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(b)); using var f = File.Create(file); enc.Save(f); }
}
internal interface IDemo { IReadOnlyList<string> DemoStates { get; } Task ShowDemo(string name); }
