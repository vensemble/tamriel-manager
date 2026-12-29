using System.Xml.Linq;

namespace TamrielManager.Core.Install;

public enum FomodGroupType { SelectAny, SelectAll, SelectExactlyOne, SelectAtMostOne, SelectAtLeastOne }
public enum FomodOptionType { Optional, Required, Recommended, NotUsable, CouldBeUsable }
public sealed record FomodFile(string Source, string Destination, int Priority, bool IsFolder, bool Always, bool IfUsable);
public sealed class FomodOption
{
    public string Name { get; init; } = ""; public string Description { get; init; } = ""; public string? Image { get; init; }
    public List<FomodFile> Files { get; init; } = []; public Dictionary<string, string> Flags { get; init; } = [];
    internal XElement? TypeDescriptor { get; init; } public bool Selected { get; set; }
}
public sealed record FomodGroup(string Name, FomodGroupType Type, IReadOnlyList<FomodOption> Options);
public sealed class FomodStep { public string Name { get; init; } = ""; public IReadOnlyList<FomodGroup> Groups { get; init; } = []; internal XElement? Visible { get; init; } }

/// <summary>Interprets fomod/ModuleConfig.xml (schema 5.x): steps, visibility, flags, dependency types and conditional files.</summary>
public sealed class FomodInstaller
{
    private readonly XElement _root; private readonly Func<string, string> _fileState; private readonly Version _game;
    public string ModuleName { get; } public IReadOnlyList<FomodStep> Steps { get; }

    /// <param name="fileState">Returns "Active", "Inactive" or "Missing" for a Data-relative file.</param>
    public FomodInstaller(string moduleConfig, Func<string, string> fileState, Version game)
    {
        _fileState = fileState; _game = game;
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
        using var r = System.Xml.XmlReader.Create(moduleConfig, settings); _root = XDocument.Load(r).Root ?? throw new InvalidDataException("ModuleConfig.xml is empty.");
        ModuleName = C(_root, "moduleName")?.Value.Trim() ?? "Mod installer";
        Steps = Sorted(C(_root, "installSteps"), "installStep").Select(s => new FomodStep
        {
            Name = A(s, "name") ?? "", Visible = C(s, "visible"),
            Groups = Sorted(C(s, "optionalFileGroups"), "group").Select(g => new FomodGroup(A(g, "name") ?? "", Enum.TryParse<FomodGroupType>(A(g, "type"), out var t) ? t : FomodGroupType.SelectAny,
                Sorted(C(g, "plugins"), "plugin").Select(p => new FomodOption
                {
                    Name = A(p, "name") ?? "", Description = C(p, "description")?.Value.Trim() ?? "", Image = A(C(p, "image"), "path"), Files = Files(C(p, "files")), TypeDescriptor = C(p, "typeDescriptor"),
                    Flags = C(p, "conditionFlags")?.Elements().Where(f => A(f, "name") is not null).GroupBy(f => A(f, "name")!).ToDictionary(x => x.Key, x => x.Last().Value.Trim()) ?? []
                }).ToList())).ToList()
        }).ToList();
    }
    private static XElement? C(XElement? e, string n) => e?.Elements().FirstOrDefault(x => x.Name.LocalName == n);
    private static string? A(XElement? e, string n) => e?.Attribute(n)?.Value;
    private static IEnumerable<XElement> Sorted(XElement? parent, string child)
    {
        var l = parent?.Elements().Where(x => x.Name.LocalName == child) ?? [];
        return A(parent, "order") switch { "Explicit" => l, "Descending" => l.OrderByDescending(x => A(x, "name"), StringComparer.OrdinalIgnoreCase), _ => l.OrderBy(x => A(x, "name"), StringComparer.OrdinalIgnoreCase) };
    }
    private static List<FomodFile> Files(XElement? e) => e?.Elements().Where(x => x.Name.LocalName is "file" or "folder").Select(x =>
        new FomodFile((A(x, "source") ?? "").Replace('/', '\\').Trim('\\'), (A(x, "destination") ?? (x.Name.LocalName == "file" ? A(x, "source") : "") ?? "").Replace('/', '\\').Trim('\\'),
            int.TryParse(A(x, "priority"), out var p) ? p : 0, x.Name.LocalName == "folder", A(x, "alwaysInstall") is "true" or "1", A(x, "installIfUsable") is "true" or "1")).ToList() ?? [];

    public string? ModuleRequirementError() => C(_root, "moduleDependencies") is { } d && !Eval(d, new()) ? "The installer reports that its requirements are not met by the current setup." : null;

