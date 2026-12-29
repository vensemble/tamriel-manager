using System.Text.RegularExpressions;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;
using YamlDotNet.Serialization;

namespace TamrielManager.Core.Loot;

public sealed record LootFileRef(string Name, string? Condition, string? Display, string? Detail);
public sealed record LootMessage(string Type, string Text, string? Condition);
public sealed record LootDirty(uint Crc, string Util, int Itm, int Udr, int Nav);
public sealed class LootPlugin
{
    public string Name = ""; public Regex? Pattern; public string? Group; public List<LootFileRef> After = [], Req = [], Inc = []; public List<LootMessage> Messages = []; public List<LootDirty> Dirty = [];
}

/// <summary>
/// Reads LOOT's community masterlist (and the user's own LOOT userlist). There is no managed libloot binding, so metadata is
/// interpreted here and sorting is done by <see cref="LoadOrder.Sort"/>; results can differ from LOOT's overlap-based tie breaking.
/// </summary>
public sealed class Masterlist
{
    public const string DownloadUrl = "https://raw.githubusercontent.com/loot/skyrimse/v0.29/masterlist.yaml";
    public string Source { get; private init; } = ""; public DateTime Updated { get; private init; }
    private readonly Dictionary<string, LootPlugin> _exact = new(StringComparer.OrdinalIgnoreCase); private readonly List<LootPlugin> _regex = [];
    private readonly Dictionary<string, List<string>> _groupAfter = new(StringComparer.OrdinalIgnoreCase);
    public int PluginCount => _exact.Count + _regex.Count; public int GroupCount => _groupAfter.Count;

