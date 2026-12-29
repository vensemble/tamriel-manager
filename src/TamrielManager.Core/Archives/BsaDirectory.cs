using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using K4os.Compression.LZ4.Streams;

namespace TamrielManager.Core.Archives;

/// <summary>
/// Reads the directory of a BSA (versions 103, 104 and 105) in one sequential pass. Only the header area is touched, so
/// indexing the whole game takes a fraction of a second. File sizes and contents are read on demand.
/// </summary>
internal sealed class BsaDirectory
{
    private const uint HasFolderNames = 0x1, HasFileNames = 0x2, CompressedByDefault = 0x4, EmbeddedNames = 0x100, SizeMask = 0x3FFFFFFF, ToggleCompression = 0x40000000;
    private static readonly Encoding Ansi = CodePagesEncodingProvider.Instance.GetEncoding(1252)!;

    private readonly string _file; private readonly uint _version, _flags; private readonly (uint Size, uint Offset)[] _entries;
    public Dictionary<string, int> Index { get; }

    public BsaDirectory(string file)
    {
        _file = file; using var fs = Open(); var length = fs.Length; var h = new byte[36]; Fill(fs, h);
        uint U(int o) => BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(o));
        _version = U(4); _flags = U(12); uint folderOffset = U(8), folders = U(16), files = U(20), folderNames = U(24), fileNames = U(28); int record = _version == 105 ? 24 : 16;
        if ((_flags & HasFolderNames) == 0 || (_flags & HasFileNames) == 0) throw new InvalidDataException("The archive does not store file names, so its contents cannot be listed.");
        long size = (long)folders * record + folderNames + folders + (long)files * 16 + fileNames;
        if (folderOffset < 36 || folderOffset + size > length || size > int.MaxValue) throw new InvalidDataException("The archive directory is damaged or cut off.");
        var b = new byte[size]; fs.Position = folderOffset; Fill(fs, b);

        _entries = new (uint, uint)[files]; Index = new((int)files, StringComparer.OrdinalIgnoreCase);
        int block = (int)folders * record, name = (int)(size - fileNames), n = 0;
        for (int f = 0; f < folders; f++)
        {
            int count = BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(f * record + 8)); int len = b[block];
            if (len == 0 || block + 1 + len > b.Length || count < 0 || n + (long)count > files) throw new InvalidDataException("The archive directory is damaged.");
            var folder = Ansi.GetString(b, block + 1, len - 1).Replace('/', '\\').TrimStart('\\'); block += 1 + len; if (folder is "." or "") folder = ""; else folder += "\\";
            for (int i = 0; i < count; i++, block += 16, n++)
            {
                _entries[n] = (BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(block + 8)), BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(block + 12)));
                int end = name < b.Length ? Array.IndexOf(b, (byte)0, name) : -1; if (end < 0) throw new InvalidDataException("The archive's file name table is damaged.");
                Index[folder + Ansi.GetString(b, name, end - name)] = n; name = end + 1;
            }
        }
    }

    private FileStream Open() => new(_file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096);
    private static void Fill(Stream s, Span<byte> b) { if (s.ReadAtLeast(b, b.Length, false) < b.Length) throw new InvalidDataException("The archive is cut off."); }

    /// <summary>Positions the stream at the entry's payload and returns its stored length and unpacked size.</summary>
    private (int Stored, long Unpacked, bool Compressed) Seek(Stream fs, int id)
    {
        var (raw, offset) = _entries[id]; long stored = raw & SizeMask; bool packed = (_flags & CompressedByDefault) != 0 ^ (raw & ToggleCompression) != 0; Span<byte> t = stackalloc byte[4];
        if (offset + stored > fs.Length) throw new InvalidDataException("The file lies outside the archive.");
        fs.Position = offset;
        if ((_flags & EmbeddedNames) != 0 && _version >= 104) { var len = fs.ReadByte(); fs.Position += len; stored -= len + 1; }
        if (packed) { Fill(fs, t); stored -= 4; } if (stored < 0) throw new InvalidDataException("The archive entry is damaged.");
        return ((int)stored, packed ? BinaryPrimitives.ReadUInt32LittleEndian(t) : stored, packed);
    }
    public long Size(int id)
    {
        // Plain entries need no disk access unless a name is stored in front of the data.
        var raw = _entries[id].Size; if (((_flags & CompressedByDefault) != 0 ^ (raw & ToggleCompression) != 0) == false && ((_flags & EmbeddedNames) == 0 || _version < 104)) return raw & SizeMask;
        using var fs = Open(); return Seek(fs, id).Unpacked;
    }
    public byte[] Read(int id)
    {
        using var fs = Open(); var (stored, unpacked, packed) = Seek(fs, id); if (unpacked > int.MaxValue) throw new InvalidDataException("The archive entry is damaged."); var data = new byte[stored]; Fill(fs, data); if (!packed) return data;
        // The stated size is untrusted, so memory grows with the data actually decoded.
        using var src = new MemoryStream(data, false); using Stream z = _version == 105 ? LZ4Stream.Decode(src) : new ZLibStream(src, CompressionMode.Decompress); using var ms = new MemoryStream((int)Math.Min(unpacked, Math.Max(65536, stored * 8L))); z.CopyTo(ms);
        return ms.Length == unpacked ? ms.ToArray() : throw new InvalidDataException("The unpacked file has the wrong size; the archive is damaged.");
    }
}
