using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Records;

namespace TamrielManager.Tests;

public class LoadOrderTests
{
    private static readonly ModEntry Owner = new() { Id = "m", Name = "m", RootPath = "", Kind = ModKind.Managed };
    internal static PluginEntry P(string name, string[]? masters = null, bool active = true, PluginFlags flags = 0, bool official = false) => new()
    { Name = name, FilePath = name, Owner = Owner, Active = active, IsImplicit = official, IsOfficial = official, Header = new PluginHeader { Masters = masters ?? [], Flags = flags } };

    [Fact] public void Detects_missing_inactive_and_late_masters()
    {
        var o = new[] { P("Skyrim.esm", official: true), P("A.esp", ["B.esp"]), P("B.esp"), P("C.esp", ["Off.esp", "Gone.esm"]), P("Off.esp", active: false) };
        var i = LoadOrder.Validate(o);
        Assert.Contains(i, x => x is { Kind: LoadOrderIssueKind.MasterLoadsLater, Plugin: "A.esp", Other: "B.esp" });
        Assert.Contains(i, x => x is { Kind: LoadOrderIssueKind.InactiveMaster, Plugin: "C.esp", Other: "Off.esp" });
        Assert.Contains(i, x => x is { Kind: LoadOrderIssueKind.MissingMaster, Plugin: "C.esp", Other: "Gone.esm" });
        Assert.Equal(3, i.Count);
    }
    [Fact] public void Detects_cycles_once() { var c = LoadOrder.FindCycles([P("A.esp", ["B.esp"]), P("B.esp", ["C.esp"]), P("C.esp", ["A.esp"]), P("D.esp", ["A.esp"])]); Assert.Single(c); Assert.Equal(3, c[0].Count); }
    [Fact] public void Light_plugins_do_not_consume_full_slots()
    {
        var l = Enumerable.Range(0, 300).Select(i => P($"L{i}.esp", flags: PluginFlags.Light)).Append(P("Full.esp")).ToList(); LoadOrder.AssignIndices(l);
        Assert.Empty(LoadOrder.Validate(l)); Assert.Equal("FE:12B", l[299].IndexText); Assert.Equal("00", l[300].IndexText);
        Assert.Contains(LoadOrder.Validate(Enumerable.Range(0, 255).Select(i => P($"F{i}.esp")).ToList()), x => x.Kind == LoadOrderIssueKind.FullLimit);
    }
    [Fact] public void Sort_is_stable_and_honours_masters_blocks_and_rules()
    {
        var r = LoadOrder.Sort([P("Skyrim.esm", official: true), P("C.esp", ["B.esp"]), P("X.esp"), P("B.esp"), P("M.esm"), P("A.esp")], [new("A.esp", "X.esp", "t")]);
        Assert.Equal(["Skyrim.esm", "M.esm", "B.esp", "C.esp", "A.esp", "X.esp"], r.Order); Assert.Empty(r.Warnings);
    }
    [Fact] public void Sort_drops_soft_rule_that_conflicts_with_masters()
    { var r = LoadOrder.Sort([P("A.esp"), P("B.esp", ["A.esp"])], [new("B.esp", "A.esp", "bad")]); Assert.Equal(["A.esp", "B.esp"], r.Order); Assert.Single(r.Warnings); }
    [Fact] public void Move_above_master_is_rejected()
    { var a = P("A.esp"); var b = P("B.esp", ["A.esp"]); Assert.NotNull(LoadOrder.CheckMove([b, a], [b])); Assert.Null(LoadOrder.CheckMove([a, b], [b])); var m = P("M.esm"); Assert.NotNull(LoadOrder.CheckMove([a, m], [m])); }
    [Fact] public void Plugins_txt_round_trips()
    {
        var f = TestKit.Write(TestKit.Temp("ptxt"), "plugins.txt", LoadOrder.FormatPluginsTxt([P("Skyrim.esm", official: true), P("Мод.esp"), P("B.esp", active: false)]));
        Assert.Equal([("Мод.esp", true), ("B.esp", false)], LoadOrder.ReadPluginsTxt(f));
    }
}

