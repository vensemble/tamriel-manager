using System.Text;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;

namespace TamrielManager.Core.Plugins;

public enum LoadOrderIssueKind { MissingMaster, InactiveMaster, MasterLoadsLater, NonMasterBeforeMaster, Cycle, FullLimit, LightLimit, Unreadable }
public sealed record LoadOrderIssue(LoadOrderIssueKind Kind, string Plugin, string? Other, string Message);

/// <summary>An "earlier must load before later" rule with a human readable origin.</summary>
public sealed record OrderRule(string Earlier, string Later, string Reason);
public sealed record SortResult(IReadOnlyList<string> Order, IReadOnlyList<string> Warnings);

public static class LoadOrder
{
    public const int MaxFull = 254, MaxLight = 4096;
    public static readonly string[] BaseMasters = ["Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"];
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

    public static bool IsPluginFile(string n) => Path.GetExtension(n).ToLowerInvariant() is ".esp" or ".esm" or ".esl";

    /// <summary>Order in which the engine loads official content before anything in plugins.txt.</summary>
    public static IReadOnlyList<string> ImplicitOrder(GameInstall game)
    {
        var l = BaseMasters.ToList();
        // _ResourcePack.esl ships with the 1.6.1130+ runtime and is loaded without being listed in Skyrim.ccc.
        if (!game.CccPlugins.Contains("_ResourcePack.esl", Ci)) l.Add("_ResourcePack.esl");
        l.AddRange(game.CccPlugins);
        return l.Distinct(Ci).ToList();
    }

    public static List<(string Name, bool Active)> ReadPluginsTxt(string path)
    {
        var r = new List<(string, bool)>(); var seen = new HashSet<string>(Ci);
        if (!File.Exists(path)) return r;
        foreach (var raw in File.ReadLines(path, Encoding.UTF8))
        {
            var l = raw.Trim(); if (l.Length == 0 || l[0] == '#') continue;
            var on = l[0] == '*'; if (on) l = l[1..].Trim();
            if (seen.Add(l)) r.Add((l, on));
        }
        return r;
    }

