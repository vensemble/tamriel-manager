using System.Diagnostics;
using TamrielManager.App.ViewModels;
using TamrielManager.App.Views;
using TamrielManager.Core.Install;
using TamrielManager.Core.Model;
using TamrielManager.Core.Workspaces;
using Mutagen.Bethesda;

namespace TamrielManager.Tests;

/// <summary>Drives the same commands the buttons call. The session is injected, so nothing outside the sandbox is read or written.</summary>
[Collection("viewmodel")]
public class ViewModelTests
{
    private readonly Sandbox _b = new(); private readonly List<string> _asked = [];
    private async Task<MainViewModel> Vm(bool yes = true)
    {
        Environment.SetEnvironmentVariable("TM_HOME", Path.Combine(_b.Root, "home")); var vm = new MainViewModel(); Assert.StartsWith(_b.Root, vm.Paths.Settings);
        Dialogs.Silent = true; Dialogs.Answer = t => { _asked.Add(t); return yes; }; vm.Settings.WatchFolders = false; vm.Recycle = p => { Assert.StartsWith(_b.Root, p); Directory.Delete(p, true); }; vm.Session = _b.Open(); await vm.RefreshAsync(); return vm;
    }
    private static ModEntry M(MainViewModel vm, string n) => vm.Mods.First(m => m.Name == n).Mod;
    private static async Task Until(Func<bool> f) { for (int i = 0; i < 100 && !f(); i++) await Task.Delay(20); Assert.True(f()); }

    [Fact] public async Task Enable_deploy_reorder_and_uninstall()
    {
        _b.Mod("A", @"textures\a.dds", "A").Mod("B", @"textures\a.dds", "B"); var vm = await Vm(); await vm.SetEnabledAsync([M(vm, "A"), M(vm, "B")], true); await Until(() => vm.DeployPending); Assert.False(_b.Has(@"textures\a.dds"));
        Assert.Equal(1, vm.AnalysisResult!.FileConflictCount); var top = vm.Mods.OrderBy(m => m.Priority).Last().Name; await vm.DeployAsync(); Assert.Equal(top, _b.Read(@"textures\a.dds")); await Until(() => !vm.DeployPending);
        await vm.MoveModsAsync([M(vm, top)], 0); Assert.Equal(0, M(vm, top).Priority); await vm.DeployAsync(); Assert.NotEqual(top, _b.Read(@"textures\a.dds"));
        var winner = vm.Mods.OrderBy(m => m.Priority).Last().Name; await vm.UninstallAsync([M(vm, winner)]); Assert.False(Directory.Exists(Path.Combine(_b.ModsPath, winner))); Assert.Equal(top, _b.Read(@"textures\a.dds")); Assert.DoesNotContain(vm.Mods, m => m.Name == winner);
    }
    [Fact] public async Task Declining_a_confirmation_changes_nothing()
    {
        _b.Mod("A", @"textures\a.dds", "A"); var vm = await Vm(false); await vm.SetEnabledAsync([M(vm, "A")], true); await vm.DeployAsync(); Assert.False(_b.Has(@"textures\a.dds")); await vm.UninstallAsync([M(vm, "A")]); Assert.True(Directory.Exists(Path.Combine(_b.ModsPath, "A"))); Assert.Equal(2, _asked.Count);
    }
    [Fact] public async Task Plugin_activation_brings_masters_and_order_is_checked()
    {
        var bp = TestKit.Plugin("Base.esp"); var kw = bp.Keywords.AddNew("K"); bp.Save(Path.Combine(_b.ModsPath, "P"), "Skyrim.esm"); var c = TestKit.Plugin("Child.esp"); c.FormLists.AddNew("L").Items.Add(kw.ToLink<Mutagen.Bethesda.Skyrim.ISkyrimMajorRecordGetter>()); c.Save(Path.Combine(_b.ModsPath, "P"), "Skyrim.esm", "Base.esp"); var vm = await Vm(); await vm.SetEnabledAsync([M(vm, "P")], true);
        Core.Plugins.PluginEntry P(string n) => vm.Plugins.First(p => p.Name == n).P; Assert.Contains("Base.esp", P("Child.esp").Masters); await vm.SetActiveAsync([P("Child.esp")], true); Assert.True(P("Base.esp").Active && P("Child.esp").Active);
        await vm.MovePluginsAsync([P("Child.esp")], 1); Assert.True(P("Child.esp").LoadIndex > P("Base.esp").LoadIndex); var txt = File.ReadAllText(Path.Combine(_b.Root, "local", "plugins.txt")); Assert.Contains("*Child.esp", txt); await vm.SortPluginsAsync();
    }
    [Fact] public async Task Profiles_switch_through_the_view_model()
    {
        _b.Mod("A", "a.txt", "a"); var vm = await Vm(); await vm.SetEnabledAsync([M(vm, "A")], true); await vm.ProfileOp("new", w => w.CreateProfile("Survival", null)); Assert.Contains("Survival", vm.Profiles); await vm.SwitchProfileAsync("Survival"); await vm.SetEnabledAsync([M(vm, "A")], false); await vm.SwitchProfileAsync("Default"); Assert.True(M(vm, "A").Enabled); Assert.NotEmpty(vm.Session!.Backups.List());
    }
    [Fact] public void Installs_7z()
    {
        var src = Path.Combine(_b.Root, "src"); TestKit.Write(src, @"textures\x.dds", "x"); var arc = Path.Combine(_b.Root, "Seven.7z"); var tar = Path.Combine(Environment.SystemDirectory, "tar.exe");
        using (var p = Process.Start(new ProcessStartInfo(tar) { ArgumentList = { "--format=7zip", "-cf", arc, "-C", src, "textures" }, UseShellExecute = false, CreateNoWindow = true })!) { p.WaitForExit(); Assert.Equal(0, p.ExitCode); }
        using var pkg = ModInstaller.Stage(arc, Path.Combine(_b.Root, "tmp")); ModInstaller.Commit(pkg, _b.ModsPath, "Seven", pkg.DataRoot, null, WorkspaceKind.Standalone); Assert.Equal("x", File.ReadAllText(Path.Combine(_b.ModsPath, "Seven", "textures", "x.dds")));
    }
}
