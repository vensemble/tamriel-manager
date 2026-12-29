using TamrielManager.Core.Model;

namespace TamrielManager.Core.Plugins;

public sealed class PluginEntry
{
    public required string Name { get; init; }
    public required string FilePath { get; init; }
    public required ModEntry Owner { get; init; }
    public PluginHeader? Header { get; init; }
    public string? ParseError { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }
    public bool IsOfficial { get; init; }
    /// <summary>Loaded by the engine unconditionally (base game, DLC, Skyrim.ccc entries); plugins.txt cannot disable it.</summary>
    public bool IsImplicit { get; init; }
    public bool Active { get; set; }
    public int LoadIndex { get; set; } = -1;
    public string IndexText { get; set; } = "";

    private string Ext => Path.GetExtension(Name).ToLowerInvariant();
    /// <summary>.esm and .esl extensions are treated as masters by SE whether or not the flag is set.</summary>
    public bool IsMaster => Ext is ".esm" or ".esl" || Header?.Flags.HasFlag(PluginFlags.Master) == true;
    public bool IsLight => Ext == ".esl" || Header?.Flags.HasFlag(PluginFlags.Light) == true;
    public IReadOnlyList<string> Masters => Header?.Masters ?? [];
    public string TypeText => Ext switch
    {
        ".esp" when IsLight && IsMaster => "ESPFE (master)",
        ".esp" when IsLight => "ESPFE",
        ".esp" when IsMaster => "ESP (master)",
        ".esm" when IsLight => "ESM (light)",
        var e => e.TrimStart('.').ToUpperInvariant()
    };
    public override string ToString() => Name;
}
