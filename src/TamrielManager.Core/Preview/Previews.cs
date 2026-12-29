using System.Buffers.Binary;
using System.Text;
using nifly;
using Pfim;

namespace TamrielManager.Core.Preview;

/// <summary>BGRA32 pixels ready for display.</summary>
public sealed record ImagePreview(int Width, int Height, byte[] Bgra, string Format, int MipCount);

public static class DdsPreview
{
    public static ImagePreview Decode(byte[] data)
    {
        var fourCC = data.Length > 148 && Encoding.ASCII.GetString(data, 84, 4) is var f && f == "DX10" ? "DXGI " + BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(128)) switch { 71 or 72 => "BC1", 74 or 75 => "BC2", 77 or 78 => "BC3", 80 or 81 => "BC4", 83 or 84 => "BC5", 95 or 96 => "BC6H", 98 or 99 => "BC7", 87 or 91 => "BGRA8", 28 or 29 => "RGBA8", var n => n.ToString() }
            : data.Length > 88 && BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(84)) != 0 ? Encoding.ASCII.GetString(data, 84, 4) : "Uncompressed";
        int mips = data.Length > 32 ? (int)Math.Max(1, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(28))) : 1;
        using var img = Pfimage.FromStream(new MemoryStream(data)); if (img.Compressed) img.Decompress();
        int w = img.Width, h = img.Height, bpp = img.BitsPerPixel / 8; var o = new byte[w * h * 4]; var d = img.Data;
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
        {
            int s = y * img.Stride + x * bpp, t = (y * w + x) * 4;
            switch (img.Format)
            {
                case ImageFormat.Rgba32: o[t] = d[s]; o[t + 1] = d[s + 1]; o[t + 2] = d[s + 2]; o[t + 3] = d[s + 3]; break;
                case ImageFormat.Rgb24: o[t] = d[s]; o[t + 1] = d[s + 1]; o[t + 2] = d[s + 2]; o[t + 3] = 255; break;
                case ImageFormat.Rgb8: o[t] = o[t + 1] = o[t + 2] = d[s]; o[t + 3] = 255; break;
                case ImageFormat.R5g6b5: { int v = d[s] | d[s + 1] << 8; o[t] = (byte)((v & 31) * 255 / 31); o[t + 1] = (byte)((v >> 5 & 63) * 255 / 63); o[t + 2] = (byte)((v >> 11) * 255 / 31); o[t + 3] = 255; break; }
                case ImageFormat.R5g5b5: case ImageFormat.R5g5b5a1: { int v = d[s] | d[s + 1] << 8; o[t] = (byte)((v & 31) * 255 / 31); o[t + 1] = (byte)((v >> 5 & 31) * 255 / 31); o[t + 2] = (byte)((v >> 10 & 31) * 255 / 31); o[t + 3] = 255; break; }
                case ImageFormat.Rgba16: { int v = d[s] | d[s + 1] << 8; o[t] = (byte)((v & 15) * 17); o[t + 1] = (byte)((v >> 4 & 15) * 17); o[t + 2] = (byte)((v >> 8 & 15) * 17); o[t + 3] = (byte)((v >> 12) * 17); break; }
                default: throw new NotSupportedException($"Pixel format {img.Format} is not supported.");
            }
        }
        return new(w, h, o, fourCC, mips);
    }
}

public sealed record MeshShape(string Name, float[] Positions, float[] Uvs, int[] Triangles, string Texture, bool Transparent);
public sealed record MeshPreview(IReadOnlyList<MeshShape> Shapes, string Info)
{
    public void Write(BinaryWriter w)
    {
        w.Write(Info); w.Write(Shapes.Count);
        foreach (var s in Shapes) { w.Write(s.Name); w.Write(s.Texture); w.Write(s.Transparent); w.Write(s.Positions.Length); foreach (var f in s.Positions) w.Write(f); w.Write(s.Uvs.Length); foreach (var f in s.Uvs) w.Write(f); w.Write(s.Triangles.Length); foreach (var i in s.Triangles) w.Write(i); }
    }
    public static MeshPreview Read(BinaryReader r)
    {
        var info = r.ReadString(); var l = new List<MeshShape>(); int n = r.ReadInt32();
        for (int k = 0; k < n; k++)
        {
            string name = r.ReadString(), tex = r.ReadString(); bool alpha = r.ReadBoolean(); float[] F() { var a = new float[r.ReadInt32()]; for (int i = 0; i < a.Length; i++) a[i] = r.ReadSingle(); return a; }
            var p = F(); var u = F(); var t = new int[r.ReadInt32()]; for (int i = 0; i < t.Length; i++) t[i] = r.ReadInt32(); l.Add(new(name, p, u, t, tex, alpha));
        }
        return new(l, info);
    }
}

