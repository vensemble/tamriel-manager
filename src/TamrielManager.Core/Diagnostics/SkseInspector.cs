using System.Buffers.Binary;
using System.Text;

namespace TamrielManager.Core.Diagnostics;

public sealed record SkseDll(string Name, bool HasVersionData, bool HasQuery, bool UsesAddressLibrary, bool UsesSignatures, IReadOnlyList<Version> Compatible);

/// <summary>Reads the export table of an SKSE plugin without loading it, to tell which game runtimes it declares support for.</summary>
public static class SkseInspector
{
    public static SkseDll? Inspect(string path)
    {
        var b = File.ReadAllBytes(path); uint U(int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o)); ushort W(int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
        if (b.Length < 0x200 || b[0] != 'M' || b[1] != 'Z') return null; int pe = (int)U(0x3C); if (pe <= 0 || pe + 0x108 > b.Length || U(pe) != 0x4550) return null;
        int sections = W(pe + 6), opt = pe + 24, optSize = W(pe + 20); if (W(opt) != 0x20B) return null; // 64-bit only
        int Off(uint rva)
        {
            for (int i = 0; i < sections; i++) { int s = opt + optSize + i * 40; uint va = U(s + 12), size = U(s + 16), raw = U(s + 20); if (rva >= va && rva < va + size) return (int)(raw + rva - va); }
            return -1;
        }
        try
        {
            int dir = Off(U(opt + 112)); if (dir < 0) return null; uint n = U(dir + 24); int funcs = Off(U(dir + 28)), names = Off(U(dir + 32)), ords = Off(U(dir + 36)); int data = -1; bool query = false;
            for (int i = 0; i < n && i < 65536; i++)
            {
                int s = Off(U(names + i * 4)); int e = Array.IndexOf(b, (byte)0, s); var name = Encoding.ASCII.GetString(b, s, e - s);
                if (name == "SKSEPlugin_Query") query = true; else if (name == "SKSEPlugin_Version") data = Off(U(funcs + W(ords + i * 2) * 4));
            }
            if (data < 0) return query ? new(Path.GetFileName(path), false, true, false, false, []) : null;
            // SKSEPluginVersionData: u32 dataVersion, u32 pluginVersion, char[256] name, char[256] author, char[252] email, u32 indepEx, u32 indep, u32[16] compatible
            uint indep = U(data + 8 + 256 + 256 + 252 + 4); var v = new List<Version>();
            for (int i = 0; i < 16; i++) { uint x = U(data + 8 + 256 + 256 + 252 + 8 + i * 4); if (x == 0) break; v.Add(new((int)(x >> 24), (int)(x >> 16 & 0xFF), (int)(x >> 4 & 0xFFF), (int)(x & 0xF))); }
            return new(Path.GetFileName(path), true, query, (indep & 1) != 0, (indep & 2) != 0, v);
        }
        catch (ArgumentException) { return null; }
    }
}
