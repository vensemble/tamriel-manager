using System.Buffers.Binary;
using System.Text;

namespace TamrielManager.Core.Plugins;

/// <summary>One record's location. <c>Parent</c> is the raw FormID of the owning cell, topic or worldspace (0 = none).</summary>
public readonly record struct RecordInfo(uint Type, uint FormId, uint Flags, long Offset, uint Size, uint Parent)
{
    public bool Deleted => (Flags & 0x20) != 0;
    public string TypeName => RecordIndex.FourCC(Type);
}

/// <summary>
/// Walks a plugin's GRUP/record headers without touching record bodies. Skyrim.esm (~870k records) indexes in about a second.
/// </summary>
public sealed class RecordIndex
{
    public required PluginHeader Header { get; init; }
    public required RecordInfo[] Records { get; init; }
    public required string FilePath { get; init; }

    public static uint Code(string s) => BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(s));
    public static string FourCC(uint t) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(b, t); return Encoding.ASCII.GetString(b); }
    private static readonly uint Grup = Code("GRUP"), Cell = Code("CELL"), Dial = Code("DIAL"), Wrld = Code("WRLD");

    public static RecordIndex Build(string path, CancellationToken ct = default)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16);
        var header = PluginHeader.Read(fs);
        var list = new List<RecordInfo>((int)Math.Min(header.DeclaredRecords, 2_000_000));
        var b = new byte[24]; long len = fs.Length; uint parent = 0, world = 0; int n = 0;
        while (fs.Position < len)
        {
            if ((++n & 0x3FFF) == 0) ct.ThrowIfCancellationRequested();
            var at = fs.Position;
            if (fs.ReadAtLeast(b, 24, false) < 24) throw new InvalidDataException($"Plugin is truncated at offset 0x{at:X}.");
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(b), size = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
            if (type == Grup)
            {
                if (size < 24 || at + size > len) throw new InvalidDataException($"Group at offset 0x{at:X} has an invalid size.");
                var label = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
                switch (BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(12)))
                {
                    case 0: parent = world = 0; break;
                    case 1: world = label; parent = 0; break;
                    case 6 or 7 or 8 or 9 or 10: parent = label; break;
                    default: parent = 0; break;
                }
                continue;
            }
            if (at + 24 + size > len) throw new InvalidDataException($"Record {FourCC(type)} at offset 0x{at:X} runs past the end of the file.");
            var own = type == Cell ? world : type == Dial || type == Wrld ? 0 : parent;
            list.Add(new(type, BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(12)), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8)), at, size, own));
            fs.Seek(size, SeekOrigin.Current);
        }
        return new RecordIndex { Header = header, Records = list.ToArray(), FilePath = path };
    }
}
