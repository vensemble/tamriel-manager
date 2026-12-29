using System.IO.Compression;
using TamrielManager.Core.Archives;
using TamrielManager.Core.Comparison;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Install;
using TamrielManager.Core.Loot;
using TamrielManager.Core.Model;
using TamrielManager.Core.Preview;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.Tests;

/// <summary>A disposable fake game; nothing here can reach the user's real installation.</summary>
public sealed class Sandbox
{
    public string Root = TestKit.Temp("box"); public GameInstall Game; public AppPaths Paths; public string ModsPath => Path.Combine(Root, "mods"); public string Data => Game.DataPath; public AppSettings Settings = new();
    public Sandbox()
    {
        var g = Path.Combine(Root, "game"); Directory.CreateDirectory(Path.Combine(g, "Data")); TestKit.Plugin("Skyrim.esm", master: true).Save(Path.Combine(g, "Data"));
        TestKit.Bsa(Path.Combine(g, "Data", "Skyrim - Textures0.bsa"), new() { [@"textures\a.dds"] = "vanilla"u8.ToArray(), [@"textures\same.dds"] = "same"u8.ToArray() });
        Game = new GameInstall { RootPath = g, Version = new(1, 6, 1170, 0), LocalAppDataPath = Path.Combine(Root, "local"), DocumentsPath = Path.Combine(Root, "docs"), IniArchives = ["Skyrim - Textures0.bsa"] }; Directory.CreateDirectory(Game.LocalAppDataPath); Paths = new AppPaths(Path.Combine(Root, "home"));
    }
    public Sandbox Mod(string mod, string rel, string text) { TestKit.Write(Path.Combine(ModsPath, mod), rel, text); return this; }
    public ModSession Open() { var s = new ModSession(Game, new StandaloneWorkspace(Game, ModsPath, Paths), Settings, Paths); s.Refresh(); return s; }
    public ModSession Enable(params string[] order)
    {
        var s = Open(); var m = s.Mods.Where(x => x.Kind == ModKind.Managed).OrderBy(x => Array.IndexOf(order, x.Id) is var i && i < 0 ? 999 : i).ToList(); foreach (var x in m) x.Enabled = order.Contains(x.Id); s.SaveMods(m, "test"); return s;
    }
    public string Read(string rel) => File.ReadAllText(Path.Combine(Data, rel)); public bool Has(string rel) => File.Exists(Path.Combine(Data, rel));
}

public class DeploymentTests
{
    private static Deployer D(ModSession s) => ((StandaloneWorkspace)s.Workspace).Deployer; private static void Deploy(ModSession s) => D(s).Apply(D(s).Plan(s.Mods));

