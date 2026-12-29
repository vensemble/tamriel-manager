using System.Collections.Concurrent;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;

namespace TamrielManager.Core.Records;

public enum RecordConflictKind
{
    /// <summary>A mod copies a record without changing it; it can still revert an earlier mod's edit.</summary>
    Identical,
    /// <summary>Every earlier edit survives in the winner.</summary>
    Harmless,
    /// <summary>Earlier edits are replaced by a plugin that lists the losing plugin as its master.</summary>
    Intentional,
    /// <summary>An unrelated plugin discards another plugin's edits.</summary>
    Conflict,
    /// <summary>Loss that commonly breaks gameplay: deletions of edited records, navmesh, quest and script data.</summary>
    Critical
}

public sealed record LostChange(string Field, PluginEntry Loser, string LoserValue, string WinnerValue, bool Acknowledged, string Detail);

/// <summary>A record touched by at least two plugins, ordered from first to last loaded.</summary>
public sealed class RecordConflict
{
    public required string FormKey { get; init; }
    public required string Type { get; init; }
    public string EditorId { get; set; } = "";
    public string Name { get; set; } = "";
    public required IReadOnlyList<(PluginEntry Plugin, int Record)> Chain { get; init; }
    public PluginEntry Winner => Chain[^1].Plugin;
    public RecordConflictKind Kind { get; set; }
    public Severity Severity { get; set; } = Severity.Ok;
    public string Explanation { get; set; } = "";
    public IReadOnlyList<LostChange> Lost { get; set; } = [];
    /// <summary>More than one non-official plugin is involved (otherwise this is a plain vanilla override).</summary>
    public required bool MultiMod { get; init; }
    /// <summary>Part of the record could not be read, so the result must not be reused.</summary>
    internal bool Incomplete { get; set; }
    public string Category => RecordTypes.Category(Type);
    public string TypeText => RecordTypes.Name(Type);
    public string PluginsText => string.Join("  →  ", Chain.Select(c => c.Plugin.Name));
}

public static class RecordTypes
{
    private static readonly Dictionary<string, (string Name, string Category)> T = new()
    {
        ["NPC_"] = ("NPC", "NPCs"), ["RACE"] = ("Race", "NPCs"), ["HDPT"] = ("Head part", "NPCs"), ["OTFT"] = ("Outfit", "NPCs"), ["FACT"] = ("Faction", "NPCs"), ["CLAS"] = ("Class", "NPCs"), ["PACK"] = ("AI package", "NPCs"),
        ["WEAP"] = ("Weapon", "Weapons & armor"), ["ARMO"] = ("Armor", "Weapons & armor"), ["ARMA"] = ("Armor addon", "Weapons & armor"), ["AMMO"] = ("Ammunition", "Weapons & armor"), ["COBJ"] = ("Constructible object", "Weapons & armor"),
        ["CELL"] = ("Cell", "World & cells"), ["WRLD"] = ("Worldspace", "World & cells"), ["LCTN"] = ("Location", "World & cells"), ["REGN"] = ("Region", "World & cells"), ["WTHR"] = ("Weather", "World & cells"), ["LAND"] = ("Landscape", "Landscape & navmesh"), ["NAVM"] = ("Navigation mesh", "Landscape & navmesh"), ["NAVI"] = ("Navigation master", "Landscape & navmesh"),
        ["REFR"] = ("Placed object", "Placed references"), ["ACHR"] = ("Placed NPC", "Placed references"), ["PGRE"] = ("Placed projectile", "Placed references"), ["PHZD"] = ("Placed hazard", "Placed references"),
        ["LVLI"] = ("Leveled item", "Leveled lists"), ["LVLN"] = ("Leveled NPC", "Leveled lists"), ["LVSP"] = ("Leveled spell", "Leveled lists"),
        ["QUST"] = ("Quest", "Quests & dialogue"), ["DIAL"] = ("Dialogue topic", "Quests & dialogue"), ["INFO"] = ("Dialogue response", "Quests & dialogue"), ["DLBR"] = ("Dialogue branch", "Quests & dialogue"), ["DLVW"] = ("Dialogue view", "Quests & dialogue"), ["SCEN"] = ("Scene", "Quests & dialogue"),
        ["MGEF"] = ("Magic effect", "Magic & scripts"), ["SPEL"] = ("Spell", "Magic & scripts"), ["ENCH"] = ("Enchantment", "Magic & scripts"), ["PERK"] = ("Perk", "Magic & scripts"), ["SHOU"] = ("Shout", "Magic & scripts"), ["SCRL"] = ("Scroll", "Magic & scripts"), ["ALCH"] = ("Ingestible", "Magic & scripts"), ["INGR"] = ("Ingredient", "Magic & scripts"),
        ["FLST"] = ("Form list", "Lists & settings"), ["GMST"] = ("Game setting", "Lists & settings"), ["GLOB"] = ("Global", "Lists & settings"), ["KYWD"] = ("Keyword", "Lists & settings"),
        ["STAT"] = ("Static", "Objects"), ["ACTI"] = ("Activator", "Objects"), ["CONT"] = ("Container", "Objects"), ["DOOR"] = ("Door", "Objects"), ["LIGH"] = ("Light", "Objects"), ["MISC"] = ("Misc item", "Objects"), ["BOOK"] = ("Book", "Objects"), ["TREE"] = ("Tree", "Objects"), ["FURN"] = ("Furniture", "Objects"), ["FLOR"] = ("Flora", "Objects"), ["TXST"] = ("Texture set", "Objects"),
    };
    public static string Name(string t) => T.TryGetValue(t, out var v) ? $"{v.Name} ({t})" : t;
    public static string Category(string t) => T.TryGetValue(t, out var v) ? v.Category : "Other";
    public static bool IsReference(string t) => Category(t) == "Placed references";
}