    /// <summary>Flags set by selections in visible steps before <paramref name="until"/>.</summary>
    public Dictionary<string, string> FlagsBefore(int until)
    {
        var f = new Dictionary<string, string>();
        for (int i = 0; i < until; i++) if (Steps[i].Visible is not { } v || Eval(v, f)) foreach (var o in Steps[i].Groups.SelectMany(g => g.Options).Where(o => o.Selected)) foreach (var (k, val) in o.Flags) f[k] = val;
        return f;
    }
    public bool IsVisible(int step) => Steps[step].Visible is not { } v || Eval(v, FlagsBefore(step));
    public FomodOptionType TypeOf(FomodOption o, Dictionary<string, string> flags)
    {
        var t = A(C(o.TypeDescriptor, "type"), "name");
        if (C(o.TypeDescriptor, "dependencyType") is { } d)
        {
            t = A(C(d, "defaultType"), "name");
            foreach (var p in C(d, "patterns")?.Elements() ?? []) if (C(p, "dependencies") is { } dep && Eval(dep, flags)) { t = A(C(p, "type"), "name"); break; }
        }
        return Enum.TryParse<FomodOptionType>(t, out var r) ? r : FomodOptionType.Optional;
    }
    public void ApplyDefaults(int step)
    {
        var flags = FlagsBefore(step);
        foreach (var g in Steps[step].Groups)
        {
            foreach (var o in g.Options) o.Selected = g.Type == FomodGroupType.SelectAll || TypeOf(o, flags) is FomodOptionType.Required or FomodOptionType.Recommended;
            if (g.Type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtMostOne) { var first = g.Options.FirstOrDefault(o => o.Selected); foreach (var o in g.Options) o.Selected = o == first; }
            if (g.Type is FomodGroupType.SelectExactlyOne or FomodGroupType.SelectAtLeastOne && !g.Options.Any(o => o.Selected) && g.Options.FirstOrDefault(o => TypeOf(o, flags) != FomodOptionType.NotUsable) is { } def) def.Selected = true;
        }
    }
    public string? Validate(int step)
    {
        foreach (var g in Steps[step].Groups)
        {
            int n = g.Options.Count(o => o.Selected);
            if (g.Type == FomodGroupType.SelectExactlyOne && n != 1 && g.Options.Count > 0) return $"Choose exactly one option in “{g.Name}”.";
            if (g.Type == FomodGroupType.SelectAtLeastOne && n == 0 && g.Options.Count > 0) return $"Choose at least one option in “{g.Name}”.";
            if (g.Type == FomodGroupType.SelectAtMostOne && n > 1) return $"Choose at most one option in “{g.Name}”.";
        }
        return null;
    }
    /// <summary>Files to install, lowest priority first so later entries overwrite earlier ones.</summary>
    public IReadOnlyList<FomodFile> Resolve()
    {
        var r = Files(C(_root, "requiredInstallFiles"));
        for (int i = 0; i < Steps.Count; i++)
        {
            bool vis = IsVisible(i); var flags = FlagsBefore(i);
            foreach (var o in Steps[i].Groups.SelectMany(g => g.Options))
                r.AddRange(o.Files.Where(f => vis && o.Selected || f.Always || f.IfUsable && TypeOf(o, flags) != FomodOptionType.NotUsable));
        }
        var all = FlagsBefore(Steps.Count);
        foreach (var p in C(C(_root, "conditionalFileInstalls"), "patterns")?.Elements() ?? []) if (C(p, "dependencies") is not { } d || Eval(d, all)) r.AddRange(Files(C(p, "files")));
        return r.Select((f, i) => (f, i)).OrderBy(x => x.f.Priority).ThenBy(x => x.i).Select(x => x.f).ToList();
    }
    private bool Eval(XElement e, Dictionary<string, string> flags)
    {
        bool One(XElement x) => x.Name.LocalName switch
        {
            "flagDependency" => (flags.GetValueOrDefault(A(x, "flag") ?? "") ?? "") == (A(x, "value") ?? ""),
            "fileDependency" => _fileState((A(x, "file") ?? "").Replace('/', '\\')).Equals(A(x, "state"), StringComparison.OrdinalIgnoreCase),
            "gameDependency" => !Version.TryParse(A(x, "version"), out var v) || _game >= v,
            "dependencies" or "visible" or "moduleDependencies" => Eval(x, flags),
            _ => true // script extender / manager version checks cannot be verified here and are treated as satisfied
        };
        var kids = e.Elements().ToList(); if (kids.Count == 0) return true;
        return A(e, "operator") == "Or" ? kids.Any(One) : kids.All(One);
    }
}
