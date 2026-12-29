using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;

namespace TamrielManager.Core.Workspaces;

public enum WorkspaceKind { Standalone, ModOrganizer2, Vortex }

/// <summary>Adapts one way of storing mods. Implementations own mod state; plugin state always lives in plugins.txt format.</summary>
public interface IWorkspace
{
    WorkspaceKind Kind { get; }
    string Title { get; }
    string ModsPath { get; }
    /// <summary>Null when mod state can be changed; otherwise the reason it cannot.</summary>
    string? ReadOnlyReason { get; }
    string PluginsTxt { get; }
    string? LoadOrderTxt { get; }
    /// <summary>Managed mods in ascending priority (last wins). Files are not scanned here.</summary>
    List<ModEntry> LoadMods();
    void SaveMods(IReadOnlyList<ModEntry> ascending);
    /// <summary>Data-relative files that a manager placed in Data, mapped to the owning mod id.</summary>
    IReadOnlyDictionary<string, string> DeployedFiles { get; }
    /// <summary>True when <see cref="DeployedFiles"/> is the authority on which mod wins (Vortex).</summary>
    bool DeploymentDecidesWinners { get; }
    IReadOnlyList<string> Profiles { get; }
    string ActiveProfile { get; }
    void SwitchProfile(string name);
    void CreateProfile(string name, string? copyFrom);
    void RenameProfile(string from, string to);
    void DeleteProfile(string name);
    /// <summary>State files worth snapshotting before a change.</summary>
    IEnumerable<string> StateFiles { get; }
}

public sealed class ReadOnlyWorkspaceException(string why) : InvalidOperationException(why);

public sealed class ModOrganizerWorkspace : IWorkspace
{
    private readonly string _profiles, _overwrite; private string _profile;
    private readonly Dictionary<int, string> _categories = [];
    public WorkspaceKind Kind => WorkspaceKind.ModOrganizer2;
    public string InstanceIni { get; }
    public string ModsPath { get; }
    public string GamePath { get; }
    public string Title => $"Mod Organizer 2: {Path.GetFileName(Path.GetDirectoryName(InstanceIni))}";
    public string? ReadOnlyReason => System.Diagnostics.Process.GetProcessesByName("ModOrganizer").Length > 0
        ? "Mod Organizer 2 is running and would overwrite these changes. Close it first." : null;
    private string ProfileDir => Path.Combine(_profiles, _profile);
    public string PluginsTxt => Path.Combine(ProfileDir, "plugins.txt");
    public string? LoadOrderTxt => Path.Combine(ProfileDir, "loadorder.txt");
    private string ModList => Path.Combine(ProfileDir, "modlist.txt");
    public IReadOnlyDictionary<string, string> DeployedFiles { get; } = new Dictionary<string, string>();
    public bool DeploymentDecidesWinners => false;
    public IEnumerable<string> StateFiles => [ModList, PluginsTxt, LoadOrderTxt!];

    public ModOrganizerWorkspace(string instanceIni, string? profile = null)
    {
        InstanceIni = Path.GetFullPath(instanceIni);
        if (!File.Exists(InstanceIni)) throw new FileNotFoundException("ModOrganizer.ini was not found.", InstanceIni);
        var ini = IniFile.Load(InstanceIni);
        string Unescape(string s) => s.Replace(@"\\", @"\").Replace('/', '\\');
        var root = Unescape(ini.Get("Settings", "base_directory") ?? Path.GetDirectoryName(InstanceIni)!);
        string Dir(string key, string def) => ini.Get("Settings", key) is { Length: > 0 } v ? Unescape(v).Replace("%BASE_DIR%", root) : Path.Combine(root, def);
        GamePath = Unescape(ini.Get("General", "gamePath") ?? "");
        ModsPath = Dir("mod_directory", "mods"); _profiles = Dir("profiles_directory", "profiles"); _overwrite = Dir("overwrite_directory", "overwrite");
        if (!Directory.Exists(_profiles)) throw new DirectoryNotFoundException($"MO2 profiles folder not found: {_profiles}");
        var all = Profiles;
        _profile = new[] { profile, ini.Get("General", "selected_profile"), "Default" }.FirstOrDefault(p => p is not null && all.Contains(p, StringComparer.OrdinalIgnoreCase))
            ?? all.FirstOrDefault() ?? throw new InvalidDataException("This MO2 instance has no profiles.");
        var cat = Path.Combine(root, "categories.dat");
        if (File.Exists(cat)) foreach (var l in File.ReadLines(cat)) { var p = l.Split('|'); if (p.Length > 1 && int.TryParse(p[0], out var id)) _categories[id] = p[1]; }
    }
    public static IEnumerable<string> FindInstances()
    {
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModOrganizer");
        if (!Directory.Exists(root)) yield break;
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var ini = Path.Combine(d, "ModOrganizer.ini");
            if (File.Exists(ini) && (IniFile.Load(ini).Get("General", "gameName") ?? "").Contains("Skyrim Special Edition", StringComparison.OrdinalIgnoreCase)) yield return ini;
        }
    }
    private static List<(char Flag, string Name)> ReadList(string path) => !File.Exists(path) ? [] :
        File.ReadLines(path).Where(l => l.Length > 1 && l[0] is '+' or '-' or '*').Select(l => (l[0], l[1..].Trim())).ToList();

