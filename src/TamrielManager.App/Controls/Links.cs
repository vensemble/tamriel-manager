using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace TamrielManager.App.Controls;

/// <summary>Web addresses the app can open, and the attached property that turns a button into a link to one.</summary>
public static class Links
{
    public const string Author = "https://github.com/vensemble/";

    public static readonly DependencyProperty UrlProperty = DependencyProperty.RegisterAttached("Url", typeof(string), typeof(Links), new(null, (o, e) =>
    {
        if (o is not Button b || e.OldValue is not null) return;
        b.ToolTip ??= e.NewValue; b.Click += (s, _) => Open(GetUrl((Button)s));
    }));
    public static string GetUrl(DependencyObject o) => (string)o.GetValue(UrlProperty); public static void SetUrl(DependencyObject o, string v) => o.SetValue(UrlProperty, v);

    public static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { Log.Warn($"No browser could open {url}: {e.Message}"); Views.Dialogs.Info("The link could not be opened", url); }
    }
}
