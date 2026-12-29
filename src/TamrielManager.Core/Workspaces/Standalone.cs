using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Model;
using TamrielManager.Core.Plugins;

namespace TamrielManager.Core.Workspaces;

public sealed class ProfileMod { public string Id { get; set; } = ""; public bool Enabled { get; set; } }
public sealed class ProfilePlugin { public string Name { get; set; } = ""; public bool Active { get; set; } }
public sealed class StandaloneProfile
{
    public string Name { get; set; } = "Default";
    public List<ProfileMod> Mods { get; set; } = [];
    public List<ProfilePlugin> Plugins { get; set; } = [];
    public DateTime Created { get; set; } = DateTime.Now;
}
public sealed class ModMeta
{
    public string Name { get; set; } = ""; public string Version { get; set; } = ""; public string Category { get; set; } = "";
    public string? NexusId { get; set; } public string? InstallationFile { get; set; } public DateTime InstallDate { get; set; } = DateTime.Now;
}

/// <summary>
/// The application's own mod management: mods live in a staging folder and are linked into Data on Deploy.
/// </summary>
public sealed class StandaloneWorkspace : IWorkspace
{
    private readonly string _profileDir, _activeFile; private StandaloneProfile _current;
    public GameInstall Game { get; }
    public Deployer Deployer { get; }
    public WorkspaceKind Kind => WorkspaceKind.Standalone;
    public string Title => "Tamriel Manager (standalone)";
    public string ModsPath { get; }
    public string? ReadOnlyReason => null;
    public string PluginsTxt => Path.Combine(Game.LocalAppDataPath, "plugins.txt");
    public string? LoadOrderTxt => null;
    public bool DeploymentDecidesWinners => false;
    public IReadOnlyDictionary<string, string> DeployedFiles => Deployer.Manifest.Files.ToDictionary(f => f.Key, f => f.Value.Mod, StringComparer.OrdinalIgnoreCase);
    public IEnumerable<string> StateFiles => [ProfileFile(_current.Name), PluginsTxt, Deployer.ManifestPath];

    public StandaloneWorkspace(GameInstall game, string modsPath, AppPaths paths)
    {
        Game = game; ModsPath = modsPath;
        var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(game.RootPath.ToLowerInvariant())))[..10];
        _profileDir = Path.Combine(paths.Profiles, key); Directory.CreateDirectory(_profileDir); _activeFile = Path.Combine(_profileDir, "active.txt");
        Deployer = new Deployer(game, Path.Combine(paths.State, key), modsPath);
        var name = File.Exists(_activeFile) ? File.ReadAllText(_activeFile).Trim() : "Default";
        _current = Json.Load<StandaloneProfile>(ProfileFile(name)) ?? new StandaloneProfile { Name = name, Plugins = Live() };
        if (!File.Exists(ProfileFile(_current.Name))) Persist();
    }
    /// <summary>Staging must share a volume with the game for hard links, so default to a sibling of the game folder's drive root.</summary>
    public static string SuggestModsPath(GameInstall g) => Path.Combine(Path.GetPathRoot(g.RootPath)!, "TamrielManager", "SkyrimSE", "mods");
    private string ProfileFile(string n) => Path.Combine(_profileDir, SafeFile.SanitizeName(n) + ".json");
    private List<ProfilePlugin> Live() => LoadOrder.ReadPluginsTxt(PluginsTxt).Select(p => new ProfilePlugin { Name = p.Name, Active = p.Active }).ToList();
    private void Persist() { Json.Save(ProfileFile(_current.Name), _current); SafeFile.WriteAllText(_activeFile, _current.Name); }
    public static string MetaFile(string modDir) => Path.Combine(modDir, "tamriel-meta.json");

    public List<ModEntry> LoadMods()
    {
        var disk = Directory.Exists(ModsPath) ? new DirectoryInfo(ModsPath).GetDirectories().Where(d => !d.Name.StartsWith('.')).ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase) : [];
        var r = new List<ModEntry>();
        foreach (var m in _current.Mods) if (disk.Remove(m.Id, out var d)) r.Add(Make(d, m.Enabled, r.Count));
        foreach (var d in disk.Values.OrderBy(d => d.CreationTimeUtc)) r.Add(Make(d, false, r.Count));
        return r;
    }
    private static ModEntry Make(DirectoryInfo d, bool on, int p)
    {
        var m = Json.Load<ModMeta>(MetaFile(d.FullName));
        return new ModEntry { Id = d.Name, Name = string.IsNullOrEmpty(m?.Name) ? d.Name : m.Name, RootPath = d.FullName, Kind = ModKind.Managed, Enabled = on, Priority = p,
            Version = m?.Version ?? "", Category = m?.Category ?? "", NexusId = m?.NexusId, InstallationFile = m?.InstallationFile, InstallDate = m?.InstallDate ?? d.CreationTime };
    }
    public void SaveMods(IReadOnlyList<ModEntry> ascending)
    {
        _current.Mods = ascending.Where(m => m.Kind == ModKind.Managed).Select(m => new ProfileMod { Id = m.Id, Enabled = m.Enabled }).ToList(); Persist();
    }
    /// <summary>Called after plugins.txt changes so the profile remembers its own load order.</summary>
    public void CapturePlugins() { _current.Plugins = Live(); Persist(); }

    public IReadOnlyList<string> Profiles => Directory.EnumerateFiles(_profileDir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).Order().ToList();
    public string ActiveProfile => _current.Name;
    public void SwitchProfile(string name)
    {
        var next = Json.Load<StandaloneProfile>(ProfileFile(name)) ?? throw new FileNotFoundException($"Profile '{name}' could not be read.");
        CapturePlugins(); next.Name = name; _current = next; Persist();
        SafeFile.WriteAllText(PluginsTxt, "# This file is used by Skyrim to keep track of your downloaded content.\r\n" + string.Concat(next.Plugins.Select(p => (p.Active ? "*" : "") + p.Name + "\r\n")));
    }
    public void CreateProfile(string name, string? copyFrom)
    {
        name = SafeFile.SanitizeName(name); if (File.Exists(ProfileFile(name))) throw new InvalidOperationException($"A profile named '{name}' already exists.");
        if (copyFrom == _current.Name) CapturePlugins();
        var p = copyFrom is null ? new StandaloneProfile() : Json.Load<StandaloneProfile>(ProfileFile(copyFrom)) ?? throw new FileNotFoundException(copyFrom);
        p.Name = name; p.Created = DateTime.Now; Json.Save(ProfileFile(name), p);
    }
    public void RenameProfile(string from, string to)
    {
        to = SafeFile.SanitizeName(to); if (File.Exists(ProfileFile(to))) throw new InvalidOperationException($"A profile named '{to}' already exists.");
        File.Move(ProfileFile(from), ProfileFile(to)); var p = Json.Load<StandaloneProfile>(ProfileFile(to))!; p.Name = to; Json.Save(ProfileFile(to), p);
        if (_current.Name == from) { _current = p; Persist(); }
    }
    public void DeleteProfile(string name)
    {
        if (name == _current.Name) throw new InvalidOperationException("Switch to another profile before deleting this one.");
        Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(ProfileFile(name), Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
    }
}