/// <summary>
/// nifly is native code: a malformed mesh could take the process down. The mesh is therefore parsed in a short-lived
/// child process (<c>--nif-worker input output</c>) and only plain geometry comes back.
/// </summary>
public static class NifPreview
{
    public const string WorkerSwitch = "--nif-worker";
    public static async Task<MeshPreview> LoadAsync(byte[] nif, string tempDir, CancellationToken ct = default)
    {
        var id = Path.Combine(tempDir, "nif-" + Guid.NewGuid().ToString("N")); string inp = id + ".nif", outp = id + ".mesh";
        try
        {
            await File.WriteAllBytesAsync(inp, nif, ct); var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { WorkerSwitch, inp, outp }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!; using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct); limit.CancelAfter(TimeSpan.FromSeconds(30));
            try { await p.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { p.Kill(true); ct.ThrowIfCancellationRequested(); throw new TimeoutException("The mesh took too long to load."); }
            if (p.ExitCode != 0 || !File.Exists(outp)) throw new InvalidDataException("This mesh could not be parsed. It may be damaged or use an unsupported NIF version.");
            using var r = new BinaryReader(File.OpenRead(outp)); return MeshPreview.Read(r);
        }
        finally { foreach (var f in new[] { inp, outp }) if (File.Exists(f)) File.Delete(f); }
    }
    public static int RunWorker(string input, string output)
    {
        try { var m = Parse(input); using var w = new BinaryWriter(File.Create(output)); m.Write(w); return 0; }
        catch (Exception) { return 2; }
    }
    public static MeshPreview Parse(string file)
    {
        using var nif = new NifFile(); if (nif.Load(file) != 0) throw new InvalidDataException("nifly rejected the file.");
        var shapes = new List<MeshShape>(); int verts = 0, tris = 0;
        foreach (var s in nif.GetShapes())
        {
            var v = nif.GetVertsForShape(s); using var tv = new vectorTriangle(); s.GetTriangles(tv); if (v is null || v.Count == 0 || tv.Count == 0) continue;
            // Compose the parent chain so multi-part meshes are assembled correctly.
            var chain = new List<MatTransform> { s.GetTransformToParent() };
            for (var p = nif.GetParentNode(s); p is not null; p = nif.GetParentNode(p)) chain.Add(p.GetTransformToParent());
            var pos = new float[v.Count * 3];
            for (int i = 0; i < v.Count; i++) { var q = v[i]; foreach (var t in chain) q = t.ApplyTransform(q); pos[i * 3] = q.x; pos[i * 3 + 1] = q.y; pos[i * 3 + 2] = q.z; }
            var uv = Array.Empty<float>(); var us = nif.GetUvsForShape(s); if (us is not null && us.Count == v.Count) { uv = new float[us.Count * 2]; for (int i = 0; i < us.Count; i++) { uv[i * 2] = us[i].u; uv[i * 2 + 1] = us[i].v; } }
            var ix = new int[tv.Count * 3]; for (int i = 0; i < tv.Count; i++) { ix[i * 3] = tv[i].p1; ix[i * 3 + 1] = tv[i].p2; ix[i * 3 + 2] = tv[i].p3; }
            string tex = ""; try { tex = nif.GetTexturePathByIndex(s, 0) ?? ""; } catch (Exception) { /* shape without a texture set */ }
            // Blood overlays on weapons are invisible until a hit in game; drawing them would cover the blade.
            if (tex.Contains(@"\blood\", StringComparison.OrdinalIgnoreCase) || s.name.get().Contains("blood", StringComparison.OrdinalIgnoreCase)) continue;
            shapes.Add(new(s.name.get(), pos, uv, ix, tex, s.HasAlphaProperty())); verts += v.Count; tris += tv.Count;
        }
        return new(shapes, $"{shapes.Count} shapes · {verts:N0} vertices · {tris:N0} triangles · {nif.GetHeader().GetNumBlocks()} blocks");
    }
}

public static class TextPreview
{
    private static readonly HashSet<string> Ext = new(StringComparer.OrdinalIgnoreCase) { ".txt", ".ini", ".json", ".xml", ".psc", ".md", ".toml", ".yaml", ".yml", ".csv", ".cfg", ".log", ".html", ".css", ".js", ".esps", ".modgroups", ".flg", ".lod" };
    public static bool IsText(string path) => Ext.Contains(Path.GetExtension(path));
    public static string Decode(byte[] b, int max = 1_000_000)
    {
        var cut = b.Length > max; var s = b.AsSpan(0, Math.Min(b.Length, max));
        string t = s.StartsWith<byte>([0xFF, 0xFE]) ? Encoding.Unicode.GetString(s[2..]) : s.StartsWith<byte>([0xEF, 0xBB, 0xBF]) ? Encoding.UTF8.GetString(s[3..]) : Plain(s);
        return cut ? t + "\n\n… preview truncated …" : t;
    }
    private static string Plain(ReadOnlySpan<byte> s) { var z = s.IndexOf((byte)0); return Plugins.PluginHeader.Text(z >= 0 && z < 512 ? s[..z] : s); }

    /// <summary>Reads .strings / .dlstrings / .ilstrings tables.</summary>
    public static IEnumerable<(uint Id, string Text)> Strings(byte[] b, string ext)
    {
        if (b.Length < 8) yield break; uint n = BitConverter.ToUInt32(b, 0); long start = 8 + n * 8L; if (start > b.Length) throw new InvalidDataException("String table is truncated.");
        for (int i = 0; i < n; i++)
        {
            uint id = BitConverter.ToUInt32(b, 8 + i * 8); long at = start + BitConverter.ToUInt32(b, 12 + i * 8); if (!ext.Equals(".strings", StringComparison.OrdinalIgnoreCase)) at += 4;
            if (at < b.Length) yield return (id, Plugins.PluginHeader.Text(b.AsSpan((int)at)));
        }
    }
    /// <summary>Hex dump used when no better preview exists.</summary>
    public static string Hex(byte[] b, int max = 4096)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < Math.Min(b.Length, max); i += 16) { var r = b.AsSpan(i, Math.Min(16, b.Length - i)); sb.Append($"{i:X8}  "); for (int j = 0; j < 16; j++) sb.Append(j < r.Length ? $"{r[j]:X2} " : "   "); sb.Append(' '); foreach (var c in r) sb.Append(c is >= 32 and < 127 ? (char)c : '.'); sb.Append('\n'); }
        return sb.ToString();
    }
}

