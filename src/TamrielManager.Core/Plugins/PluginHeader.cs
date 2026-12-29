using System.Buffers.Binary;
using System.Text;

namespace TamrielManager.Core.Plugins;

[Flags] public enum PluginFlags : uint { Master = 0x1, Localized = 0x80, Light = 0x200 }

/// <summary>TES4 record contents. Parsed directly so that damaged plugins can still be listed and diagnosed.</summary>
public sealed class PluginHeader
{
    public PluginFlags Flags { get; init; }
    public ushort FormVersion { get; init; }
    public float Version { get; init; }
    public uint DeclaredRecords { get; init; }
    public string Author { get; init; } = "";
    public string Description { get; init; } = "";
    public IReadOnlyList<string> Masters { get; init; } = [];
    /// <summary>Raw bytes of the whole TES4 record, reused when repackaging single records for decoding.</summary>
    public byte[] Raw { get; init; } = [];

    static PluginHeader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static PluginHeader Read(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
        return Read(fs);
    }
    public static PluginHeader Read(Stream s)
    {
        var h = new byte[24];
        if (s.ReadAtLeast(h, 24, false) < 24 || !h.AsSpan(0, 4).SequenceEqual("TES4"u8))
            throw new InvalidDataException("Not a Skyrim plugin: TES4 header is missing.");
        var size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
        if (size > 64 * 1024 * 1024 || s.CanSeek && s.Position + size > s.Length) throw new InvalidDataException("Plugin header is truncated or corrupt.");
        var raw = new byte[24 + size]; h.CopyTo(raw, 0);
        s.ReadExactly(raw, 24, (int)size);
        float ver = 0; uint num = 0; string author = "", desc = ""; var masters = new List<string>();
        foreach (var (type, start, len) in Subrecords(raw, 24, raw.Length))
        {
            var d = raw.AsSpan(start, len);
            switch (type)
            {
                case "HEDR" when len >= 8:
                    ver = BinaryPrimitives.ReadSingleLittleEndian(d); num = BinaryPrimitives.ReadUInt32LittleEndian(d[4..]); break;
                case "CNAM": author = Text(d); break;
                case "SNAM": desc = Text(d); break;
                case "MAST": masters.Add(Text(d)); break;
            }
        }
        return new PluginHeader
        {
            Flags = (PluginFlags)BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(8)),
            FormVersion = BinaryPrimitives.ReadUInt16LittleEndian(h.AsSpan(20)),
            Version = ver, DeclaredRecords = num, Author = author, Description = desc, Masters = masters, Raw = raw
        };
    }

    internal static IEnumerable<(string Type, int Start, int Length)> Subrecords(byte[] b, int pos, int end)
    {
        long big = -1;
        while (pos + 6 <= end)
        {
            var type = Encoding.ASCII.GetString(b, pos, 4);
            long len = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(pos + 4)); pos += 6;
            if (type == "XXXX" && len == 4 && pos + 4 <= end) { big = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(pos)); pos += 4; continue; }
            if (big >= 0) { len = big; big = -1; }
            if (pos + len > end) throw new InvalidDataException($"Subrecord {type} runs past the end of its record.");
            yield return (type, pos, (int)len); pos += (int)len;
        }
    }

    /// <summary>Strict UTF-8 first; legacy plugins fall back to Windows-1251 if they look Cyrillic, otherwise 1252.</summary>
    internal static string Text(ReadOnlySpan<byte> d)
    {
        var z = d.IndexOf((byte)0); if (z >= 0) d = d[..z];
        try { return new UTF8Encoding(false, true).GetString(d); }
        catch (DecoderFallbackException)
        {
            int high = 0, letters = 0; foreach (var c in d) { if (c >= 0xC0) high++; if (c > 32) letters++; }
            return Encoding.GetEncoding(high * 2 > letters ? 1251 : 1252).GetString(d);
        }
    }
}