    [Fact] public void Deploys_highest_priority_and_cleans_up()
    {
        var b = new Sandbox().Mod("A", @"textures\a.dds", "A").Mod("B", @"textures\a.dds", "B").Mod("B", @"deep\er\x.txt", "x"); var s = b.Enable("A", "B"); Deploy(s); Assert.Equal("B", b.Read(@"textures\a.dds")); Assert.True(D(s).Plan(s.Mods).IsEmpty);
        s = b.Enable("B", "A"); Deploy(s); Assert.Equal("A", b.Read(@"textures\a.dds")); s = b.Enable(); Deploy(s);
        Assert.False(b.Has(@"textures\a.dds")); Assert.False(Directory.Exists(Path.Combine(b.Data, "deep"))); Assert.True(b.Has("Skyrim.esm")); Assert.True(File.Exists(Path.Combine(b.ModsPath, "A", @"textures\a.dds")));
    }
    [Fact] public void User_file_is_moved_aside_and_restored()
    {
        var b = new Sandbox().Mod("A", @"scripts\s.pex", "mod").Mod("B", @"scripts\s.pex", "modB"); TestKit.Write(b.Data, @"scripts\s.pex", "user original"); var s = b.Enable("A"); Assert.Single(D(s).Plan(s.Mods).Displace); Deploy(s); Assert.Equal("mod", b.Read(@"scripts\s.pex"));
        s = b.Enable("A", "B"); Deploy(s); Assert.Equal("modB", b.Read(@"scripts\s.pex")); s = b.Enable(); Deploy(s); Assert.Equal("user original", b.Read(@"scripts\s.pex"));
    }
    [Fact] public void Original_game_files_are_never_replaced()
    { var b = new Sandbox().Mod("Evil", "Skyrim.esm", "junk").Mod("Evil", "Skyrim - Textures0.bsa", "junk").Mod("Evil", "ok.txt", "ok"); var before = File.ReadAllBytes(Path.Combine(b.Data, "Skyrim.esm")); var s = b.Enable("Evil"); Assert.Equal(2, D(s).Plan(s.Mods).Blocked.Count); Deploy(s); Assert.Equal(before, File.ReadAllBytes(Path.Combine(b.Data, "Skyrim.esm"))); Assert.True(b.Has("ok.txt")); }
    [Fact] public void File_replaced_by_the_user_after_deployment_is_rescued()
    {
        var b = new Sandbox().Mod("A", "cfg.ini", "mod"); var s = b.Enable("A"); Deploy(s); var t = Path.Combine(b.Data, "cfg.ini"); File.Delete(t); File.WriteAllText(t, "edited by hand"); s = b.Enable(); Assert.Single(D(s).Plan(s.Mods).UserModified); Deploy(s);
        Assert.False(b.Has("cfg.ini")); Assert.Contains(Directory.EnumerateFiles(b.Paths.State, "cfg.ini", SearchOption.AllDirectories), f => File.ReadAllText(f) == "edited by hand");
    }
    [Fact] public void Failure_midway_rolls_everything_back()
    {
        var b = new Sandbox().Mod("A", "one.txt", "1").Mod("A", "two.txt", "2"); TestKit.Write(b.Data, "one.txt", "user"); var s = b.Enable("A"); var plan = D(s).Plan(s.Mods); File.Delete(Path.Combine(b.ModsPath, "A", "two.txt"));
        Assert.Throws<IOException>(() => D(s).Apply(plan)); Assert.Equal("user", b.Read("one.txt")); Assert.False(b.Has("two.txt")); Assert.False(D(s).NeedsRecovery); Assert.Empty(D(s).Manifest.Files);
    }
    [Fact] public void Interrupted_deployment_is_detected_and_recovered()
    {
        var b = new Sandbox().Mod("A", "n.txt", "new"); TestKit.Write(b.Data, "n.txt", "user"); var s = b.Enable("A"); var dir = Path.GetDirectoryName(D(s).ManifestPath)!; var target = Path.Combine(b.Data, "n.txt"); var side = Path.Combine(dir, "displaced", "n.txt"); Directory.CreateDirectory(Path.GetDirectoryName(side)!);
        // Simulate a crash: both steps journalled and done, manifest never written, final line torn.
        string Q(string v) => System.Text.Json.JsonSerializer.Serialize(v); File.Move(target, side); File.WriteAllText(target, "new"); File.WriteAllText(Path.Combine(dir, "deployment.journal"), $"{{\"Op\":\"move\",\"A\":{Q(target)},\"B\":{Q(side)}}}\n{{\"Op\":\"link\",\"A\":{Q(target)},\"B\":null}}\n{{\"Op\":\"li");
        s = b.Open(); Assert.True(D(s).NeedsRecovery); Assert.Throws<InvalidOperationException>(() => Deploy(s)); Assert.Equal(2, D(s).Recover()); Assert.Equal("user", b.Read("n.txt"));
    }
}