/// <summary>Reads the structure of a compiled Papyrus script (Skyrim, big-endian). Bytecode is not decompiled.</summary>
public static class PexReader
{
    public static string Describe(byte[] b)
    {
        int p = 0; byte U8() => b[p++]; ushort U16() { var v = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(p)); p += 2; return v; } uint U32() { var v = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(p)); p += 4; return v; } ulong U64() { var v = BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(p)); p += 8; return v; }
        string Str() { int n = U16(); var s = Encoding.UTF8.GetString(b, p, n); p += n; return s; }
        if (U32() != 0xFA57C0DE) throw new InvalidDataException("Not a Skyrim compiled script.");
        var o = new StringBuilder(); int maj = U8(), min = U8(); U16(); var time = DateTimeOffset.FromUnixTimeSeconds((long)U64()); string src = Str(), user = Str(), pc = Str();
        o.AppendLine($"Compiled script, format {maj}.{min}\nSource:   {src}\nCompiled: {time:yyyy-MM-dd HH:mm} UTC\n"); _ = (user, pc);
        var st = new string[U16()]; for (int i = 0; i < st.Length; i++) st[i] = Str(); string S() => st[U16()];
        if (U8() != 0) { U64(); int n = U16(); for (int i = 0; i < n; i++) { p += 7; int c = U16(); p += c * 2; } }
        int uf = U16(); p += uf * 3; int objs = U16();
        void Value() { switch (U8()) { case 0: break; case 1 or 2: p += 2; break; case 3 or 4: p += 4; break; case 5: p++; break; default: throw new InvalidDataException("Unknown value type."); } }
        int[] argc = [0, 3, 3, 3, 3, 3, 3, 3, 3, 3, 2, 2, 2, 2, 2, 3, 3, 3, 3, 3, 1, 2, 2, 3, 2, 3, 1, 3, 3, 3, 2, 2, 3, 3, 4, 4];
        string Func()
        {
            string ret = S(); S(); p += 4; byte fl = U8(); var ps = new string[U16()]; for (int i = 0; i < ps.Length; i++) { var n = S(); ps[i] = $"{S()} {n}"; }
            int l = U16(); p += l * 4; int ins = U16();
            for (int i = 0; i < ins; i++) { int op = U8(); if (op >= argc.Length) throw new InvalidDataException("Unknown instruction."); for (int k = 0; k < argc[op]; k++) Value(); if (op is 23 or 24 or 25) { if (b[p] != 3) throw new InvalidDataException("Bad call."); p++; int n = (int)U32(); for (int k = 0; k < n; k++) Value(); } }
            return $"({string.Join(", ", ps)})" + (ret is "None" or "none" ? "" : $" → {ret}") + ((fl & 1) != 0 ? " global" : "") + ((fl & 2) != 0 ? " native" : "") + $"   [{ins} instructions]";
        }
        for (int i = 0; i < objs; i++)
        {
            string name = S(); U32(); string parent = S(); S(); p += 4; string auto = S(); o.AppendLine($"ScriptName {name}" + (parent.Length > 0 ? $" extends {parent}" : ""));
            int vars = U16(); o.AppendLine($"\nVariables ({vars})"); for (int v = 0; v < vars; v++) { string n = S(), t = S(); p += 4; Value(); o.AppendLine($"  {t} {n}"); }
            int props = U16(); o.AppendLine($"\nProperties ({props})");
            for (int v = 0; v < props; v++) { string n = S(), t = S(); S(); p += 4; byte f = U8(); if ((f & 4) != 0) S(); else { if ((f & 1) != 0) Func(); if ((f & 2) != 0) Func(); } o.AppendLine($"  {t} {n}"); }
            int states = U16(); for (int v = 0; v < states; v++) { string n = S(); int fs = U16(); o.AppendLine($"\n{(n.Length == 0 ? "Functions" : $"State {n}")} ({fs})"); for (int k = 0; k < fs; k++) { var fn = S(); o.AppendLine($"  {fn}{Func()}"); } }
        }
        return o.ToString();
    }
}
