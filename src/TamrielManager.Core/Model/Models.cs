namespace TamrielManager.Core.Model;

/// <summary>Shared colour semantics: Ok=green, Info=blue, Warning=yellow, Critical=red, Disabled=gray.</summary>
public enum Severity { Disabled = 0, Ok = 1, Info = 2, Warning = 3, Critical = 4 }

public enum ModKind
{
    /// <summary>Base game, DLC and Creation Club content. Never modified by this application.</summary>
    Game,
    /// <summary>Files found in Data that no mod manager claims.</summary>
    Unmanaged,
    /// <summary>Mod living in a staging folder controlled by the active provider.</summary>
    Managed,
    /// <summary>MO2 overwrite folder.</summary>
    Overwrite,
    /// <summary>MO2 separator: organisational only.</summary>
    Separator
}

public sealed class ModEntry
{
    public required string Id { get; init; }
    public required string Name { get; set; }
    /// <summary>Directory whose contents map onto Data.</summary>
    public required string RootPath { get; set; }
    public required ModKind Kind { get; init; }
    public bool Enabled { get; set; }
    /// <summary>Install priority: higher wins loose-file conflicts. Unrelated to plugin load order.</summary>
    public int Priority { get; set; }
    public string Category { get; set; } = "";
    public string Version { get; set; } = "";
    public string Notes { get; set; } = "";
    public string? NexusId { get; set; }
    public string? InstallationFile { get; set; }
    public DateTime? InstallDate { get; set; }
    /// <summary>For Unmanaged/Game entries only: explicit list of files (relative to RootPath) that belong to the entry.</summary>
    public IReadOnlyList<LooseFile>? ExplicitFiles { get; set; }
    public IReadOnlyList<LooseFile> Files { get; set; } = [];
    public long TotalSize { get; set; }
    public bool IsMod => Kind is ModKind.Managed or ModKind.Unmanaged or ModKind.Overwrite;
    public override string ToString() => Name;
}

/// <param name="RelativePath">Data-relative path, backslash separated, original casing.</param>
public readonly record struct LooseFile(string RelativePath, long Size, DateTime ModifiedUtc);

public sealed class GameInstall
{
    public required string RootPath { get; init; }
    public string DataPath => Path.Combine(RootPath, "Data");
    public string ExePath => Path.Combine(RootPath, "SkyrimSE.exe");
    public Version Version { get; init; } = new(0, 0);
    public string Store { get; init; } = "Unknown";
    public string Language { get; init; } = "ENGLISH";
    public required string LocalAppDataPath { get; init; }
    public required string DocumentsPath { get; init; }
    /// <summary>Runtime branch 1.6+ is the "Anniversary" code base, regardless of whether the paid upgrade is owned.</summary>
    public bool IsAnniversaryRuntime => Version >= new Version(1, 6);
    /// <summary>Plugin header 1.71 / extended light FormID range arrived with runtime 1.6.1130.</summary>
    public bool SupportsHeader171 => Version >= new Version(1, 6, 1130);
    public int CreationClubPlugins { get; init; }
    public string EditionText => IsAnniversaryRuntime
        ? $"Skyrim Special Edition {Version}" + (CreationClubPlugins >= 70 ? " (Anniversary Upgrade)" : "")
        : $"Skyrim Special Edition {Version}";
    public IReadOnlyList<string> IniArchives { get; init; } = [];
    public IReadOnlyList<string> CccPlugins { get; init; } = [];
    public override string ToString() => $"{EditionText}, {RootPath}";
}