public class ConflictTests
{
    [Fact] public void Classifies_overwrites_duplicates_and_vanilla_replacements()
    {
        var b = new Sandbox().Mod("A", @"textures\a.dds", "A").Mod("B", @"textures\a.dds", "BB").Mod("A", @"textures\same.dds", "same").Mod("A", @"x\dup.nif", "d").Mod("B", @"x\dup.nif", "d").Mod("A", @"textures\solo.dds", "s"); var c = b.Enable("A", "B").Analyze(true).Files.Conflicts.ToDictionary(x => x.Path);
        Assert.Equal((FileConflictKind.Overwrite, Severity.Warning, "B"), (c[@"textures\a.dds"].Kind, c[@"textures\a.dds"].Severity, c[@"textures\a.dds"].Winner.Mod.Name)); Assert.Equal("Skyrim - Textures0.bsa", c[@"textures\a.dds"].Original!.Container);
        Assert.Equal(FileConflictKind.Identical, c[@"textures\same.dds"].Kind); Assert.Equal(FileConflictKind.Identical, c[@"x\dup.nif"].Kind); Assert.Equal(3, c.Count);
    }
    [Fact] public void Loose_beats_archive_and_unloaded_archive_is_ignored()
    {
        var b = new Sandbox().Mod("Low", @"textures\a.dds", "loose"); TestKit.Plugin("Hi.esp").Save(Path.Combine(b.ModsPath, "Hi")); TestKit.Bsa(Path.Combine(b.ModsPath, "Hi", "Hi.bsa"), new() { [@"textures\a.dds"] = "packed"u8.ToArray() }); var s = b.Enable("Low", "Hi");
        Assert.DoesNotContain(s.Analyze(true).Files.Conflicts, c => c.Providers.Any(p => p.Mod.Name == "Hi")); Assert.Contains(s.LastAnalysis!.Diagnostics, d => d.Title.Contains("never loaded"));
        var p = s.Plugins.ToList(); p.Single(x => x.Name == "Hi.esp").Active = true; s.SavePlugins(p, "t"); var c = Assert.Single(s.Analyze(true).Files.Conflicts); Assert.Equal("Low", c.Winner.Mod.Name); Assert.Equal(["Skyrim Special Edition", "Hi", "Low"], c.Providers.Select(x => x.Mod.Name));
    }
    [Fact] public void Empty_winner_is_critical_and_status_follows() { var b = new Sandbox().Mod("A", "m.nif", "ok").Mod("B", "m.nif", "").Mod("C", "c.nif", "c"); var a = b.Enable("A", "B", "C").Analyze(true); Assert.Equal((Severity.Warning, Severity.Critical, Severity.Ok), (a.ModStatus["A"], a.ModStatus["B"], a.ModStatus["C"])); }
    [Fact] public void Damaged_archives_do_not_stop_analysis() { var b = new Sandbox(); TestKit.Plugin("X.esp").Save(Path.Combine(b.ModsPath, "X")); b.Mod("X", "X.bsa", "BSA garbage that is long enough"); Assert.Contains(b.Enable("X").Analyze(true).Diagnostics, d => d.Title.Contains("cannot be read")); }
    [Fact] public void Le_archive_is_flagged() { var b = new Sandbox(); TestKit.Plugin("X.esp").Save(Path.Combine(b.ModsPath, "X")); TestKit.Bsa(Path.Combine(b.ModsPath, "X", "X.bsa"), new() { [@"a\b.txt"] = [1] }, 104); Assert.Contains(b.Enable("X").Analyze(true).Diagnostics, d => d.Title.Contains("original Skyrim format")); }
    [Fact] public void Archive_reads_content_without_extraction() { var f = TestKit.Bsa(Path.Combine(TestKit.Temp("bsa"), "t.bsa"), new() { [@"textures\q\one.dds"] = [1, 2, 3], [@"meshes\two.nif"] = [9] }); var a = GameArchive.Open(f); Assert.Equal(2, a.Count); Assert.Equal([1, 2, 3], a.Read(@"textures\q\one.dds")); }
    [Fact] public void Comparison_covers_shared_unique_and_different()
    { var b = new Sandbox().Mod("A", "s.txt", "1").Mod("B", "s.txt", "1").Mod("A", "d.txt", "1").Mod("B", "d.txt", "22").Mod("A", "u.txt", "u"); var s = b.Open(); var r = ModComparer.Files(s, s.Mods.Where(m => m.Kind == ModKind.Managed).ToList()).ToDictionary(x => x.Path, x => x.State); Assert.Equal((CompareState.Identical, CompareState.Different, CompareState.OnlyInOne), (r["s.txt"], r["d.txt"], r["u.txt"])); }
    [Fact] public void Line_diff() => Assert.Equal(" -+ ", string.Concat(ModComparer.Text("a\nb\nc", "a\nX\nc").Select(d => d.Kind)));
}