    public static string FormatPluginsTxt(IEnumerable<PluginEntry> ordered)
    {
        var sb = new StringBuilder("# This file is used by Skyrim to keep track of your downloaded content.\r\n# Please do not modify this file.\r\n");
        foreach (var p in ordered.Where(p => !p.IsImplicit)) sb.Append(p.Active ? "*" : "").Append(p.Name).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>Arranges discovered plugins: implicit content, then masters, then the rest; list order is kept within each block.</summary>
    public static List<PluginEntry> Arrange(IEnumerable<PluginEntry> found, IReadOnlyList<string> implicitOrder, IReadOnlyList<string> listed)
    {
        var imp = Rank(implicitOrder); var lst = Rank(listed);
        return found.OrderBy(p => p.IsImplicit ? 0 : p.IsMaster ? 1 : 2)
            .ThenBy(p => p.IsImplicit ? imp.GetValueOrDefault(p.Name, int.MaxValue) : lst.GetValueOrDefault(p.Name, int.MaxValue))
            .ThenBy(p => p.Modified).ThenBy(p => p.Name, Ci).ToList();
    }
    private static Dictionary<string, int> Rank(IReadOnlyList<string> l)
    { var d = new Dictionary<string, int>(Ci); for (int i = 0; i < l.Count; i++) d.TryAdd(l[i], i); return d; }

    public static void AssignIndices(IReadOnlyList<PluginEntry> order)
    {
        int full = 0, light = 0;
        for (int i = 0; i < order.Count; i++)
        {
            var p = order[i]; p.LoadIndex = i;
            p.IndexText = !p.Active ? "" : p.IsLight ? $"FE:{light++:X3}" : $"{full++:X2}";
        }
    }

    public static IReadOnlyList<LoadOrderIssue> Validate(IReadOnlyList<PluginEntry> order)
    {
        var issues = new List<LoadOrderIssue>(); var pos = new Dictionary<string, int>(Ci);
        for (int i = 0; i < order.Count; i++) pos.TryAdd(order[i].Name, i);
        bool seenNonMaster = false;
        for (int i = 0; i < order.Count; i++)
        {
            var p = order[i];
            if (p.ParseError is not null) issues.Add(new(LoadOrderIssueKind.Unreadable, p.Name, null, p.ParseError));
            if (!p.IsMaster) seenNonMaster = true;
            else if (seenNonMaster) issues.Add(new(LoadOrderIssueKind.NonMasterBeforeMaster, p.Name, null, "Master plugins must load before all regular plugins."));
            if (!p.Active) continue;
            foreach (var m in p.Masters)
            {
                if (!pos.TryGetValue(m, out var mi)) issues.Add(new(LoadOrderIssueKind.MissingMaster, p.Name, m, $"{p.Name} requires {m}, which is not installed. The game will crash on startup."));
                else if (!order[mi].Active) issues.Add(new(LoadOrderIssueKind.InactiveMaster, p.Name, m, $"{p.Name} requires {m}, which is installed but not active."));
                else if (mi > i) issues.Add(new(LoadOrderIssueKind.MasterLoadsLater, p.Name, m, $"{p.Name} loads before its master {m}."));
            }
        }
        foreach (var c in FindCycles(order)) issues.Add(new(LoadOrderIssueKind.Cycle, c[0], c[^1], "Circular master dependency: " + string.Join(" → ", c.Append(c[0]))));
        int full = order.Count(p => p.Active && !p.IsLight), light = order.Count(p => p.Active && p.IsLight);
        if (full > MaxFull) issues.Add(new(LoadOrderIssueKind.FullLimit, "", null, $"{full} full plugins are active; the engine supports {MaxFull}."));
        if (light > MaxLight) issues.Add(new(LoadOrderIssueKind.LightLimit, "", null, $"{light} light plugins are active; the engine supports {MaxLight}."));
        return issues;
    }

    /// <summary>Tarjan's strongly connected components over the master graph; iterative so depth is unbounded.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> FindCycles(IReadOnlyList<PluginEntry> plugins)
    {
        var byName = new Dictionary<string, PluginEntry>(Ci); foreach (var p in plugins) byName.TryAdd(p.Name, p);
        return Scc(byName.Keys.ToList(), n => byName[n].Masters.Where(byName.ContainsKey));
    }
    private static List<IReadOnlyList<string>> Scc(IReadOnlyList<string> nodes, Func<string, IEnumerable<string>> next)
    {
        var idx = new Dictionary<string, int>(Ci); var low = new Dictionary<string, int>(Ci); var on = new HashSet<string>(Ci);
        var st = new Stack<string>(); var res = new List<IReadOnlyList<string>>(); int c = 0;
        foreach (var root in nodes)
        {
            if (idx.ContainsKey(root)) continue;
            var work = new Stack<(string, IEnumerator<string>)>(); Push(root);
            while (work.Count > 0)
            {
                var (v, e) = work.Peek();
                if (e.MoveNext())
                {
                    var w = e.Current;
                    if (!idx.ContainsKey(w)) Push(w); else if (on.Contains(w)) low[v] = Math.Min(low[v], idx[w]);
                    continue;
                }
                work.Pop(); if (work.Count > 0) { var u = work.Peek().Item1; low[u] = Math.Min(low[u], low[v]); }
                if (low[v] != idx[v]) continue;
                var comp = new List<string>(); string x; do { x = st.Pop(); on.Remove(x); comp.Add(x); } while (!Ci.Equals(x, v));
                if (comp.Count > 1 || next(v).Contains(v, Ci)) res.Add(comp);
            }
            void Push(string v) { idx[v] = low[v] = c++; st.Push(v); on.Add(v); work.Push((v, next(v).GetEnumerator())); }
        }
        return res;
    }

    /// <summary>
    /// Stable topological sort. Hard rules (masters, master block) are always honoured; a soft rule that would create
    /// a cycle is dropped and reported, so the result is always a valid order whenever the masters themselves are acyclic.
    /// </summary>
    public static SortResult Sort(IReadOnlyList<PluginEntry> current, IEnumerable<OrderRule> softRules)
    {
        var warnings = new List<string>(); var result = new List<string>();
        var rules = softRules.ToList();
        var allPos = Rank(current.Select(p => p.Name).ToList());
        result.AddRange(current.Where(p => p.IsImplicit).Select(p => p.Name));
        foreach (var block in new[] { current.Where(p => !p.IsImplicit && p.IsMaster), current.Where(p => !p.IsImplicit && !p.IsMaster) })
        {
            var items = block.ToList(); var pos = Rank(items.Select(p => p.Name).ToList());
            var after = items.Select(_ => new HashSet<int>()).ToArray(); // after[i] = successors of i
            foreach (var p in items) foreach (var m in p.Masters)
                if (pos.TryGetValue(m, out var a) && a != pos[p.Name] && !Reaches(after, pos[p.Name], a)) after[a].Add(pos[p.Name]);
                else if (pos.ContainsKey(m)) warnings.Add($"Circular master dependency between {p.Name} and {m} was ignored.");
            foreach (var r in rules)
            {
                if (!pos.TryGetValue(r.Earlier, out var a) || !pos.TryGetValue(r.Later, out var b) || a == b)
                {
                    continue; // different blocks: the master block already decides the order
                }
                if (Reaches(after, b, a)) warnings.Add($"Rule ignored because it would create a cycle: {r.Earlier} before {r.Later} ({r.Reason}).");
                else after[a].Add(b);
            }
            var indeg = new int[items.Count]; foreach (var s in after) foreach (var t in s) indeg[t]++;
            var ready = new PriorityQueue<int, int>(); for (int i = 0; i < indeg.Length; i++) if (indeg[i] == 0) ready.Enqueue(i, i);
            while (ready.TryDequeue(out var i, out _)) { result.Add(items[i].Name); foreach (var t in after[i]) if (--indeg[t] == 0) ready.Enqueue(t, t); }
        }
        return new(result, warnings.Distinct().ToList());
    }
    private static bool Reaches(HashSet<int>[] g, int from, int to)
    {
        if (from == to) return true; var seen = new HashSet<int> { from }; var q = new Stack<int>(); q.Push(from);
        while (q.Count > 0) foreach (var n in g[q.Pop()]) { if (n == to) return true; if (seen.Add(n)) q.Push(n); }
        return false;
    }

    /// <summary>Returns the reason a move would be illegal, or null when the proposed order respects engine rules.</summary>
    public static string? CheckMove(IReadOnlyList<PluginEntry> proposed, IReadOnlyCollection<PluginEntry> moved)
    {
        var pos = Rank(proposed.Select(p => p.Name).ToList()); int stage = 0;
        foreach (var p in proposed)
        {
            int s = p.IsImplicit ? 0 : p.IsMaster ? 1 : 2;
            if (s < stage) return p.IsImplicit || moved.Any(m => m.IsImplicit) ? "Official content has a fixed position decided by the game." : "Master plugins always load before regular plugins.";
            stage = s;
        }
        foreach (var p in proposed) foreach (var m in p.Masters)
            if (pos.TryGetValue(m, out var mi) && mi > pos[p.Name] && moved.Any(x => Ci.Equals(x.Name, p.Name) || Ci.Equals(x.Name, m)))
                return $"{p.Name} depends on {m} and must stay below it.";
        return null;
    }
}