/// <summary>Finds overridden records and classifies each by what the winning version actually discards.</summary>
public sealed class RecordConflictEngine(RecordDecoder decoder)
{
    private readonly ConcurrentDictionary<string, (long, DateTime, RecordIndex)> _index = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Results of the last complete run, by the winning plugin's file and record position.</summary>
    private Dictionary<(string, int), RecordConflict> _last = [];

    public RecordIndex Index(PluginEntry p, CancellationToken ct = default)
    {
        if (_index.TryGetValue(p.FilePath, out var e) && e.Item1 == p.Size && e.Item2 == p.Modified) return e.Item3;
        var ix = RecordIndex.Build(p.FilePath, ct); _index[p.FilePath] = (p.Size, p.Modified, ix); return ix;
    }

    public sealed record Result(IReadOnlyList<RecordConflict> Conflicts, IReadOnlyDictionary<string, string> UnreadablePlugins, int VanillaOverrides);

    /// <param name="order">Active plugins in load order.</param>
    public Result Analyze(IReadOnlyList<PluginEntry> order, IProgress<(double, string)>? progress = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); var bad = new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var indexes = new RecordIndex?[order.Count]; int done = 0;
        var po = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount - 2, 1, 8) };
        Parallel.For(0, order.Count, po, i =>
        {
            try { indexes[i] = Index(order[i], ct); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { bad[order[i].Name] = e.Message; }
            progress?.Report((0.4 * Interlocked.Increment(ref done) / order.Count, $"Indexing {order[i].Name}"));
        });

        // Intern plugin names → small ids so a FormKey fits in one ulong.
        var ids = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        uint Id(string n) { if (!ids.TryGetValue(n, out var v)) ids[n] = v = (uint)ids.Count; return v; }
        var maps = new uint[order.Count][];
        for (int i = 0; i < order.Count; i++) maps[i] = indexes[i] is { } ix ? ix.Header.Masters.Append(order[i].Name).Select(Id).ToArray() : [];
        ulong Key(int p, uint raw) => (ulong)maps[p][Math.Min(raw >> 24, (uint)maps[p].Length - 1)] << 24 | raw & 0xFFFFFF;

        var touched = new Dictionary<ulong, List<(int P, int R)>>();
        for (int p = 0; p < order.Count; p++)
        {
            if (order[p].IsOfficial || indexes[p] is not { } ix) continue;
            for (int r = 0; r < ix.Records.Length; r++)
            {
                var k = Key(p, ix.Records[r].FormId);
                (touched.TryGetValue(k, out var l) ? l : touched[k] = new(2)).Add((p, r));
            }
            ct.ThrowIfCancellationRequested();
        }
        for (int p = 0; p < order.Count; p++)
        {
            if (!order[p].IsOfficial || indexes[p] is not { } ix) continue;
            for (int r = 0; r < ix.Records.Length; r++) if (touched.TryGetValue(Key(p, ix.Records[r].FormId), out var l)) l.Add((p, r));
        }

        int vanilla = 0; var found = new List<(RecordConflict C, List<(int P, int R)> Chain)>();
        foreach (var chain in touched.Values)
        {
            if (chain.Select(c => c.P).Distinct().Count() < 2) continue;
            chain.Sort(); // official masters have lower load positions, so this yields load order
            var last = chain[^1]; var info = indexes[last.P]!.Records[last.R];
            if (order[chain[0].P].IsOfficial) vanilla++;
            found.Add((new RecordConflict
            {
                FormKey = RecordDecoder.FormKeyText(info.FormId, indexes[last.P]!.Header.Masters, order[last.P].Name), Type = info.TypeName,
                Chain = chain.Select(c => (order[c.P], c.R)).ToList(), MultiMod = chain.Select(c => c.P).Distinct().Count(p => !order[p].IsOfficial) > 1
            }, chain));
        }
        Log.Info($"Records: indexed {indexes.Sum(i => i?.Records.Length ?? 0):N0} in {sw.ElapsedMilliseconds} ms, {found.Count:N0} overridden");
        progress?.Report((0.5, $"Comparing {found.Count:N0} overridden records"));

        // Most changes leave most records alone: only chains whose plugins or files changed are decoded again.
        var known = _last; var todo = found.Where(f => !Reuse(f.C, known)).ToList();
        // Decode in slices so peak memory stays bounded even with hundreds of thousands of overrides.
        const int slice = 2500; int finished = 0;
        for (int s = 0; s < todo.Count; s += slice)
        {
            var part = todo.GetRange(s, Math.Min(slice, todo.Count - s));
            var decoded = decoder.DecodeMany(part.SelectMany(f => f.Chain).GroupBy(c => c.P, c => c.R).Select(g => (g.Key, order[g.Key], indexes[g.Key]!, g.Distinct().ToArray())).ToList(), po);
            Parallel.ForEach(part, po, f => Classify(f.C, f.Chain.Select(c => decoded[c]).ToList()));
            finished += part.Count; progress?.Report((0.5 + 0.5 * finished / todo.Count, $"Compared {finished:N0} of {todo.Count:N0} records"));
        }
        _last = found.Where(f => !f.C.Incomplete).ToDictionary(f => (f.C.Winner.FilePath, f.C.Chain[^1].Record), f => f.C);
        Log.Info($"Records: compared {todo.Count:N0}, reused {found.Count - todo.Count:N0} after {sw.ElapsedMilliseconds} ms");
        return new(found.Select(f => f.C).OrderByDescending(c => c.Severity).ThenBy(c => c.Type).ThenBy(c => c.EditorId).ToList(), bad, vanilla);
    }

    /// <summary>Copies the earlier result when every plugin in the chain is the same file at the same position in the chain.</summary>
    private static bool Reuse(RecordConflict c, Dictionary<(string, int), RecordConflict> last)
    {
        if (!last.TryGetValue((c.Winner.FilePath, c.Chain[^1].Record), out var old) || old.Chain.Count != c.Chain.Count) return false;
        for (int i = 0; i < c.Chain.Count; i++)
        {
            var (p, r) = c.Chain[i]; var (q, s) = old.Chain[i];
            if (r != s || p.Size != q.Size || p.Modified != q.Modified || p.IsOfficial != q.IsOfficial || !p.FilePath.Equals(q.FilePath, StringComparison.OrdinalIgnoreCase)) return false;
            // Texts of localized mods live in separate files that can change on their own.
            if (!p.IsOfficial && p.Header?.Flags.HasFlag(PluginFlags.Localized) == true) return false;
        }
        c.EditorId = old.EditorId; c.Name = old.Name; c.Kind = old.Kind; c.Severity = old.Severity; c.Explanation = old.Explanation;
        c.Lost = old.Lost.Count == 0 ? [] : old.Lost.Select(l => l with { Loser = c.Chain.First(x => x.Plugin.FilePath.Equals(l.Loser.FilePath, StringComparison.OrdinalIgnoreCase)).Plugin }).ToList();
        return true;
    }

    public IReadOnlyList<DecodedRecord> DecodeChain(RecordConflict c) =>
        c.Chain.Select(x => decoder.Decode(x.Plugin, Index(x.Plugin), [x.Record])[x.Record]).ToList();

    internal static void Classify(RecordConflict c, IReadOnlyList<DecodedRecord> v)
    {
        var win = v[^1]; c.EditorId = v.Select(x => x.EditorId).LastOrDefault(x => x.Length > 0) ?? ""; c.Name = win.Name;
        if (v.FirstOrDefault(x => x.Error is not null) is { } bad)
        {
            c.Incomplete = true; c.Kind = RecordConflictKind.Conflict; c.Severity = Severity.Warning;
            c.Explanation = $"Part of this record could not be decoded, so the result is incomplete: {bad.Error}"; 
        }
        // The last official version is the baseline; otherwise the plugin that created the record.
        int b = 0; for (int i = 0; i < v.Count; i++) if (c.Chain[i].Plugin.IsOfficial) b = i;
        var basis = Map(v[b]); var winner = Map(win); var lost = new List<LostChange>(); bool anyEdit = false;
        if (win.Deleted && v.Count - b > 2 && Enumerable.Range(b + 1, v.Count - b - 2).Any(i => !v[i].Deleted && Differs(Map(v[i]), basis)))
        {
            c.Kind = RecordConflictKind.Critical; c.Severity = Severity.Critical;
            c.Explanation = $"{c.Winner.Name} deletes a record that an earlier plugin edits. Anything relying on it can break or crash the game."; return;
        }
        for (int i = b + 1; i < v.Count - 1; i++)
        {
            var loser = c.Chain[i].Plugin; var mine = Map(v[i]);
            foreach (var f in mine.Keys.Union(basis.Keys))
            {
                var m = mine.GetValueOrDefault(f); var o = basis.GetValueOrDefault(f); var w = winner.GetValueOrDefault(f);
                if (Same(m, o)) continue;
                anyEdit = true;
                if (Same(m, w)) continue;
                string detail = "";
                if ((m?.Items ?? o?.Items ?? w?.Items) is not null)
                {
                    // Lists: only entries that this plugin added/removed and the winner does not honour count as lost.
                    var added = Minus(m?.Items, o?.Items); var removed = Minus(o?.Items, m?.Items);
                    var missing = Minus(added, w?.Items); var restored = removed.Where(x => w?.Items?.Contains(x) == true).ToList();
                    if (missing.Count == 0 && restored.Count == 0 && (added.Count > 0 || removed.Count > 0)) continue;
                    detail = string.Join("; ", new[] { missing.Count > 0 ? $"{missing.Count} added entr{(missing.Count == 1 ? "y" : "ies")} missing" : "", restored.Count > 0 ? $"{restored.Count} removed entr{(restored.Count == 1 ? "y" : "ies")} back" : "" }.Where(x => x.Length > 0));
                }
                else if (Same(w, o)) detail = "reverted to the original value";
                lost.Add(new(f, loser, m?.Text ?? "(absent)", w?.Text ?? "(absent)", Knows(c.Winner, loser), detail));
            }
        }
        c.Lost = lost;
        if (v.Any(x => x.Error is not null)) return;
        var real = lost.Where(l => !l.Acknowledged).ToList();
        if (real.Count > 0)
        {
            var losers = string.Join(", ", real.Select(l => l.Loser.Name).Distinct()); var fields = string.Join(", ", real.Select(l => l.Field).Distinct().Take(5));
            bool critical = c.Type == "NAVM" || real.Any(l => c.Type == "QUST" && (l.Field.StartsWith("Virtual Machine") || l.Field.StartsWith("Aliases") || l.Field.StartsWith("Stages")));
            c.Kind = critical ? RecordConflictKind.Critical : RecordConflictKind.Conflict; c.Severity = critical ? Severity.Critical : Severity.Warning;
            c.Explanation = $"{c.Winner.Name} loads last and discards changes made by {losers} ({fields}). " +
                (c.Type.StartsWith("LVL") ? "Leveled lists can be merged with a bashed or merged patch." : critical ? "This kind of loss often breaks quests or NPC pathing; look for a compatibility patch." : "Reorder the plugins to prefer the other version, or use a patch that combines both.");
        }
        else if (lost.Count > 0)
        {
            c.Kind = RecordConflictKind.Intentional; c.Severity = Severity.Info;
            c.Explanation = $"{c.Winner.Name} replaces values from {string.Join(", ", lost.Select(l => l.Loser.Name).Distinct())} but lists them as masters, so its author built on them deliberately.";
        }
        else if (!Differs(winner, basis) && !anyEdit)
        {
            c.Kind = RecordConflictKind.Identical; c.Severity = Severity.Ok; c.Explanation = "Every version of this record is identical; the override has no effect.";
        }
        else
        {
            c.Kind = RecordConflictKind.Harmless; c.Severity = c.MultiMod ? Severity.Info : Severity.Ok;
            c.Explanation = c.MultiMod ? "All earlier edits are present in the winning version. Nothing is lost." : $"{c.Winner.Name} intentionally changes the original game record. No other mod is affected.";
        }
    }
    private static bool Knows(PluginEntry w, PluginEntry l) => w.Masters.Contains(l.Name, StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, FieldValue> Map(DecodedRecord r) { var d = new Dictionary<string, FieldValue>(); foreach (var f in r.Fields) d.TryAdd(f.Name, f); return d; }
    private static bool Same(FieldValue? a, FieldValue? b) => string.Equals(a?.Text, b?.Text, StringComparison.Ordinal);
    private static bool Differs(Dictionary<string, FieldValue> a, Dictionary<string, FieldValue> b) => a.Keys.Union(b.Keys).Any(k => !Same(a.GetValueOrDefault(k), b.GetValueOrDefault(k)));
    private static List<string> Minus(IReadOnlyList<string>? a, IReadOnlyList<string>? b)
    {
        var r = new List<string>(); if (a is null) return r;
        var counts = new Dictionary<string, int>(); foreach (var x in b ?? []) counts[x] = counts.GetValueOrDefault(x) + 1;
        foreach (var x in a) if (counts.GetValueOrDefault(x) > 0) counts[x]--; else r.Add(x);
        return r;
    }
}