public class ManagementTests
{
    [Fact] public void Profiles_keep_separate_mods_and_plugins()
    {
        var b = new Sandbox().Mod("A", "a.txt", "a"); TestKit.Plugin("P.esp").Save(Path.Combine(b.ModsPath, "A")); var s = b.Enable("A"); var p = s.Plugins.ToList(); p.Single(x => x.Name == "P.esp").Active = true; s.SavePlugins(p, "t");
        s.Workspace.CreateProfile("Survival", null); s.Workspace.SwitchProfile("Survival"); s.Refresh(); Assert.False(s.Mods.Single(m => m.Id == "A").Enabled); s.Workspace.SwitchProfile("Default"); s.Refresh(); Assert.True(s.Mods.Single(m => m.Id == "A").Enabled); Assert.True(s.Plugins.Single(x => x.Name == "P.esp").Active);
        Assert.Throws<InvalidOperationException>(() => s.Workspace.DeleteProfile("Default")); s.Workspace.RenameProfile("Survival", "Hardcore"); Assert.Equal(["Default", "Hardcore"], s.Workspace.Profiles);
    }
    [Fact] public void Backup_restores_previous_state() { var b = new Sandbox().Mod("A", "a.txt", "a"); var s = b.Enable("A"); b.Enable(); s = b.Open(); Assert.False(s.Mods.Single(m => m.Id == "A").Enabled); s.Backups.Restore(s.Backups.List()[0]); s = b.Open(); Assert.True(s.Mods.Single(m => m.Id == "A").Enabled); }
    [Fact] public void Installs_zip_with_wrapper_folder()
    {
        var b = new Sandbox(); var zip = Path.Combine(b.Root, "Cool Mod-1234-1-2-1700000000.zip"); using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) { using var w = new StreamWriter(z.CreateEntry("Wrapper/textures/t.dds").Open()); w.Write("tex"); }
        using var pkg = ModInstaller.Stage(zip, b.Paths.Temp); Assert.Equal(("Cool Mod", "1234", "1.2"), (pkg.SuggestedName, pkg.NexusId, pkg.Version)); var t = ModInstaller.Commit(pkg, b.ModsPath, pkg.SuggestedName, pkg.DataRoot, null, WorkspaceKind.Standalone); Assert.True(File.Exists(Path.Combine(t, "textures", "t.dds")));
        Assert.Throws<InvalidOperationException>(() => ModInstaller.Commit(pkg, b.ModsPath, pkg.SuggestedName, pkg.DataRoot, null, WorkspaceKind.Standalone));
    }
    [Fact] public void Zip_slip_is_blocked()
    { var b = new Sandbox(); var zip = Path.Combine(b.Root, "evil.zip"); using (var z = ZipFile.Open(zip, ZipArchiveMode.Create)) { using var w = new StreamWriter(z.CreateEntry("../../../escaped.txt").Open()); w.Write("x"); } Assert.ThrowsAny<Exception>(() => ModInstaller.Stage(zip, b.Paths.Temp)); Assert.Empty(Directory.EnumerateFiles(b.Root, "escaped.txt", SearchOption.AllDirectories)); }
    [Fact] public void Fomod_flags_visibility_and_conditional_files()
    {
        var d = TestKit.Temp("fomod"); var f = TestKit.Write(d, "ModuleConfig.xml", """
        <config><moduleName>T</moduleName><requiredInstallFiles><file source="core.esp" destination="core.esp"/></requiredInstallFiles>
        <installSteps order="Explicit"><installStep name="1"><optionalFileGroups order="Explicit"><group name="G" type="SelectExactlyOne"><plugins order="Explicit">
        <plugin name="Low"><description>l</description><files><folder source="low" destination=""/></files><conditionFlags><flag name="q">low</flag></conditionFlags><typeDescriptor><type name="Optional"/></typeDescriptor></plugin>
        <plugin name="High"><description>h</description><files><folder source="high" destination=""/></files><conditionFlags><flag name="q">high</flag></conditionFlags><typeDescriptor><type name="Recommended"/></typeDescriptor></plugin></plugins></group></optionalFileGroups></installStep>
        <installStep name="2"><visible><flagDependency flag="q" value="low"/></visible><optionalFileGroups/></installStep></installSteps>
        <conditionalFileInstalls><patterns><pattern><dependencies operator="And"><flagDependency flag="q" value="high"/><fileDependency file="Other.esp" state="Active"/></dependencies><files><file source="patch.esp" destination="patch.esp"/></files></pattern></patterns></conditionalFileInstalls></config>
        """);
        var i = new FomodInstaller(f, x => x == "Other.esp" ? "Active" : "Missing", new(1, 6)); i.ApplyDefaults(0); Assert.Null(i.Validate(0)); Assert.False(i.IsVisible(1)); Assert.Equal(["core.esp", "high", "patch.esp"], i.Resolve().Select(x => x.Source));
        i.Steps[0].Groups[0].Options[0].Selected = true; Assert.NotNull(i.Validate(0)); i.Steps[0].Groups[0].Options[1].Selected = false; Assert.True(i.IsVisible(1)); Assert.Equal(["core.esp", "low"], i.Resolve().Select(x => x.Source));
    }
    [Fact] public void Mo2_round_trip_preserves_order_separators_and_foreign_lines()
    {
        var r = TestKit.Temp("mo2"); foreach (var m in new[] { "A", "B", "Sec_separator" }) TestKit.Write(Path.Combine(r, "mods", m), "f.txt", m); TestKit.Write(r, "ModOrganizer.ini", "[General]\ngamePath=@ByteArray(C:\\\\G)\nselected_profile=@ByteArray(Main)\n"); var ml = TestKit.Write(r, @"profiles\Main\modlist.txt", "# c\n+B\n-A\n-Sec_separator\n*DLC: Dawnguard\n");
        var w = new ModOrganizerWorkspace(Path.Combine(r, "ModOrganizer.ini")); Assert.Equal(@"C:\G", w.GamePath); var l = w.LoadMods(); Assert.Equal(["Sec_separator", "A", "B"], l.Select(m => m.Id)); Assert.Equal(ModKind.Separator, l[0].Kind);
        if (w.ReadOnlyReason is not null) return; l[1].Enabled = true; w.SaveMods(l); Assert.Equal(["+B", "+A", "-Sec_separator", "*DLC: Dawnguard"], File.ReadAllLines(ml).Skip(1));
    }
    [Fact] public void Vortex_manifest_decides_winner_and_is_read_only()
    {
        var b = new Sandbox(); var st = Path.Combine(b.Root, "vx"); TestKit.Write(Path.Combine(st, "A"), @"t\x.dds", "A"); TestKit.Write(Path.Combine(st, "B"), @"t\x.dds", "BB"); TestKit.Write(Path.Combine(st, "Off"), "o.txt", "o"); TestKit.Write(Path.Combine(st, "B"), "b.txt", "b"); TestKit.Write(b.Data, @"t\x.dds", "A");
        TestKit.Write(b.Data, "vortex.deployment.json", System.Text.Json.JsonSerializer.Serialize(new { stagingPath = st, files = new[] { new { relPath = @"t\x.dds", source = "A" }, new { relPath = "b.txt", source = "B" } } })); var s = new ModSession(b.Game, new VortexWorkspace(b.Game), b.Settings, b.Paths); s.Refresh();
        Assert.False(s.Mods.Single(m => m.Id == "Off").Enabled); Assert.Equal("A", Assert.Single(s.Analyze(true).Files.Conflicts).Winner.Mod.Name); Assert.Throws<ReadOnlyWorkspaceException>(() => s.SaveMods([], "x")); Assert.DoesNotContain(s.Mods, m => m.Kind == ModKind.Unmanaged);
    }
    [Fact] public void Masterlist_conditions_groups_and_merge_keys()
    {
        var f = TestKit.Write(TestKit.Temp("loot"), "m.yaml", "common:\n  - &a {type: warn, content: 'Hello {0}', subs: ['X']}\ngroups:\n  - name: default\n  - name: late\n    after: [default]\nplugins:\n  - name: 'A.esp'\n    group: late\n    msg:\n      - <<: *a\n        condition: 'active(\"B.esp\") and not file(\"zz.txt\")'\n  - name: 'Pat.*\\.esp'\n    after: ['A.esp']\n");
        var m = Masterlist.Load(f, null); Assert.Equal("Hello X", Assert.Single(m.Get("a.ESP")!.Messages).Text); Assert.NotNull(m.Get("Patch.esp")); PluginEntryList(out var pl); var e = new ConditionEvaluator(new Sandbox().Game, new Dictionary<string, string>(), pl);
        Assert.True(e.Check("active(\"B.esp\") and not file(\"zz.txt\")")); Assert.False(e.Check("(file(\"q\") or active(\"C.esp\"))")); Assert.Null(e.Check("mystery(\"x\")")); Assert.Contains(m.Rules(pl, e), r => r is { Earlier: "B.esp", Later: "A.esp" });
        static void PluginEntryList(out List<TamrielManager.Core.Plugins.PluginEntry> l) => l = [LoadOrderTests.P("A.esp"), LoadOrderTests.P("B.esp"), LoadOrderTests.P("C.esp", active: false)];
    }
    [Fact] public void Crc32_matches_reference() => Assert.Equal(0xCBF43926u, Crc32.Of("123456789"u8));
    [Fact] public void Dds_uncompressed_decodes()
    {
        var b = new byte[128 + 4]; "DDS "u8.CopyTo(b); void U(int o, uint v) => BitConverter.GetBytes(v).CopyTo(b, o); U(4, 124); U(8, 0x100F); U(12, 1); U(16, 1); U(20, 4); U(76, 32); U(80, 0x41); U(88, 32); U(92, 0xFF0000); U(96, 0xFF00); U(100, 0xFF); U(104, 0xFF000000); U(108, 0x1000); b[128] = 1; b[129] = 2; b[130] = 3; b[131] = 4;
        var i = DdsPreview.Decode(b); Assert.Equal((1, 1), (i.Width, i.Height)); Assert.Equal([1, 2, 3, 4], i.Bgra);
    }
}
