using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

namespace TamrielManager.Tests;

/// <summary>Builds real plugins (through Mutagen) and real BSA v105 archives for tests.</summary>
public static class TestKit
{
    public static string Temp(string name) { var p = Path.Combine(Path.GetTempPath(), "tm-tests", name + "-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(p); return p; }
    public static string Write(string root, string rel, string text) => Write(root, rel, Encoding.UTF8.GetBytes(text));
    public static string Write(string root, string rel, byte[] data) { var p = Path.Combine(root, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, data); return p; }

    public static SkyrimMod Plugin(string name, bool master = false, bool light = false)
    {
        var m = new SkyrimMod(ModKey.FromNameAndExtension(name), SkyrimRelease.SkyrimSE);
        if (master) m.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Master; if (light) m.ModHeader.Flags |= SkyrimModHeader.HeaderFlag.Small;
        return m;
    }
    /// <summary>Writes with an explicit master order.</summary>
    public static string Save(this SkyrimMod m, string dir, params string[] masters)
    {
        Directory.CreateDirectory(dir); var p = Path.Combine(dir, m.ModKey.FileName);
        m.WriteToBinary(p, new Mutagen.Bethesda.Plugins.Binary.Parameters.BinaryWriteParameters
        {
            ModKey = Mutagen.Bethesda.Plugins.Binary.Parameters.ModKeyOption.NoCheck,
            MastersListOrdering = new Mutagen.Bethesda.Plugins.Binary.Parameters.MastersListOrderingByLoadOrder(masters.Select(x => ModKey.FromNameAndExtension(x)).Append(m.ModKey)),
            MastersListContent = Mutagen.Bethesda.Plugins.Binary.Parameters.MastersListContentOption.Iterate
        });
        return p;
    }

    /// <summary>Minimal uncompressed BSA writer; hashes follow the documented TES4+ algorithm so readers can search it.</summary>
    public static string Bsa(string path, Dictionary<string, byte[]> files, uint version = 105)
    {
        var folders = files.GroupBy(f => Path.GetDirectoryName(f.Key.ToLowerInvariant())!).Select(g => (Name: g.Key, Hash: Hash(g.Key, ""), Files: g.Select(f => (Name: Path.GetFileName(f.Key).ToLowerInvariant(), f.Value)).Select(f => (f.Name, f.Value, Hash: Hash(Path.GetFileNameWithoutExtension(f.Name), Path.GetExtension(f.Name)))).OrderBy(f => f.Hash).ToList())).OrderBy(f => f.Hash).ToList();
        using var w = new BinaryWriter(File.Create(path)); int recSize = version == 105 ? 24 : 16;
        uint folderNames = (uint)folders.Sum(f => f.Name.Length + 1), fileNames = (uint)files.Sum(f => Path.GetFileName(f.Key).Length + 1);
        w.Write("BSA\0"u8); w.Write(version); w.Write(36u); w.Write(3u); w.Write((uint)folders.Count); w.Write((uint)files.Count); w.Write(folderNames); w.Write(fileNames); w.Write(0u);
        long block = 36 + recSize * folders.Count; long data = block + folders.Sum(f => f.Name.Length + 2 + 16L * f.Files.Count) + fileNames;
        foreach (var f in folders) { w.Write(f.Hash); w.Write((uint)f.Files.Count); if (version == 105) { w.Write(0u); w.Write((ulong)(block + fileNames)); } else w.Write((uint)(block + fileNames)); block += f.Name.Length + 2 + 16 * f.Files.Count; }
        foreach (var f in folders) { w.Write((byte)(f.Name.Length + 1)); w.Write(Encoding.ASCII.GetBytes(f.Name)); w.Write((byte)0); foreach (var x in f.Files) { w.Write(x.Hash); w.Write((uint)x.Value.Length); w.Write((uint)data); data += x.Value.Length; } }
        foreach (var x in folders.SelectMany(f => f.Files)) { w.Write(Encoding.ASCII.GetBytes(x.Name)); w.Write((byte)0); }
        foreach (var x in folders.SelectMany(f => f.Files)) w.Write(x.Value);
        return path;
    }
    private static ulong Hash(string n, string ext)
    {
        uint h1 = n.Length == 0 ? 0u : (uint)(n[^1] | (n.Length > 2 ? n[^2] << 8 : 0) | n.Length << 16 | n[0] << 24);
        h1 |= ext switch { ".kf" => 0x80u, ".nif" => 0x8000u, ".dds" => 0x8080u, ".wav" => 0x80000000u, _ => 0u };
        uint h2 = 0; for (int i = 1; i < n.Length - 2; i++) h2 = h2 * 0x1003F + n[i]; uint h3 = 0; foreach (var c in ext) h3 = h3 * 0x1003F + c; return (ulong)(h2 + h3) << 32 | h1;
    }
}