    public List<ModEntry> LoadMods()
    {
        var listed = ReadList(ModList); listed.Reverse(); // the file stores the highest priority first
        var onDisk = Directory.Exists(ModsPath) ? new DirectoryInfo(ModsPath).GetDirectories().ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase) : [];
        var r = new List<ModEntry>();
        foreach (var (flag, name) in listed) if (flag != '*' && onDisk.Remove(name, out var dir)) r.Add(Make(dir, flag == '+', r.Count));
        foreach (var d in onDisk.Values.OrderBy(d => d.CreationTimeUtc)) r.Add(Make(d, false, r.Count));
        if (Directory.Exists(_overwrite) && Directory.EnumerateFileSystemEntries(_overwrite).Any())
            r.Add(new ModEntry { Id = "::overwrite", Name = "Overwrite", RootPath = _overwrite, Kind = ModKind.Overwrite, Enabled = true, Priority = r.Count });
        return r;
    }
    private ModEntry Make(DirectoryInfo d, bool on, int prio)
    {
        var sep = d.Name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase);
        var meta = IniFile.Load(Path.Combine(d.FullName, "meta.ini"));
        var cat = (meta.Get("General", "category") ?? "").Split(',').Select(c => int.TryParse(c, out var i) && _categories.TryGetValue(i, out var n) ? n : null).FirstOrDefault(n => n is not null);
        return new ModEntry
        {
            Id = d.Name, Name = sep ? d.Name[..^10] : d.Name, RootPath = d.FullName, Kind = sep ? ModKind.Separator : ModKind.Managed, Enabled = on && !sep, Priority = prio,
            Version = meta.Get("General", "version") ?? "", NexusId = meta.Get("General", "modid") is { } id && id is not ("0" or "-1") ? id : null,
            Category = cat ?? "", InstallationFile = meta.Get("General", "installationFile"), InstallDate = d.CreationTime
        };
    }
    public void SaveMods(IReadOnlyList<ModEntry> ascending)
    {
        if (ReadOnlyReason is { } why) throw new ReadOnlyWorkspaceException(why);
        var foreign = ReadList(ModList).Where(l => l.Flag == '*').Select(l => "*" + l.Name); // DLC/CC lines MO2 keeps for itself
        var lines = ascending.Where(m => m.Kind is ModKind.Managed or ModKind.Separator).Reverse().Select(m => (m.Enabled ? "+" : "-") + m.Id);
        SafeFile.WriteAllText(ModList, "# This file was automatically generated by Mod Organizer.\r\n" + string.Concat(lines.Concat(foreign).Select(l => l + "\r\n")));
    }
    public IReadOnlyList<string> Profiles => new DirectoryInfo(_profiles).GetDirectories().Where(d => File.Exists(Path.Combine(d.FullName, "modlist.txt"))).Select(d => d.Name).Order().ToList();
    public string ActiveProfile => _profile;
    public void SwitchProfile(string name) => _profile = Profiles.First(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
    public void CreateProfile(string name, string? copyFrom)
    {
        var target = Path.Combine(_profiles, SafeFile.SanitizeName(name));
        if (Directory.Exists(target)) throw new InvalidOperationException($"A profile named '{name}' already exists.");
        Directory.CreateDirectory(target);
        if (copyFrom is not null) foreach (var f in Directory.EnumerateFiles(Path.Combine(_profiles, copyFrom))) File.Copy(f, Path.Combine(target, Path.GetFileName(f)));
        else SafeFile.WriteAllText(Path.Combine(target, "modlist.txt"), "# This file was automatically generated by Mod Organizer.\r\n" +
            string.Concat(LoadMods().Where(m => m.Kind is ModKind.Managed or ModKind.Separator).Reverse().Select(m => $"-{m.Id}\r\n")));
    }
    public void RenameProfile(string from, string to)
    {
        if (ReadOnlyReason is { } why) throw new ReadOnlyWorkspaceException(why);
        var t = Path.Combine(_profiles, SafeFile.SanitizeName(to)); Directory.Move(Path.Combine(_profiles, from), t);
        if (_profile.Equals(from, StringComparison.OrdinalIgnoreCase)) _profile = Path.GetFileName(t);
    }
    public void DeleteProfile(string name)
    {
        if (ReadOnlyReason is { } why) throw new ReadOnlyWorkspaceException(why);
        if (name.Equals(_profile, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Switch to another profile before deleting this one.");
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(Path.Combine(_profiles, name), Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}

/// <summary>
/// Read-only view of a Vortex setup. Vortex keeps rules and enabled state in a private LevelDB database, so the deployment
/// manifest it writes into Data is used as the source of truth for what is enabled and which mod wins.
/// </summary>
public sealed class VortexWorkspace : IWorkspace
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);
    public WorkspaceKind Kind => WorkspaceKind.Vortex;
    public string Title => "Vortex (read-only)";
    public string ModsPath { get; }
    public string? ReadOnlyReason => "Vortex stores mod state in its own database. Enable, disable and order mods in Vortex; everything here stays available for analysis.";
    public string PluginsTxt { get; }
    public string? LoadOrderTxt { get; }
    public IReadOnlyDictionary<string, string> DeployedFiles => _files;
    public bool DeploymentDecidesWinners => true;
    public IReadOnlyList<string> Profiles => ["Current Vortex deployment"];
    public string ActiveProfile => Profiles[0];
    public IEnumerable<string> StateFiles => [PluginsTxt];

    public VortexWorkspace(GameInstall game, string? staging = null)
    {
        var manifest = Path.Combine(game.DataPath, "vortex.deployment.json");
        string? fromManifest = null;
        if (File.Exists(manifest))
        {
            using var d = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifest));
            if (d.RootElement.TryGetProperty("stagingPath", out var s)) fromManifest = s.GetString();
            if (d.RootElement.TryGetProperty("files", out var fs))
                foreach (var f in fs.EnumerateArray())
                    if (f.TryGetProperty("relPath", out var r) && f.TryGetProperty("source", out var src) && r.GetString() is { } rel) _files[rel.Replace('/', '\\')] = src.GetString() ?? "";
        }
        ModsPath = staging ?? fromManifest ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex", "skyrimse", "mods");
        if (!Directory.Exists(ModsPath)) throw new DirectoryNotFoundException($"Vortex staging folder not found: {ModsPath}");
        PluginsTxt = Path.Combine(game.LocalAppDataPath, "plugins.txt"); LoadOrderTxt = Path.Combine(game.LocalAppDataPath, "loadorder.txt");
    }
    public static bool IsPresent(GameInstall g) => File.Exists(Path.Combine(g.DataPath, "vortex.deployment.json"))
        || Directory.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vortex", "skyrimse", "mods"));
    public List<ModEntry> LoadMods()
    {
        var on = _files.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new DirectoryInfo(ModsPath).GetDirectories().Where(d => !d.Name.StartsWith("__")).OrderBy(d => on.Contains(d.Name)).ThenBy(d => d.CreationTimeUtc)
            .Select((d, i) => new ModEntry { Id = d.Name, Name = d.Name, RootPath = d.FullName, Kind = ModKind.Managed, Enabled = on.Contains(d.Name), Priority = i, InstallDate = d.CreationTime }).ToList();
    }
    private Exception No() => new ReadOnlyWorkspaceException(ReadOnlyReason!);
    public void SaveMods(IReadOnlyList<ModEntry> ascending) => throw No();
    public void SwitchProfile(string name) { }
    public void CreateProfile(string name, string? copyFrom) => throw No();
    public void RenameProfile(string from, string to) => throw No();
    public void DeleteProfile(string name) => throw No();
}