    public static string? FindLoot(string? configured)
    {
        var c = new List<string?> { configured }; var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); var la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        c.AddRange([Path.Combine(pf, "LOOT", "LOOT.exe"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LOOT", "LOOT.exe"), Path.Combine(la, "Programs", "LOOT", "LOOT.exe")]);
        return c.FirstOrDefault(p => p is not null && File.Exists(p));
    }
    public static Masterlist? TryLoad(AppPaths paths, string? lootExe)
    {
        var la = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOOT", "games");
        string[] dirs = ["Skyrim Special Edition", "SkyrimSE"]; var candidates = dirs.Select(d => Path.Combine(la, d, "masterlist.yaml")).Append(Path.Combine(paths.Loot, "masterlist.yaml"));
        var best = candidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault(); if (best is null) return null;
        try { return Load(best, dirs.Select(d => Path.Combine(la, d, "userlist.yaml")).FirstOrDefault(File.Exists)); }
        catch (Exception e) when (e is YamlDotNet.Core.YamlException or IOException or InvalidDataException) { Log.Error($"Masterlist {best} could not be read", e); return null; }
    }
    public static async Task DownloadAsync(AppPaths paths, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("TamrielManager");
        var text = await http.GetStringAsync(DownloadUrl, ct); var target = Path.Combine(paths.Loot, "masterlist.yaml"); var probe = target + ".new";
        await File.WriteAllTextAsync(probe, text, ct); _ = Load(probe, null); File.Move(probe, target, true); // only accept a list that parses
    }
    public static Masterlist Load(string file, string? userlist)
    {
        var m = new Masterlist { Source = file, Updated = File.GetLastWriteTime(file) };
        foreach (var f in new[] { file, userlist }.OfType<string>())
        {
            using var r = new StreamReader(f);
            // Anchors plus "<<" merge keys are used heavily by the masterlist.
            var y = new DeserializerBuilder().Build().Deserialize<object>(new YamlDotNet.Core.MergingParser(new YamlDotNet.Core.Parser(r)));
            if (y is not Dictionary<object, object> root) throw new InvalidDataException("Unexpected masterlist layout.");
            foreach (var g in L(root, "groups").OfType<Dictionary<object, object>>())
            { var n = S(g, "name")!; if (!m._groupAfter.TryGetValue(n, out var a)) m._groupAfter[n] = a = []; a.AddRange(L(g, "after").Select(x => x.ToString()!)); }
            foreach (var p in L(root, "plugins").OfType<Dictionary<object, object>>())
            {
                var name = S(p, "name"); if (name is null) continue;
                var e = new LootPlugin
                {
                    Name = name, Group = S(p, "group"), After = Refs(p, "after"), Req = Refs(p, "req"), Inc = Refs(p, "inc"),
                    Messages = L(p, "msg").OfType<Dictionary<object, object>>().Select(x => new LootMessage(S(x, "type") ?? "say", Text(x), S(x, "condition"))).ToList(),
                    Dirty = L(p, "dirty").OfType<Dictionary<object, object>>().Select(x => new LootDirty(ParseUInt(S(x, "crc")), S(x, "util") ?? "SSEEdit", I(x, "itm"), I(x, "udr"), I(x, "nav"))).ToList()
                };
                if (name.IndexOfAny(['\\', '*', '?', '|', ':']) >= 0)
                { try { e.Pattern = new Regex($"^(?:{name})$", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); m._regex.Add(e); } catch (ArgumentException) { Log.Warn($"Masterlist pattern skipped: {name}"); } }
                else if (m._exact.TryGetValue(name, out var old)) Merge(old, e); else m._exact[name] = e;
            }
        }
        return m;
    }
    private static void Merge(LootPlugin a, LootPlugin b) { a.Group = b.Group ?? a.Group; a.After.AddRange(b.After); a.Req.AddRange(b.Req); a.Inc.AddRange(b.Inc); a.Messages.AddRange(b.Messages); a.Dirty.AddRange(b.Dirty); }
    private static IEnumerable<object> L(Dictionary<object, object> d, string k) => d.TryGetValue(k, out var v) && v is List<object> l ? l : [];
    private static string? S(Dictionary<object, object> d, string k) => d.TryGetValue(k, out var v) ? v as string : null;
    private static int I(Dictionary<object, object> d, string k) => int.TryParse(S(d, k), out var i) ? i : 0;
    private static uint ParseUInt(string? s) => s is not null && s.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s[2..], System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : uint.TryParse(s, out v) ? v : 0;
    private static List<LootFileRef> Refs(Dictionary<object, object> d, string k) => L(d, k).Select(x => x is Dictionary<object, object> o ? new LootFileRef(S(o, "name") ?? "", S(o, "condition"), S(o, "display"), o.ContainsKey("detail") ? Localised(o["detail"]) : null) : new LootFileRef(x.ToString()!, null, null, null)).ToList();
    private static string Localised(object? c) => c switch
    {
        string s => s,
        List<object> l => (l.OfType<Dictionary<object, object>>().FirstOrDefault(x => S(x, "lang") == "en") ?? l.OfType<Dictionary<object, object>>().FirstOrDefault()) is { } e ? S(e, "text") ?? "" : "", _ => ""
    };
    private static string Text(Dictionary<object, object> m)
    {
        var t = Localised(m.GetValueOrDefault("content")); var subs = L(m, "subs").Select(x => x.ToString()).ToArray();
        for (int i = 0; i < subs.Length; i++) t = t.Replace($"{{{i}}}", subs[i]).Replace($"%{i + 1}%", subs[i]);
        return t;
    }

    public LootPlugin? Get(string plugin)
    {
        _exact.TryGetValue(plugin, out var e); LootPlugin? r = null;
        foreach (var x in _regex) { try { if (!x.Pattern!.IsMatch(plugin)) continue; } catch (RegexMatchTimeoutException) { continue; } r ??= new LootPlugin { Name = plugin }; Merge(r, x); }
        if (r is null) return e; if (e is not null) Merge(r, e); return r;
    }

    /// <summary>Explicit "after" rules first, then group order (transitive, routed through every group in between).</summary>
    public IEnumerable<OrderRule> Rules(IReadOnlyList<PluginEntry> plugins, ConditionEvaluator eval)
    {
        var meta = plugins.ToDictionary(p => p.Name, p => Get(p.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var p in plugins) if (meta[p.Name] is { } m)
        {
            foreach (var r in m.Req.Where(r => LoadOrder.IsPluginFile(r.Name) && eval.Check(r.Condition) != false)) yield return new(r.Name, p.Name, "LOOT requirement");
            foreach (var a in m.After.Where(a => eval.Check(a.Condition) != false)) yield return new(a.Name, p.Name, "LOOT load-after rule");
        }
        var byGroup = plugins.GroupBy(p => meta[p.Name]?.Group ?? "default", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(p => p.Name).ToList(), StringComparer.OrdinalIgnoreCase);
        foreach (var (g, members) in byGroup)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var q = new Queue<string>(_groupAfter.GetValueOrDefault(g) ?? []);
            while (q.TryDequeue(out var prev))
            {
                if (!seen.Add(prev)) continue;
                if (byGroup.TryGetValue(prev, out var earlier)) foreach (var a in earlier) foreach (var b in members) yield return new(a, b, $"LOOT group {prev} → {g}");
                foreach (var n in _groupAfter.GetValueOrDefault(prev) ?? []) q.Enqueue(n);
            }
        }
    }
}

/// <summary>Evaluates LOOT condition strings. Returns null ("unknown") instead of guessing when a function is not supported.</summary>
public sealed class ConditionEvaluator(GameInstall game, IReadOnlyDictionary<string, string> files, IReadOnlyList<PluginEntry> plugins)
{
    private readonly Dictionary<string, bool?> _cache = [];
    private readonly Dictionary<string, PluginEntry> _plugins = plugins.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
    private static readonly Regex Token = new("\\s*(\\(|\\)|and\\b|or\\b|not\\b|[a-z_]+(?=\\()|\"[^\"]*\"|,|==|!=|<=|>=|<|>|[0-9A-Fa-f]+)", RegexOptions.Compiled);

    public bool? Check(string? c)
    {
        if (string.IsNullOrWhiteSpace(c)) return true; if (_cache.TryGetValue(c, out var v)) return v;
        try { var t = new List<string>(); int i = 0; while (i < c.TrimEnd().Length) { var m = Token.Match(c, i); if (!m.Success || m.Index != i) throw new FormatException(); t.Add(m.Groups[1].Value); i += m.Length; } int p = 0; v = Or(t, ref p); if (p != t.Count) v = null; }
        catch (Exception e) when (e is FormatException or ArgumentException or RegexMatchTimeoutException or IOException or UnauthorizedAccessException) { v = null; }
        return _cache[c] = v;
    }
    private bool? Or(List<string> t, ref int p) { var v = And(t, ref p); while (p < t.Count && t[p] == "or") { p++; v |= And(t, ref p); } return v; }
    private bool? And(List<string> t, ref int p) { var v = Not(t, ref p); while (p < t.Count && t[p] == "and") { p++; v &= Not(t, ref p); } return v; }
    private bool? Not(List<string> t, ref int p)
    {
        if (p >= t.Count) throw new FormatException();
        if (t[p] == "not") { p++; return !Not(t, ref p); }
        if (t[p] == "(") { p++; var v = Or(t, ref p); if (p >= t.Count || t[p++] != ")") throw new FormatException(); return v; }
        var fn = t[p++]; if (p >= t.Count || t[p++] != "(") throw new FormatException(); var a = new List<string>();
        while (p < t.Count && t[p] != ")") { if (t[p] != ",") a.Add(t[p].Trim('"')); p++; }
        p++; return Call(fn, a);
    }
    private string? Find(string f)
    {
        f = f.Replace('/', '\\');
        if (f.StartsWith("..\\")) { var full = Path.GetFullPath(Path.Combine(game.DataPath, f)); return full.StartsWith(game.RootPath, StringComparison.OrdinalIgnoreCase) && File.Exists(full) ? full : null; }
        return files.GetValueOrDefault(f);
    }
    private int Count(string rx, IEnumerable<string> names) { var r = new Regex($"^(?:{rx.Replace("/", @"\\")})$", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(500)); return names.Count(r.IsMatch); }
    private bool IsRx(string s) => s.IndexOfAny(['*', '?', '|', '\\', ':']) >= 0;
    private bool? Call(string fn, List<string> a) => fn switch
    {
        "file" => IsRx(a[0]) ? Count(a[0], files.Keys) > 0 : Find(a[0]) is not null || a[0].TrimEnd('/') is var d && files.Keys.Any(k => k.StartsWith(d.Replace('/', '\\') + "\\", StringComparison.OrdinalIgnoreCase)),
        "active" => IsRx(a[0]) ? Count(a[0], _plugins.Values.Where(p => p.Active).Select(p => p.Name)) > 0 : _plugins.TryGetValue(a[0], out var p) && p.Active,
        "many" => Count(a[0], files.Keys) > 1, "many_active" => Count(a[0], _plugins.Values.Where(p => p.Active).Select(p => p.Name)) > 1,
        "is_master" => _plugins.TryGetValue(a[0], out var m) && m.IsMaster, "readable" => true,
        "checksum" => Find(a[0]) is { } f && Crc32.OfFile(f) == Convert.ToUInt32(a[1], 16),
        "version" or "product_version" => CompareVersion(fn, a), _ => null
    };
    private bool? CompareVersion(string fn, List<string> a)
    {
        var f = Find(a[0]); if (f is null) return a[2] is "!=" or "<" or "<=";
        string text;
        if (Path.GetExtension(f).ToLowerInvariant() is ".exe" or ".dll") { var i = System.Diagnostics.FileVersionInfo.GetVersionInfo(f); text = fn == "version" ? $"{i.FileMajorPart}.{i.FileMinorPart}.{i.FileBuildPart}.{i.FilePrivatePart}" : $"{i.ProductMajorPart}.{i.ProductMinorPart}.{i.ProductBuildPart}.{i.ProductPrivatePart}"; }
        else if (_plugins.TryGetValue(a[0], out var p) && Regex.Match(p.Header?.Description ?? "", @"(?:version|ver|v)?[:\s]*(\d+(?:\.\d+)+)", RegexOptions.IgnoreCase) is { Success: true } m) text = m.Groups[1].Value;
        else return null;
        int c = Cmp(text, a[1]); return a[2] switch { "==" => c == 0, "!=" => c != 0, "<" => c < 0, ">" => c > 0, "<=" => c <= 0, ">=" => c >= 0, _ => null };
    }
    private static int Cmp(string a, string b)
    {
        var x = Regex.Matches(a, @"\d+").Select(m => long.Parse(m.Value)).ToList(); var y = Regex.Matches(b, @"\d+").Select(m => long.Parse(m.Value)).ToList();
        for (int i = 0; i < Math.Max(x.Count, y.Count); i++) { var c = (i < x.Count ? x[i] : 0).CompareTo(i < y.Count ? y[i] : 0); if (c != 0) return c; }
        return 0;
    }
}

public static class Crc32
{
    private static readonly uint[][] T = Make();
    private static uint[][] Make()
    {
        var t = new uint[8][]; for (int k = 0; k < 8; k++) t[k] = new uint[256];
        for (uint i = 0; i < 256; i++) { var c = i; for (int j = 0; j < 8; j++) c = (c & 1) != 0 ? 0xEDB88320 ^ c >> 1 : c >> 1; t[0][i] = c; }
        for (int i = 0; i < 256; i++) for (int k = 1; k < 8; k++) t[k][i] = t[0][t[k - 1][i] & 0xFF] ^ t[k - 1][i] >> 8;
        return t;
    }
    public static uint Of(ReadOnlySpan<byte> d, uint crc = 0)
    {
        crc = ~crc;
        while (d.Length >= 8) { crc ^= BitConverter.ToUInt32(d); var hi = BitConverter.ToUInt32(d[4..]); crc = T[7][crc & 0xFF] ^ T[6][crc >> 8 & 0xFF] ^ T[5][crc >> 16 & 0xFF] ^ T[4][crc >> 24] ^ T[3][hi & 0xFF] ^ T[2][hi >> 8 & 0xFF] ^ T[1][hi >> 16 & 0xFF] ^ T[0][hi >> 24]; d = d[8..]; }
        foreach (var b in d) crc = T[0][(crc ^ b) & 0xFF] ^ crc >> 8;
        return ~crc;
    }
    public static uint OfFile(string p) { using var f = new FileStream(p, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); var b = new byte[1 << 17]; uint c = 0; int n; while ((n = f.Read(b)) > 0) c = Of(b.AsSpan(0, n), c); return c; }
}
