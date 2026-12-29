using System.Buffers.Binary;
using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text;
using Loqui;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Noggog;
using TamrielManager.Core.Plugins;

namespace TamrielManager.Core.Records;

/// <summary>A decoded field. <c>Items</c> is set for list-like fields so additions/removals can be compared individually.</summary>
public sealed record FieldValue(string Name, string Text, IReadOnlyList<string>? Items = null);

public sealed class DecodedRecord
{
    public required string FormKey { get; init; }
    public required string EditorId { get; init; }
    public required string Name { get; init; }
    public required bool Deleted { get; init; }
    public required IReadOnlyList<FieldValue> Fields { get; init; }
    public string? Error { get; init; }
}

/// <summary>
/// Decodes selected records with Mutagen without walking the whole plugin. The wanted records are copied verbatim into a
/// tiny in-memory plugin that keeps the original TES4 header (and therefore the original master list), which Mutagen then
/// parses normally. The tiny plugin goes through a private temp folder because Mutagen only resolves localised strings
/// (.strings tables, loose or in archives) for plugins opened by path.
/// </summary>
public sealed class RecordDecoder(string dataPath, Language language)
{
    private const int BatchBytes = 24 * 1024 * 1024;
    private static readonly HashSet<string> Placed = ["REFR", "ACHR", "PGRE", "PHZD", "PMIS", "PARW", "PBEA", "PFLA", "PCON", "PBAR"];

