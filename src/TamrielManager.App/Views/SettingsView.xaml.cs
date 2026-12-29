using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TamrielManager.Core.Detection;
using TamrielManager.Core.Loot;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.App.Views;

public partial class SettingsView : PageBase, IDemo
{
    public IReadOnlyList<string> DemoStates => ["Top", "About"]; public Task ShowDemo(string n) { if (n == "About") About.BringIntoView(); return Task.CompletedTask; }
    private bool _loading;
    public SettingsView()
    {
        InitializeComponent(); VersionText.Text = $"Version {typeof(App).Assembly.GetName().Version!.ToString(3)}"; foreach (var r in new[] { KStand, KMo2, KVx }) r.Checked += (_, _) => Panels(); static string? Dir(string t) { var d = new OpenFolderDialog { Title = t }; return d.ShowDialog() == true ? d.FolderName : null; } static string? Fil(string f) { var d = new OpenFileDialog { Filter = f }; return d.ShowDialog() == true ? d.FileName : null; }
        GameB.Click += (_, _) => { if (Dir("Skyrim Special Edition folder") is { } p) Game.Text = p; }; ModsB.Click += (_, _) => { if (Dir("Mod storage folder") is { } p) ModsP.Text = p; }; VxB.Click += (_, _) => { if (Dir("Vortex staging folder") is { } p) Vx.Text = p; }; Mo2B.Click += (_, _) => { if (Fil("ModOrganizer.ini|ModOrganizer.ini") is { } p) Mo2.Text = p; }; LootB.Click += (_, _) => { if (Fil("LOOT|LOOT.exe") is { } p) { Loot.Text = p; Vm.Settings.LootExe = p; Vm.SaveSettings(); LootInfo(); } }; Loot.LostFocus += (_, _) => { Vm.Settings.LootExe = N(Loot.Text); Vm.SaveSettings(); LootInfo(); };
        ApplyB.Click += async (_, _) => await Open(); LogB.Click += (_, _) => OpenFolder(Vm.Paths.Logs); Light.Click += (_, _) => App.Current.SetTheme(Light.IsChecked == true);
        foreach (var c in new[] { Auto, Recs, Watch }) c.Click += (_, _) => { Vm.Settings.AutoAnalyze = Auto.IsChecked == true; Vm.Settings.AnalyzeRecords = Recs.IsChecked == true; Vm.Settings.WatchFolders = Watch.IsChecked == true; Vm.SaveSettings(); };
        foreach (var (s, t) in new[] {
            (Severity.Ok, "Plugins (ESP, ESM, ESL, ESPFE): headers, dependencies, load order, and field-level record comparison"), (Severity.Ok, "BSA archives: browsing, preview, extraction and conflict detection without unpacking"), (Severity.Ok, "Previews: DDS textures, NIF meshes with textures, scripts (structure), text, string tables, images, WAV"), (Severity.Ok, "Installing zip, 7z and rar mods, including FOMOD installers; deployment with undo and recovery"), (Severity.Ok, "Mod Organizer 2: mods, priorities, profiles, plugins and overwrite folder"),
            (Severity.Info, "LOOT: rules and messages come from its masterlist. The final order can differ slightly from the LOOT application, which also compares record overlaps"), (Severity.Info, "Vortex: analysis only. Vortex keeps its rules in a private database, so changes must be made in Vortex"), (Severity.Info, "BA2 archives: reading depends on the Fallout 4 format. Skyrim itself does not use them"),
            (Severity.Disabled, "In development: script decompilation, animation (HKX) preview, xWMA and FUZ playback, BSA packing"), (Severity.Disabled, "In development: creating merged or bashed patches. Use Wrye Bash or SSEEdit for this today") }) { var l = SevLine(s, t); l.ToolTip = s switch { Severity.Ok => "Supported", Severity.Info => "Supported with limits", _ => "Not available yet" }; Support.Children.Add(l); }
    }
    private static string? N(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    private void Panels() { PStand.Visibility = KStand.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; PMo2.Visibility = KMo2.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; PVx.Visibility = KVx.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
    private void LootInfo() { var m = Vm.Session?.Masterlist; LootText.Text = (Masterlist.FindLoot(Vm.Settings.LootExe) is { } e ? $"LOOT found: {e}" : "The LOOT application was not found.") + "\n" + (m is null ? "No masterlist yet. Download it to get community load order rules and warnings." : $"Masterlist: {m.PluginCount:N0} plugin entries, updated {m.Updated:yyyy-MM-dd}, from {m.Source}"); }
    protected override async void Refresh()
    {
        if (_loading) return; _loading = true; var s = Vm.Settings; (s.Workspace switch { WorkspaceKind.ModOrganizer2 => KMo2, WorkspaceKind.Vortex => KVx, _ => KStand }).IsChecked = true; Panels(); Light.IsChecked = s.LightTheme; Auto.IsChecked = s.AutoAnalyze; Recs.IsChecked = s.AnalyzeRecords; Watch.IsChecked = s.WatchFolders; Loot.Text = s.LootExe ?? ""; Vx.Text = s.VortexStaging ?? ""; LootInfo(); LogT.Text = string.Join("\n", Log.Recent); LogT.ScrollToEnd();
        var (games, inst) = await Task.Run(() => (GameDetector.DetectAll(), ModOrganizerWorkspace.FindInstances().ToList())); Game.ItemsSource = games.Select(g => g.RootPath).ToList(); Mo2.ItemsSource = inst; Game.Text = Vm.Session?.Game.RootPath ?? s.GamePath ?? games.FirstOrDefault()?.RootPath ?? ""; Mo2.Text = s.Mo2Ini ?? inst.FirstOrDefault() ?? ""; var g0 = Vm.Session?.Game ?? games.FirstOrDefault(); ModsP.Text = s.ModsPath ?? (g0 is null ? "" : StandaloneWorkspace.SuggestModsPath(g0)); _loading = false;
    }
    private async Task Open()
    {
        var s = Vm.Settings; var game = N(Game.Text); if (game is not null && GameDetector.Inspect(game) is null) { Dialogs.Info("This is not a Skyrim Special Edition folder", "Choose the folder that contains SkyrimSE.exe and the Data folder."); return; } var mods = N(ModsP.Text);
        if (KStand.IsChecked == true) { if (mods is null) { Dialogs.Info("Choose a mod storage folder", "Installed mods are kept there."); return; } if (game is not null && (mods + "\\").StartsWith(Path.Combine(game, "Data") + "\\", StringComparison.OrdinalIgnoreCase)) { Dialogs.Info("Choose another folder", "Mods cannot be stored inside the game's Data folder."); return; } if (Vm.Session?.Workspace is StandaloneWorkspace w && w.Deployer.Manifest.Files.Count > 0 && !mods.Equals(w.ModsPath, StringComparison.OrdinalIgnoreCase)) { Dialogs.Info("Mods are still deployed", "Disable all mods and deploy once before you change the storage folder."); return; } }
        s.Workspace = KMo2.IsChecked == true ? WorkspaceKind.ModOrganizer2 : KVx.IsChecked == true ? WorkspaceKind.Vortex : WorkspaceKind.Standalone; s.GamePath = game; s.ModsPath = mods; if (s.Mo2Ini != N(Mo2.Text)) s.Mo2Profile = null; s.Mo2Ini = N(Mo2.Text); s.VortexStaging = N(Vx.Text); Vm.SaveSettings(); await Vm.OpenAsync(); if (Vm.Session is not null) Vm.Page = ViewModels.Page.Dashboard;
    }
}