public class RecordTests
{
    private static PluginEntry Load(string path, bool official = false) => new()
    { Name = Path.GetFileName(path), FilePath = path, Header = PluginHeader.Read(path), Active = true, IsOfficial = official, Size = new FileInfo(path).Length, Modified = File.GetLastWriteTimeUtc(path), Owner = new ModEntry { Id = path, Name = path, RootPath = "", Kind = ModKind.Managed } };
    private static readonly FormKey NpcKey = FormKey.Factory("000801:Skyrim.esm"), ListKey = FormKey.Factory("000802:Skyrim.esm"), CellKey = FormKey.Factory("000803:Skyrim.esm"), RefKey = FormKey.Factory("000804:Skyrim.esm"), QuestKey = FormKey.Factory("000805:Skyrim.esm");
    private static SkyrimMod Vanilla()
    {
        var m = TestKit.Plugin("Skyrim.esm", master: true); m.Npcs.Add(new Npc(NpcKey, SkyrimRelease.SkyrimSE) { EditorID = "Guard", Height = 1, Weight = 50 }); m.Quests.Add(new Quest(QuestKey, SkyrimRelease.SkyrimSE) { EditorID = "Q", Priority = 10 });
        m.LeveledItems.Add(new LeveledItem(ListKey, SkyrimRelease.SkyrimSE) { EditorID = "Loot", Entries = [Entry(1)] });
        var c = new Cell(CellKey, SkyrimRelease.SkyrimSE) { EditorID = "Inn", Flags = Cell.Flag.IsInteriorCell }; c.Persistent.Add(new PlacedObject(RefKey, SkyrimRelease.SkyrimSE) { EditorID = "Table", Scale = 1 });
        m.Cells.Records.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock, SubBlocks = [new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = [c] }] }); return m;
    }
    private static LeveledItemEntry Entry(short lvl) => new() { Data = new LeveledItemEntryData { Level = lvl, Count = 1, Reference = NpcKey.ToLink<IItemGetter>() } };
    private static SkyrimMod Mod(string name, Action<SkyrimMod> edit, bool light = false) { var m = TestKit.Plugin(name, light: light); edit(m); return m; }
    private static Npc Guard(SkyrimMod m) => m.Npcs.GetOrAddAsOverride(Vanilla().Npcs.First()); private static LeveledItem Loot(SkyrimMod m) => m.LeveledItems.GetOrAddAsOverride(Vanilla().LeveledItems.First());
    private static RecordConflictEngine.Result Run(params (SkyrimMod M, string[] Masters)[] mods)
    {
        var d = TestKit.Temp("rec"); var l = new List<PluginEntry> { Load(Vanilla().Save(d), true) }; l.AddRange(mods.Select(m => Load(m.M.Save(d, m.Masters))));
        return new RecordConflictEngine(new RecordDecoder(d, Language.English)).Analyze(l);
    }
    private static readonly string[] S = ["Skyrim.esm"];

    [Fact] public void Unrelated_plugin_discarding_an_edit_is_a_conflict()
    {
        var c = Assert.Single(Run((Mod("A.esp", m => Guard(m).Weight = 80), S), (Mod("B.esp", m => Guard(m).Height = 2), S)).Conflicts);
        Assert.Equal(RecordConflictKind.Conflict, c.Kind); var l = Assert.Single(c.Lost); Assert.Equal(("Weight", "80", "50", "A.esp"), (l.Field, l.LoserValue, l.WinnerValue, l.Loser.Name)); Assert.Equal("B.esp", c.Winner.Name);
    }
    [Fact] public void Winner_that_keeps_all_edits_is_harmless()
    { var c = Assert.Single(Run((Mod("A.esp", m => Guard(m).Weight = 80), S), (Mod("B.esp", m => { Guard(m).Weight = 80; Guard(m).Height = 2; }), S)).Conflicts); Assert.Equal(RecordConflictKind.Harmless, c.Kind); Assert.Empty(c.Lost); }
    [Fact] public void Patch_with_loser_as_master_is_intentional()
    {
        var a = Mod("A.esp", m => { Guard(m).Weight = 80; m.Keywords.Add(new Keyword(FormKey.Factory("000900:A.esp"), SkyrimRelease.SkyrimSE)); });
        var c = Assert.Single(Run((a, S), (Mod("Patch.esp", m => { Guard(m).Weight = 60; Guard(m).Keywords = [FormKey.Factory("000900:A.esp").ToLink<IKeywordGetter>()]; }), ["Skyrim.esm", "A.esp"])).Conflicts);
        Assert.Equal(RecordConflictKind.Intentional, c.Kind); Assert.True(Assert.Single(c.Lost).Acknowledged);
    }
    [Fact] public void Unchanged_copy_is_identical() { var c = Assert.Single(Run((Mod("A.esp", m => Guard(m)), S)).Conflicts); Assert.Equal(RecordConflictKind.Identical, c.Kind); }
    [Fact] public void Leveled_list_reports_only_missing_entries()
    {
        var c = Assert.Single(Run((Mod("A.esp", m => Loot(m).Entries!.Add(Entry(5))), S), (Mod("B.esp", m => Loot(m).Entries!.Add(Entry(9))), S)).Conflicts); Assert.Equal(RecordConflictKind.Conflict, c.Kind); Assert.Contains("1 added entry missing", c.Lost.Single(l => l.Field == "Entries").Detail);
        c = Assert.Single(Run((Mod("A.esp", m => Loot(m).Entries!.Add(Entry(5))), S), (Mod("B.esp", m => { Loot(m).Entries!.Add(Entry(5)); Loot(m).Entries!.Add(Entry(9)); }), S)).Conflicts); Assert.Equal(RecordConflictKind.Harmless, c.Kind);
    }
    [Fact] public void Placed_references_inside_cells_are_decoded()
    {
        SkyrimMod Move(string n, float scale) => Mod(n, m => { var v = Vanilla(); var c = v.Cells.Records[0].SubBlocks[0].Cells[0]; ((PlacedObject)c.Persistent[0]).Scale = scale; m.Cells.Records.Add(v.Cells.Records[0]); });
        var c = Run((Move("A.esp", 2), S), (Move("B.esp", 3), S)).Conflicts.Single(x => x.Type == "REFR"); Assert.Equal("Table", c.EditorId); Assert.Equal(RecordConflictKind.Conflict, c.Kind); Assert.Equal(("2", "3"), (c.Lost[0].LoserValue, c.Lost[0].WinnerValue));
    }
    [Fact] public void Deleting_a_record_another_mod_edits_is_critical()
    { var c = Assert.Single(Run((Mod("A.esp", m => Guard(m).Weight = 80), S), (Mod("B.esp", m => Guard(m).IsDeleted = true), S)).Conflicts); Assert.Equal(RecordConflictKind.Critical, c.Kind); Assert.Equal(Severity.Critical, c.Severity); }
    /// <summary>Equal bytes in two plugins are not equal records when they point at the plugin's own new record.</summary>
    [Fact] public void Identical_bytes_with_own_references_are_still_a_conflict()
    {
        Action<SkyrimMod> Own() => m => { var k = m.Keywords.AddNew("K"); (Guard(m).Keywords ??= new()).Add(k.ToLink()); };
        var c = Assert.Single(Run((Mod("A.esp", Own()), S), (Mod("B.esp", Own()), S)).Conflicts); Assert.Equal(RecordConflictKind.Conflict, c.Kind);
    }
    /// <summary>A second analysis reuses results, so it must notice changed files, changed order and removed plugins, and point at the new plugin objects.</summary>
    [Fact] public void Repeated_analysis_reuses_only_what_is_unchanged()
    {
        var d = TestKit.Temp("rec"); var v = Vanilla().Save(d); var a = Mod("A.esp", m => { Guard(m).Weight = 80; Loot(m).ChanceNone = new Noggog.Percent(0.05); }).Save(d, S); var b = Mod("B.esp", m => Guard(m).Height = 2).Save(d, S); var e = new RecordConflictEngine(new RecordDecoder(d, Language.English));
        List<PluginEntry> L(params string[] mods) => [Load(v, true), .. mods.Select(m => Load(m))]; RecordConflict G(RecordConflictEngine.Result r) => r.Conflicts.Single(c => c.EditorId == "Guard");
        var first = G(e.Analyze(L(a, b))); var order = L(a, b); var again = G(e.Analyze(order)); Assert.NotSame(first, again); Assert.Equal((first.Kind, first.Severity, first.Explanation, first.Name), (again.Kind, again.Severity, again.Explanation, again.Name)); Assert.Same(order[1], Assert.Single(again.Lost).Loser); Assert.Same(order[2], again.Winner);
        Assert.Equal("A.esp", G(e.Analyze(L(b, a))).Winner.Name); Assert.Empty(G(e.Analyze(L(a))).Lost); Assert.Equal(RecordConflictKind.Conflict, G(e.Analyze(L(a, b))).Kind);
        Mod("B.esp", m => { Guard(m).Weight = 80; Guard(m).Height = 2; }).Save(d, S); File.SetLastWriteTimeUtc(b, DateTime.UtcNow.AddMinutes(1)); Assert.Equal(RecordConflictKind.Harmless, G(e.Analyze(L(a, b))).Kind);
    }
    [Fact] public void Localized_vanilla_names_are_resolved()
    {
        var d = TestKit.Temp("loc"); var v = Vanilla(); v.Npcs.First().Name = "Whiterun Guard"; v.UsingLocalization = true; var esm = Load(v.Save(d), true); Assert.True(Directory.Exists(Path.Combine(d, "Strings")));
        var a = Mod("A.esp", m => { var n = Guard(m); n.Name = "Whiterun Guard"; }); var e = new RecordConflictEngine(new RecordDecoder(d, Language.English)); var c = Assert.Single(e.Analyze([esm, Load(a.Save(d, S))]).Conflicts);
        Assert.Equal("Whiterun Guard", e.DecodeChain(c)[0].Name); Assert.Equal(RecordConflictKind.Identical, c.Kind);
    }
    [Fact] public void Truncated_plugin_is_reported_not_thrown()
    {
        var d = TestKit.Temp("bad"); var v = Load(Vanilla().Save(d), true); var p = Mod("A.esp", m => Guard(m)).Save(d, S); var b = File.ReadAllBytes(p); File.WriteAllBytes(p, b[..^20]);
        Assert.Contains("A.esp", new RecordConflictEngine(new RecordDecoder(d, Language.English)).Analyze([v, Load(p)]).UnreadablePlugins.Keys);
    }
    [Fact] public void Header_reads_flags_masters_and_rejects_garbage()
    {
        var d = TestKit.Temp("hdr"); var h = PluginHeader.Read(Mod("L.esp", m => { Guard(m); m.ModHeader.Author = "Me"; }, light: true).Save(d, S)); Assert.Equal(["Skyrim.esm"], h.Masters); Assert.True(h.Flags.HasFlag(PluginFlags.Light)); Assert.Equal("Me", h.Author);
        Assert.Throws<InvalidDataException>(() => PluginHeader.Read(TestKit.Write(d, "x.esp", "not a plugin at all, just text")));
    }
}
