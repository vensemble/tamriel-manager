using System.Windows;
using TamrielManager.App.ViewModels;
using TamrielManager.App.Views;
using TamrielManager.Core.Preview;

namespace TamrielManager.App;

public partial class App : Application
{
    public static new App Current => (App)Application.Current; public static MainViewModel Vm { get; private set; } = null!;
    private static Mutex? _single;

    protected override async void OnStartup(StartupEventArgs e)
    {
        // Isolated mesh parser: runs without UI and exits.
        if (e.Args is [NifPreview.WorkerSwitch, var i, var o]) { Environment.Exit(NifPreview.RunWorker(i, o)); return; }
        base.OnStartup(e);
        DispatcherUnhandledException += (_, x) => { Log.Error("Unhandled UI error", x.Exception); x.Handled = true; Dialogs.Error("Something went wrong", x.Exception.Message); };
        AppDomain.CurrentDomain.UnhandledException += (_, x) => Log.Error("Fatal error", x.ExceptionObject as Exception); TaskScheduler.UnobservedTaskException += (_, x) => { Log.Error("Background error", x.Exception); x.SetObserved(); };
        var shots = Array.IndexOf(e.Args, "--screenshots") is >= 0 and var k ? e.Args[k + 1] : null;
        _single = new Mutex(true, "TamrielManager-" + (Environment.GetEnvironmentVariable("TM_HOME") ?? "").GetHashCode(StringComparison.OrdinalIgnoreCase), out var first);
        if (!first && shots is null) { MessageBox.Show("Tamriel Manager is already running.", "Tamriel Manager"); Shutdown(); return; }
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag)));
        Vm = new MainViewModel(); ApplyTheme(Vm.Settings.LightTheme); var w = new MainWindow(); MainWindow = w;
        if (shots is not null) { Dialogs.Silent = true; if (Array.IndexOf(e.Args, "--installer") is >= 0 and var z) { await Screenshots.Installer(e.Args[z + 1], shots); Shutdown(); return; } await Screenshots.Run(w, shots, Array.IndexOf(e.Args, "--pages") is >= 0 and var q ? e.Args[q + 1].Split(',') : null); Shutdown(); return; }
        w.Show(); await Vm.OpenAsync();
    }
    public void SetTheme(bool light) { Vm.Settings.LightTheme = light; Vm.SaveSettings(); ApplyTheme(light); (MainWindow as MainWindow)?.ReloadViews(); }
    public void ApplyTheme(bool light)
    { ThemeMode = light ? ThemeMode.Light : ThemeMode.Dark; var m = Resources.MergedDictionaries; var i = m.ToList().FindIndex(d => d.Source?.OriginalString is { } s && (s.EndsWith("Themes/Dark.xaml") || s.EndsWith("Themes/Light.xaml"))); m[i] = new ResourceDictionary { Source = new Uri($"Themes/{(light ? "Light" : "Dark")}.xaml", UriKind.Relative) }; }
}
