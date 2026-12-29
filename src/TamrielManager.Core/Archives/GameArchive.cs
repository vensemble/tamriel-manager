using System.Buffers.Binary;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;

namespace TamrielManager.Core.Archives;

/// <summary>Read-only access to BSA (own reader) and BA2 (through Mutagen) without extraction to disk.</summary>
public sealed class GameArchive
{
    private readonly Lazy<BsaDirectory>? _bsa; private readonly Lazy<Dictionary<string, IArchiveFile>>? _ba2;
    public string FilePath { get; }
    public string Name => Path.GetFileName(FilePath);
    public string Format { get; }
    public uint Version { get; }

    private GameArchive(string path, string format, uint version)
    {
        FilePath = path; Format = format; Version = version;
        if (format == "BSA") { _bsa = new(() => new BsaDirectory(path)); return; }
        _ba2 = new(() =>
        {
            var d = new Dictionary<string, IArchiveFile>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in Archive.CreateReader(GameRelease.Fallout4, FilePath, null!).Files) d[Normalize(f.Path)] = f;
            return d;
        });
    }

    public static string Normalize(string p) => p.Replace('/', '\\').TrimStart('\\');

    /// <summary>Validates the header. Throws <see cref="InvalidDataException"/> for anything that is not a supported archive.</summary>
    public static GameArchive Open(string path)
    {
        Span<byte> h = stackalloc byte[12];
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            if (fs.ReadAtLeast(h, 12, false) < 12) throw new InvalidDataException("Archive is truncated (shorter than its header).");
        var version = BinaryPrimitives.ReadUInt32LittleEndian(h[4..]);
        if (h[..4].SequenceEqual("BSA\0"u8))
            return version is 103 or 104 or 105 ? new(path, "BSA", version) : throw new InvalidDataException($"Unsupported BSA version {version}.");
        if (h[..4].SequenceEqual("BTDX"u8)) return new(path, "BA2", version);
        throw new InvalidDataException("Not a BSA or BA2 archive (unrecognised signature).");
    }

    public int Count => _bsa?.Value.Index.Count ?? _ba2!.Value.Count;
    public IEnumerable<string> Paths => _bsa is not null ? _bsa.Value.Index.Keys : _ba2!.Value.Keys;
    public bool Contains(string path) => _bsa?.Value.Index.ContainsKey(path) ?? _ba2!.Value.ContainsKey(path);
    /// <summary>Unpacked size, read from the archive on demand; -1 when the entry is damaged.</summary>
    public long SizeOf(string path)
    {
        try { return _bsa is not null ? _bsa.Value.Index.TryGetValue(path, out var i) ? _bsa.Value.Size(i) : -1 : _ba2!.Value.TryGetValue(path, out var f) ? f.Size : -1; }
        catch (Exception e) when (e is IOException or InvalidDataException) { return -1; }
    }
    public byte[] Read(string path)
    {
        path = Normalize(path); if (_bsa is not null && _bsa.Value.Index.TryGetValue(path, out var i)) return _bsa.Value.Read(i);
        return _ba2 is not null && _ba2.Value.TryGetValue(path, out var f) ? f.GetBytes() : throw new FileNotFoundException($"{path} is not in {Name}.");
    }
}

/// <summary>Keeps opened archive directories keyed by path+size+timestamp so repeated scans stay cheap.</summary>
public sealed class ArchiveCache
{
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (long, DateTime, Lazy<GameArchive>)> _c = new(StringComparer.OrdinalIgnoreCase);
    public GameArchive Get(string path)
    {
        var i = new FileInfo(path);
        if (!i.Exists) throw new FileNotFoundException(path);
        var e = _c.AddOrUpdate(path, p => New(p, i), (p, old) => old.Item1 == i.Length && old.Item2 == i.LastWriteTimeUtc ? old : New(p, i));
        return e.Item3.Value;
    }
    private static (long, DateTime, Lazy<GameArchive>) New(string p, FileInfo i) => (i.Length, i.LastWriteTimeUtc, new(() => GameArchive.Open(p)));
}
