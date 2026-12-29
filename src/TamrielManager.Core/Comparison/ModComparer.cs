using TamrielManager.Core.Archives;
using TamrielManager.Core.Conflicts;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Records;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.Core.Comparison;

public enum CompareState { OnlyInOne, Identical, Different }
public sealed record CompareRow(string Path, CompareState State, IReadOnlyList<FileProvider?> Versions)
{
    public string TypeText => FileTypes.Describe(Path); public string Presence => string.Join(", ", Versions.OfType<FileProvider>().Select(v => v.Mod.Name).Distinct());
    public string Sizes => string.Join("  /  ", Versions.Select(v => v is null ? "—" : $"{v.Size:N0}"));
    public string StateText => State switch { CompareState.OnlyInOne => "Only in one", CompareState.Identical => "Identical", _ => "Different" };
}
public sealed record RecordCompareRow(string FormKey, string Type, string EditorId, bool Same, string Summary, IReadOnlyList<(string Plugin, DecodedRecord Record)> Versions);
public sealed record DiffLine(char Kind, string Left, string Right);

public static class ModComparer
{
    /// <summary>Compares mods regardless of whether they are enabled. Each mod contributes its own effective file (loose beats archive).</summary>
    public static IReadOnlyList<CompareRow> Files(ModSession s, IReadOnlyList<ModEntry> mods, CancellationToken ct = default)
    {
        var map = new Dictionary<string, FileProvider?[]>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < mods.Count; i++)
        {
            var m = mods[i]; var sources = m.Files.Where(f => !f.RelativePath.Contains('\\') && Path.GetExtension(f.RelativePath).ToLowerInvariant() is ".bsa" or ".ba2").Select(f => new FileSource { Mod = m, ArchivePath = Path.Combine(m.RootPath, f.RelativePath) }).Append(new FileSource { Mod = m });
            foreach (var src in sources)
                try { foreach (var f in s.FileEngine.FilesOf(src)) (map.TryGetValue(f.Path, out var a) ? a : map[f.Path] = new FileProvider?[mods.Count])[i] = f; }
                catch (Exception e) when (e is IOException or InvalidDataException) { Infrastructure.Log.Warn($"Comparison skipped {src.Label}: {e.Message}"); }
        }
        return map.AsParallel().WithCancellation(ct).WithDegreeOfParallelism(4).Select(kv =>
        {
            var v = kv.Value.OfType<FileProvider>().ToList();
            return new CompareRow(kv.Key, v.Count < 2 ? CompareState.OnlyInOne : v.Skip(1).All(x => s.FileEngine.Identical(v[0], x)) ? CompareState.Identical : CompareState.Different, kv.Value);
        }).OrderBy(r => r.State == CompareState.Different ? 0 : r.State == CompareState.Identical ? 1 : 2).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Records that plugins from at least two of the mods both contain.</summary>
    public static IReadOnlyList<RecordCompareRow> Records(ModSession s, IReadOnlyList<ModEntry> mods, CancellationToken ct = default)
    {
        var plugins = new List<(PluginEntry P, RecordIndex Ix)>();
        foreach (var m in mods) foreach (var f in m.Files.Where(f => !f.RelativePath.Contains('\\') && LoadOrder.IsPluginFile(f.RelativePath)))
        {
            var path = Path.Combine(m.RootPath, f.RelativePath);
            try { var p = new PluginEntry { Name = f.RelativePath, FilePath = path, Owner = m, Header = PluginHeader.Read(path), Size = f.Size, Modified = f.ModifiedUtc }; plugins.Add((p, s.RecordEngine.Index(p, ct))); }
            catch (Exception e) when (e is IOException or InvalidDataException) { Infrastructure.Log.Warn($"Comparison skipped {path}: {e.Message}"); }
        }
        var map = new Dictionary<string, List<(int P, int R)>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < plugins.Count; i++) for (int r = 0; r < plugins[i].Ix.Records.Length; r++)
        { var k = RecordDecoder.FormKeyText(plugins[i].Ix.Records[r].FormId, plugins[i].Ix.Header.Masters, plugins[i].P.Name); (map.TryGetValue(k, out var l) ? l : map[k] = new(1)).Add((i, r)); }
        var shared = map.Where(kv => kv.Value.Select(x => plugins[x.P].P.Owner.Id).Distinct().Count() > 1).ToList(); if (shared.Count == 0) return [];
        var dec = shared.SelectMany(kv => kv.Value).GroupBy(x => x.P, x => x.R).ToDictionary(g => g.Key, g => s.Decoder.Decode(plugins[g.Key].P, plugins[g.Key].Ix, g.Distinct(), ct));
        return shared.Select(kv =>
        {
            var v = kv.Value.Select(x => (plugins[x.P].P.Name, dec[x.P][x.R])).ToList(); var fields = v.SelectMany(x => x.Item2.Fields.Select(f => f.Name)).Distinct();
            var diff = fields.Where(f => v.Select(x => x.Item2.Fields.FirstOrDefault(y => y.Name == f)?.Text).Distinct().Count() > 1).ToList(); var first = kv.Value[0];
            return new RecordCompareRow(kv.Key, RecordTypes.Name(plugins[first.P].Ix.Records[first.R].TypeName), v[0].Item2.EditorId, diff.Count == 0, diff.Count == 0 ? "Identical" : "Differs in: " + string.Join(", ", diff.Take(6)) + (diff.Count > 6 ? $" and {diff.Count - 6} more" : ""), v);
        }).OrderBy(r => r.Same).ThenBy(r => r.Type).ToList();
    }

    /// <summary>Line diff (LCS after trimming the common prefix/suffix). Falls back to pairing lines for very large inputs.</summary>
    public static IReadOnlyList<DiffLine> Text(string left, string right)
    {
        var a = left.Split('\n').Select(x => x.TrimEnd('\r')).ToArray(); var b = right.Split('\n').Select(x => x.TrimEnd('\r')).ToArray(); int p = 0, q = 0;
        while (p < a.Length && p < b.Length && a[p] == b[p]) p++; while (q < a.Length - p && q < b.Length - p && a[^(q + 1)] == b[^(q + 1)]) q++;
        var r = a.Take(p).Select(x => new DiffLine(' ', x, x)).ToList(); int n = a.Length - p - q, m = b.Length - p - q;
        if ((long)n * m > 16_000_000) { for (int i = 0; i < Math.Max(n, m); i++) r.Add(new('~', i < n ? a[p + i] : "", i < m ? b[p + i] : "")); }
        else
        {
            var l = new int[n + 1, m + 1]; for (int i = n - 1; i >= 0; i--) for (int j = m - 1; j >= 0; j--) l[i, j] = a[p + i] == b[p + j] ? l[i + 1, j + 1] + 1 : Math.Max(l[i + 1, j], l[i, j + 1]);
            int x = 0, y = 0; while (x < n || y < m) if (x < n && y < m && a[p + x] == b[p + y]) { r.Add(new(' ', a[p + x], b[p + y])); x++; y++; } else if (y >= m || x < n && l[x + 1, y] >= l[x, y + 1]) r.Add(new('-', a[p + x++], "")); else r.Add(new('+', "", b[p + y++]));
        }
        r.AddRange(a.Skip(a.Length - q).Select(x => new DiffLine(' ', x, x))); return r;
    }
}