    /// <summary>
    /// Decodes records of many plugins. Byte-identical copies in plugins with the same master list share one result, which
    /// saves most of the work for mods that carry unchanged records. Two cases are never shared: localised plugins, whose text
    /// lives elsewhere, and records that mention their own plugin, where equal bytes mean different records.
    /// </summary>
    public Dictionary<(int Plugin, int Record), DecodedRecord> DecodeMany(IReadOnlyList<(int Id, PluginEntry Plugin, RecordIndex Index, int[] Records)> work, ParallelOptions po)
    {
        var first = new ConcurrentDictionary<(string, uint, string), (int P, int R)>(); var copyOf = new ConcurrentDictionary<(int P, int R), (int P, int R)>(); var done = new ConcurrentDictionary<(int, int), DecodedRecord>(); var ct = po.CancellationToken;
        Parallel.ForEach(work.Where(w => !w.Index.Header.Flags.HasFlag(PluginFlags.Localized)), po, w =>
        {
            using var fs = new FileStream(w.Plugin.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16); var masters = string.Join('|', w.Index.Header.Masters).ToLowerInvariant(); byte[] buf = new byte[4096];
            foreach (var i in w.Records.OrderBy(i => w.Index.Records[i].Offset))
            {
                ct.ThrowIfCancellationRequested(); var r = w.Index.Records[i]; int n = 24 + (int)r.Size; if (buf.Length < n) buf = new byte[n * 2]; fs.Position = r.Offset; fs.ReadExactly(buf, 0, n);
                buf.AsSpan(16, 4).Clear(); buf.AsSpan(22, 2).Clear(); // editor bookkeeping (timestamp, version control), never shown
                var key = (masters, r.FormId, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(buf.AsSpan(0, n)))); var owner = first.GetOrAdd(key, (w.Id, i)); if (owner != (w.Id, i)) copyOf[(w.Id, i)] = owner;
            }
        });
        void Run(Func<(int, int), bool> wanted) => Parallel.ForEach(work, po, w => { var ids = w.Records.Where(r => wanted((w.Id, r))).ToList(); if (ids.Count > 0) foreach (var (r, d) in Decode(w.Plugin, w.Index, ids, ct)) done[(w.Id, r)] = d; });
        Run(k => !copyOf.ContainsKey(k)); var names = work.ToDictionary(w => w.Id, w => w.Plugin.Name);
        var own = first.Values.Where(k => done[k] is var d && (d.Error is not null || d.Fields.Any(f => f.Text.Contains(names[k.P], StringComparison.OrdinalIgnoreCase) || f.Text.Contains("values, hash")))).ToHashSet();
        Run(k => copyOf.TryGetValue(k, out var o) && own.Contains(o)); foreach (var (k, o) in copyOf) if (!own.Contains(o)) done[k] = done[o];
        return new(done);
    }

    public Dictionary<int, DecodedRecord> Decode(PluginEntry plugin, RecordIndex index, IEnumerable<int> wanted, CancellationToken ct = default)
    {
        var result = new Dictionary<int, DecodedRecord>();
        using var fs = new FileStream(plugin.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var batch = new List<(int Id, RecordInfo Info, byte[] Bytes)>(); long bytes = 0;
        foreach (var i in wanted.OrderBy(i => index.Records[i].Offset))
        {
            ct.ThrowIfCancellationRequested();
            var r = index.Records[i]; var b = new byte[24 + r.Size];
            fs.Position = r.Offset; fs.ReadExactly(b);
            batch.Add((i, r, b)); bytes += b.Length;
            if (bytes > BatchBytes || batch.Count >= 4000) { Flush(); }
        }
        Flush();
        return result;

        void Flush()
        {
            if (batch.Count > 0) DecodeBatch(plugin, index, batch, result);
            batch.Clear(); bytes = 0;
        }
    }

    private void DecodeBatch(PluginEntry plugin, RecordIndex index, List<(int Id, RecordInfo Info, byte[] Bytes)> batch, Dictionary<int, DecodedRecord> result)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew(); var tmp = Path.Combine(Path.GetTempPath(), "TamrielManager", "decode-" + Guid.NewGuid().ToString("N")); var byKey = batch.GroupBy(x => x.Info.FormId).ToDictionary(g => g.Key, g => g.First().Id);
        try
        {
            var image = BuildImage(index.Header, batch.Select(x => (x.Info, x.Bytes)));
            var key = ModKey.FromNameAndExtension(plugin.Name);
            var dir = Path.GetDirectoryName(plugin.FilePath)!;
            var strings = Directory.Exists(Path.Combine(dir, "Strings"))
                ? new StringsReadParameters { TargetLanguage = language, BsaFolderOverride = dir, StringsFolderOverride = Path.Combine(dir, "Strings") }
                : new StringsReadParameters { TargetLanguage = language, BsaFolderOverride = index.Header.Flags.HasFlag(PluginFlags.Localized) ? dir : dataPath };
            Directory.CreateDirectory(tmp); var file = Path.Combine(tmp, plugin.Name); File.WriteAllBytes(file, image);
            using var mod = SkyrimMod.CreateFromBinaryOverlay(new ModPath(key, file), SkyrimRelease.SkyrimSE,
                new BinaryReadParameters { StringsParam = strings, ThrowOnUnknownSubrecord = false });
            foreach (var rec in mod.EnumerateMajorRecords())
            {
                var raw = RawId(rec.FormKey, index.Header.Masters);
                if (!byKey.TryGetValue(raw, out var id) || result.ContainsKey(id)) continue;
                result[id] = Flatten(rec, index.Records[id]);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // One malformed record can abort a batch: split to isolate it.
            if (batch.Count > 1)
            {
                var half = batch.Count / 2;
                DecodeBatch(plugin, index, batch.GetRange(0, half), result);
                DecodeBatch(plugin, index, batch.GetRange(half, batch.Count - half), result);
                return;
            }
            result[batch[0].Id] = Failed(batch[0].Info, index, plugin.Name, e.GetBaseException().Message);
        }
        finally { try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch (IOException) { /* temp files; the OS cleans up */ } }
        if (sw.ElapsedMilliseconds > 500) Infrastructure.Log.Info($"Decoded {batch.Count} records of {plugin.Name} in {sw.ElapsedMilliseconds} ms");
        foreach (var x in batch) if (!result.ContainsKey(x.Id)) result[x.Id] = Failed(x.Info, index, plugin.Name, "This record type is not decoded by the parsing library.");
    }

    private static DecodedRecord Failed(RecordInfo r, RecordIndex ix, string self, string why) => new()
    { FormKey = FormKeyText(r.FormId, ix.Header.Masters, self), EditorId = "", Name = "", Deleted = r.Deleted, Fields = [], Error = why };

    public static string FormKeyText(uint raw, IReadOnlyList<string> masters, string self)
    { var m = (int)(raw >> 24); return $"{raw & 0xFFFFFF:X6}:{(m < masters.Count ? masters[m] : self)}"; }

    private static uint RawId(FormKey k, IReadOnlyList<string> masters)
    {
        var name = k.ModKey.FileName.String;
        for (int i = 0; i < masters.Count; i++) if (masters[i].Equals(name, StringComparison.OrdinalIgnoreCase)) return (uint)i << 24 | k.ID;
        return (uint)masters.Count << 24 | k.ID;
    }

    // ---- in-memory plugin assembly ----
    private static byte[] BuildImage(PluginHeader header, IEnumerable<(RecordInfo Info, byte[] Bytes)> records)
    {
        var ms = new MemoryStream(); ms.Write(header.Raw);
        uint self = (uint)header.Masters.Count << 24, synth = 0xFFFFFF;
        // The file's own index may exceed the master count (seen in badly saved plugins); normalise so FormKeys round-trip.
        var groups = records.GroupBy(r => r.Info.TypeName).ToDictionary(g => g.Key, g => g.ToList());
        var cells = new List<Action<MemoryStream>>();
        foreach (var (type, list) in groups)
        {
            if (type == "CELL") foreach (var c in list) cells.Add(s => s.Write(c.Bytes));
            else if (type == "LAND") foreach (var c in list) cells.Add(CellWith(9, [c.Bytes]));
            else if (type == "NAVM") cells.Add(CellWith(9, list.Select(x => x.Bytes)));
            else if (Placed.Contains(type)) cells.Add(CellWith(8, list.Select(x => x.Bytes)));
            else if (type == "INFO")
                Group(ms, "DIAL", 0, s =>
                {
                    foreach (var d in groups.GetValueOrDefault("DIAL") ?? []) s.Write(d.Bytes);
                    var id = self | synth--; s.Write(Record("DIAL", id, [])); GroupId(s, id, 7, g => { foreach (var r in list) g.Write(r.Bytes); });
                });
            else if (type == "DIAL" && groups.ContainsKey("INFO")) { }
            else Group(ms, type, 0, s => { foreach (var r in list) s.Write(r.Bytes); });
        }
        if (cells.Count > 0) Group(ms, "CELL", 0, s => GroupId(s, 0, 2, b => GroupId(b, 0, 3, sb => { foreach (var c in cells) c(sb); })));
        return ms.ToArray();

        Action<MemoryStream> CellWith(int kind, IEnumerable<byte[]> children) => s =>
        {
            var id = self | synth--;
            s.Write(Record("CELL", id, [(byte)'D', (byte)'A', (byte)'T', (byte)'A', 2, 0, 1, 0]));
            GroupId(s, id, 6, g => GroupId(g, id, kind, c => { foreach (var b in children) c.Write(b); }));
        };
    }
    private static byte[] Record(string type, uint id, byte[] body)
    {
        var b = new byte[24 + body.Length]; Encoding.ASCII.GetBytes(type, b);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)body.Length); BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), id);
        b[20] = 44; body.CopyTo(b, 24); return b;
    }
    private static void Group(MemoryStream s, string label, int type, Action<MemoryStream> body) => GroupId(s, RecordIndex.Code(label), type, body);
    private static void GroupId(MemoryStream s, uint label, int type, Action<MemoryStream> body)
    {
        var start = s.Position; Span<byte> h = stackalloc byte[24]; h.Clear(); "GRUP"u8.CopyTo(h);
        BinaryPrimitives.WriteUInt32LittleEndian(h[8..], label); BinaryPrimitives.WriteInt32LittleEndian(h[12..], type);
        s.Write(h); body(s);
        var end = s.Position; s.Position = start + 4; Span<byte> z = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(z, (uint)(end - start)); s.Write(z); s.Position = end;
    }

    // ---- flattening ----
    private static readonly HashSet<string> Skip = ["FormKey", "VersionControl", "FormVersion", "Version2", "EditorID", "Persistent", "Temporary", "NavigationMeshes",
        "Landscape", "SubCells", "TopCell", "LargeReferences", "OffsetData", "MaxHeight", "Timestamp", "UnknownGroupData", "PersistentTimestamp", "TemporaryTimestamp",
        "PersistentUnknownGroupData", "TemporaryUnknownGroupData", "SubCellsTimestamp", "SubCellsUnknown", "StaticRegistration", "SkyrimMajorRecordFlags"];
    private static readonly ConcurrentDictionary<Type, (string Name, Func<object, object?> Get)[]> Props = new();

    private static (string Name, Func<object, object?> Get)[] PropertiesOf(ILoquiObject o) => Props.GetOrAdd(o.GetType(), t =>
    {
        var getter = o.Registration.GetterType; if (getter.ContainsGenericParameters && t.IsGenericType) getter = t;
        var ifaces = getter.GetInterfaces().Prepend(getter).ToArray();
        var seen = new HashSet<string>(); var r = new List<(string, Func<object, object?>)>();
        foreach (var i in ifaces.Where(i => i == getter || typeof(ILoquiObject).IsAssignableFrom(i)))
            foreach (var p in i.GetProperties())
                if (p.GetIndexParameters().Length == 0 && !Skip.Contains(p.Name) && !p.Name.EndsWith("DataTypeState") && p.Name is not ("Registration" or "Type") && seen.Add(p.Name))
                    r.Add((p.Name, Getter(p)));
        return r.ToArray();
    });

    /// <summary>A compiled accessor; cheaper than reflection when called millions of times.</summary>
    private static Func<object, object?> Getter(PropertyInfo p)
    {
        var o = System.Linq.Expressions.Expression.Parameter(typeof(object)); var call = System.Linq.Expressions.Expression.Property(System.Linq.Expressions.Expression.Convert(o, p.DeclaringType!), p);
        try { return System.Linq.Expressions.Expression.Lambda<Func<object, object?>>(System.Linq.Expressions.Expression.Convert(call, typeof(object)), o).Compile(); } catch (InvalidOperationException) { return p.GetValue; }
    }

    private static DecodedRecord Flatten(IMajorRecordGetter rec, RecordInfo info)
    {
        var fields = new List<FieldValue>(); string? error = null, name = null; string edid = "";
        try { edid = rec.EditorID ?? ""; } catch (Exception e) { error = e.GetBaseException().Message; }
        fields.Add(new("Editor ID", edid));
        fields.Add(new("Record flags", $"0x{info.Flags & ~0x40000u:X}")); // compression is a storage detail
        foreach (var (n, p) in PropertiesOf(rec))
        {
            if (n == "MajorRecordFlagsRaw" || n == "IsDeleted" || n == "IsCompressed" || n == "MajorFlags" || rec is IDialogTopicGetter && n is "Responses" or "Unknown" && rec is IDialogTopicGetter) continue;
            try { Add(fields, Nice(n), p(rec), 0); }
            catch (Exception e) { error ??= $"{Nice(n)}: {e.GetBaseException().Message}"; }
            if (n == "Name") name = fields.Count > 0 && fields[^1].Name == "Name" ? fields[^1].Text : null;
        }
        return new DecodedRecord { FormKey = rec.FormKey.ToString(), EditorId = edid, Name = name ?? "", Deleted = info.Deleted, Fields = fields, Error = error };
    }

    // Field paths repeat for every record; sharing one string per path keeps large analyses small.
    private static readonly ConcurrentDictionary<(string, string), string> Paths = new();
    private static string Join(string path, string name) => Paths.GetOrAdd((path, name), k => $"{k.Item1} › {Nice(k.Item2)}");
    private static readonly ConcurrentDictionary<string, string> NiceNames = new();
    private static void Add(List<FieldValue> to, string path, object? v, int depth)
    {
        switch (v)
        {
            case null: return;
            case ITranslatedStringGetter or string or IFormLinkIdentifier or IFormKeyGetter: to.Add(new(path, Scalar(v))); return;
            case ILoquiObject o when depth < 6: foreach (var (n, p) in PropertiesOf(o)) Add(to, Join(path, n), p(o), depth + 1); return;
            case IEnumerable e when !IsBytes(v):
                var items = new List<string>(); foreach (var x in e) items.Add(Compact(x, depth + 1));
                if (items.Count == 0) return;
                to.Add(items.Count > 512 ? new(path, $"{items.Count} values, hash {Hash(Encoding.UTF8.GetBytes(string.Join('|', items)))}") : new(path, string.Join("\n", items), items));
                return;
            default: to.Add(new(path, Scalar(v))); return;
        }
    }
    /// <summary>One-line rendering of a list element.</summary>
    private static string Compact(object? v, int depth)
    {
        if (v is null) return "—";
        if (v is ITranslatedStringGetter or string or IFormLinkIdentifier or IFormKeyGetter || IsBytes(v)) return Scalar(v);
        if (v is ILoquiObject o && depth < 8)
        {
            var parts = PropertiesOf(o).Select(p => (p.Name, Val: p.Get(o))).Where(p => p.Val is not null).Select(p => (p.Name, Text: Compact(p.Val, depth + 1))).Where(p => p.Text.Length > 0).ToList();
            return parts.Count == 1 ? parts[0].Text : string.Join(", ", parts.Select(p => $"{Nice(p.Name)}={p.Text}"));
        }
        if (v is IEnumerable e) { var l = new List<string>(); foreach (var x in e) l.Add(Compact(x, depth + 1)); return l.Count == 0 ? "" : l.Count > 64 ? $"[{l.Count} values, hash {Hash(Encoding.UTF8.GetBytes(string.Join('|', l)))}]" : "[" + string.Join("; ", l) + "]"; }
        return Scalar(v);
    }
    private static bool IsBytes(object v) => v is byte[] or ReadOnlyMemorySlice<byte> or MemorySlice<byte>;
    private static string Scalar(object v) => v switch
    {
        ITranslatedStringGetter t => t.String ?? "",
        string s => s,
        IFormKeyGetter k => k.FormKey.IsNull ? "None" : k.FormKey.ToString(),
        byte[] b => Bytes(b),
        ReadOnlyMemorySlice<byte> m => Bytes(m.Span),
        MemorySlice<byte> m => Bytes(m.Span),
        System.Drawing.Color c => $"RGBA({c.R}, {c.G}, {c.B}, {c.A})",
        float f => f.ToString("0.######", CultureInfo.InvariantCulture),
        double d => d.ToString("0.######", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? ""
    };
    private static string Bytes(ReadOnlySpan<byte> b) => b.Length <= 32 ? Convert.ToHexString(b) : $"{b.Length} bytes, hash {Hash(b)}";
    private static string Hash(ReadOnlySpan<byte> b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b))[..12];
    internal static string Nice(string n) => NiceNames.GetOrAdd(n, Spaced);
    private static string Spaced(string n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n.Length; i++) { if (i > 0 && char.IsUpper(n[i]) && (char.IsLower(n[i - 1]) || i + 1 < n.Length && char.IsLower(n[i + 1]) && char.IsUpper(n[i - 1]))) sb.Append(' '); sb.Append(n[i]); }
        return sb.ToString();
    }
}
