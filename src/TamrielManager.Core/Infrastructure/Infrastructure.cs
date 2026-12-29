using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TamrielManager.Core.Infrastructure;

/// <summary>Locations of the application's own state. TM_HOME overrides the default (used by tests and portable setups).</summary>
public sealed class AppPaths
{
    public string Home { get; }
    public AppPaths(string? home = null)
    {
        Home = home ?? Environment.GetEnvironmentVariable("TM_HOME")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TamrielManager");
        Directory.CreateDirectory(Home);
    }
    public string Settings => Path.Combine(Home, "settings.json");
    public string Logs => Ensure("logs");
    public string Backups => Ensure("backups");
    public string Profiles => Ensure("profiles");
    public string State => Ensure("state");
    public string Temp => Ensure("temp");
    public string Loot => Ensure("loot");
    private string Ensure(string n) { var p = Path.Combine(Home, n); Directory.CreateDirectory(p); return p; }
}

public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;
    public static ConcurrentQueue<string> Recent { get; } = new();
    public static event Action<string>? Written;
    public static string? CurrentFile => _file;

    public static void Init(string folder)
    {
        _file = Path.Combine(folder, $"tamriel-{DateTime.Now:yyyy-MM-dd}.log");
        try
        {
            foreach (var old in new DirectoryInfo(folder).GetFiles("tamriel-*.log").OrderByDescending(f => f.Name).Skip(14)) old.Delete();
        }
        catch (IOException) { /* log rotation is best effort */ }
    }
    public static void Info(string m) => Write("INFO ", m);
    public static void Warn(string m) => Write("WARN ", m);
    public static void Error(string m, Exception? e = null) => Write("ERROR", e is null ? m : $"{m}: {e}");
    private static void Write(string level, string m)
    {
        var line = $"{DateTime.Now:HH:mm:ss.fff} {level} {m}";
        Recent.Enqueue(line);
        while (Recent.Count > 2000) Recent.TryDequeue(out _);
        lock (Gate)
        {
            try { if (_file is not null) File.AppendAllText(_file, line + Environment.NewLine); }
            catch (IOException) { /* never let logging break an operation */ }
        }
        Written?.Invoke(line);
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };
    public static T? Load<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options); }
        catch (JsonException e)
        {
            // Keep the unreadable file for the user rather than silently overwriting it later.
            var keep = path + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            File.Copy(path, keep, true);
            Log.Error($"Could not parse {path}; preserved as {keep}", e);
            return null;
        }
    }
    public static void Save<T>(string path, T value) => SafeFile.WriteAllText(path, JsonSerializer.Serialize(value, Options));
}

public static class SafeFile
{
    private static readonly UTF8Encoding Utf8 = new(false);
    /// <summary>Atomic write: content goes to a sibling temp file, is flushed, then replaces the target.</summary>
    public static void WriteAllText(string path, string content, Encoding? encoding = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tm-tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Write((encoding ?? Utf8).GetBytes(content));
            fs.Flush(true);
        }
        File.Move(tmp, path, true);
    }
    public static string SanitizeName(string name)
    {
        var s = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim().TrimEnd('.');
        if (s.Length == 0) throw new ArgumentException("The name is empty after removing characters Windows does not allow.");
        return s;
    }
    /// <summary>Combines and guarantees that the result stays inside <paramref name="root"/> (zip-slip protection).</summary>
    public static string CombineInside(string root, string relative)
    {
        var full = Path.GetFullPath(Path.Combine(root, relative));
        var r = Path.GetFullPath(root).TrimEnd('\\') + "\\";
        if (!full.StartsWith(r, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException($"Path escapes its folder: {relative}");
        return full;
    }
    public static IEnumerable<FileInfo> EnumerateFiles(string root)
    {
        var o = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        return Directory.Exists(root) ? new DirectoryInfo(root).EnumerateFiles("*", o) : [];
    }
}

/// <summary>Minimal INI reader that tolerates duplicate keys and Qt's @ByteArray values.</summary>
public sealed class IniFile
{
    private readonly Dictionary<string, Dictionary<string, string>> _s = new(StringComparer.OrdinalIgnoreCase);
    public static IniFile Load(string path) => File.Exists(path) ? Parse(File.ReadLines(path)) : new IniFile();
    public static IniFile Parse(IEnumerable<string> lines)
    {
        var ini = new IniFile(); var cur = ini.Section("");
        foreach (var raw in lines)
        {
            var l = raw.Trim();
            if (l.Length == 0 || l[0] is ';' or '#') continue;
            if (l[0] == '[' && l[^1] == ']') { cur = ini.Section(l[1..^1]); continue; }
            var i = l.IndexOf('=');
            if (i > 0) cur[l[..i].Trim()] = l[(i + 1)..].Trim();
        }
        return ini;
    }
    private Dictionary<string, string> Section(string n) =>
        _s.TryGetValue(n, out var d) ? d : _s[n] = new(StringComparer.OrdinalIgnoreCase);
    public string? Get(string section, string key)
    {
        if (!_s.TryGetValue(section, out var d) || !d.TryGetValue(key, out var v)) return null;
        if (v.StartsWith("@ByteArray(") && v.EndsWith(')')) v = v[11..^1];
        if (v.Length > 1 && v[0] == '"' && v[^1] == '"') v = v[1..^1];
        return v;
    }
}
