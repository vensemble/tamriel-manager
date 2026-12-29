using SharpCompress.Archives;
using SharpCompress.Readers;
using TamrielManager.Core.Infrastructure;
using TamrielManager.Core.Plugins;
using TamrielManager.Core.Workspaces;

namespace TamrielManager.Core.Install;

/// <summary>An unpacked package waiting for a decision. Dispose removes the temporary copy.</summary>
public sealed class StagedPackage : IDisposable
{
    public required string SuggestedName { get; init; } public required string Root { get; init; } public required string TempDir { get; init; }
    public string? FomodConfig { get; init; } public string? DataRoot { get; init; } public string? SourceName { get; init; }
    public string? NexusId { get; init; } public string? Version { get; init; }
    public void Dispose() { if (Directory.Exists(TempDir)) try { Directory.Delete(TempDir, true); } catch (IOException e) { Log.Warn($"Temporary folder left behind: {e.Message}"); } }
}

/// <summary>Unpacks zip/7z/rar archives or copies folders, locates the Data root and places the result in the staging folder.</summary>
public static class ModInstaller
{
    private static readonly HashSet<string> DataDirs = new(StringComparer.OrdinalIgnoreCase) { "textures", "meshes", "scripts", "sound", "music", "interface", "strings", "skse", "seq", "shadersfx", "video", "source", "lodsettings", "grass", "dialogueviews", "calientetools", "nemesis_engine", "mcm", "facegen", "tools", "dyndolod", "lightplacer", "pbrnifpatcher", "pbrtexturesets", "platform", "sfx", "materials" };
    private static readonly HashSet<string> DataExt = new(StringComparer.OrdinalIgnoreCase) { ".esp", ".esm", ".esl", ".bsa", ".modgroups" };

    public static StagedPackage Stage(string source, string tempRoot, IProgress<(double, string)>? progress = null, CancellationToken ct = default)
    {
        var temp = Path.Combine(tempRoot, "install-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(temp);
        try
        {
            if (Directory.Exists(source)) CopyTree(source, temp, ct); else Extract(source, temp, progress, ct);
            var name = Directory.Exists(source) ? Path.GetFileName(source.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(source);
            // Nexus names look like "Mod Name-12345-1-2-0-1700000000".
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(?<n>.+?)-(?<id>\d{2,7})-(?<v>[\w\-]+?)-(?<t>\d{9,11})$");
            var fomod = new DirectoryInfo(temp).EnumerateFiles("ModuleConfig.xml", SearchOption.AllDirectories).FirstOrDefault(f => f.Directory!.Name.Equals("fomod", StringComparison.OrdinalIgnoreCase));
            return new StagedPackage
            {
                TempDir = temp, Root = fomod?.Directory!.Parent!.FullName ?? temp, FomodConfig = fomod?.FullName, DataRoot = FindDataRoot(temp), SourceName = Path.GetFileName(source),
                SuggestedName = m.Success ? m.Groups["n"].Value : name, NexusId = m.Success ? m.Groups["id"].Value : null, Version = m.Success ? m.Groups["v"].Value.Replace('-', '.') : null
            };
        }
        catch { Directory.Delete(temp, true); throw; }
    }
    private static void Extract(string file, string temp, IProgress<(double, string)>? progress, CancellationToken ct)
    {
        using var a = ArchiveFactory.Open(file, new ReaderOptions()); long total = Math.Max(1, a.TotalUncompressSize), done = 0;
        var drive = new DriveInfo(Path.GetPathRoot(temp)!); if (drive.AvailableFreeSpace < total + (256L << 20)) throw new IOException($"Not enough free space on {drive.Name} to unpack this mod ({total / 1048576:N0} MB needed).");
        void Write(string? key, long size, Action<Stream> copy)
        {
            ct.ThrowIfCancellationRequested(); if (string.IsNullOrEmpty(key)) return;
            var target = SafeFile.CombineInside(temp, key.Replace('/', '\\')); Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var o = File.Create(target)) copy(o);
            done += size; progress?.Report((Math.Min(1, (double)done / total), "Unpacking " + Path.GetFileName(target)));
        }
        // Solid 7z/rar archives must be read front to back; random access would decompress them quadratically.
        if (a.IsSolid || a.Type == SharpCompress.Common.ArchiveType.SevenZip)
        {
            using var r = a.ExtractAllEntries();
            while (r.MoveToNextEntry()) if (!r.Entry.IsDirectory) Write(r.Entry.Key, r.Entry.Size, s => r.WriteEntryTo(s));
        }
        else foreach (var e in a.Entries.Where(e => !e.IsDirectory)) Write(e.Key, e.Size, s => { using var i = e.OpenEntryStream(); i.CopyTo(s); });
    }
    internal static void CopyTree(string from, string to, CancellationToken ct = default)
    {
        foreach (var f in SafeFile.EnumerateFiles(from))
        { ct.ThrowIfCancellationRequested(); var t = Path.Combine(to, Path.GetRelativePath(from, f.FullName)); Directory.CreateDirectory(Path.GetDirectoryName(t)!); f.CopyTo(t, true); }
    }
    /// <summary>Breadth-first search for the folder that looks like Data. Null means the layout is not recognised.</summary>
    public static string? FindDataRoot(string root)
    {
        var level = new List<DirectoryInfo> { new(root) };
        for (int depth = 0; depth < 4 && level.Count > 0; depth++)
        {
            foreach (var d in level)
            {
                if (d.EnumerateDirectories().FirstOrDefault(x => x.Name.Equals("Data", StringComparison.OrdinalIgnoreCase)) is { } data) return data.FullName;
                if (d.EnumerateDirectories().Any(x => DataDirs.Contains(x.Name)) || d.EnumerateFiles().Any(f => DataExt.Contains(f.Extension))) return d.FullName;
            }
            level = level.SelectMany(d => d.EnumerateDirectories()).ToList();
        }
        return null;
    }

    /// <summary>Moves chosen files into a new mod folder. Fails if the folder exists: replacing a mod is a separate, confirmed action.</summary>
    public static string Commit(StagedPackage pkg, string modsPath, string name, string? contentRoot, IReadOnlyList<FomodFile>? fomod, WorkspaceKind kind)
    {
        name = SafeFile.SanitizeName(name); var target = Path.Combine(modsPath, name);
        if (Directory.Exists(target)) throw new InvalidOperationException($"A mod folder named '{name}' already exists.");
        Directory.CreateDirectory(modsPath); var build = Path.Combine(modsPath, ".installing-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(build);
        try
        {
            if (fomod is null) CopyTree(contentRoot ?? throw new InvalidDataException("No content folder was selected."), build);
            else foreach (var f in fomod)
            {
                var src = SafeFile.CombineInside(pkg.Root, f.Source.Length == 0 ? "." : f.Source + (f.IsFolder ? "\\." : ""));
                if (f.IsFolder) { if (Directory.Exists(src)) CopyTree(src, f.Destination.Length == 0 ? build : SafeFile.CombineInside(build, f.Destination)); else Log.Warn($"Installer refers to a missing folder: {f.Source}"); }
                else if (File.Exists(src)) { var t = SafeFile.CombineInside(build, f.Destination.Length == 0 ? Path.GetFileName(f.Source) : f.Destination); Directory.CreateDirectory(Path.GetDirectoryName(t)!); File.Copy(src, t, true); }
                else Log.Warn($"Installer refers to a missing file: {f.Source}");
            }
            if (!SafeFile.EnumerateFiles(build).Any()) throw new InvalidDataException("Nothing would be installed with these choices.");
            if (kind == WorkspaceKind.ModOrganizer2)
                SafeFile.WriteAllText(Path.Combine(build, "meta.ini"), $"[General]\r\ngameName=SkyrimSE\r\nmodid={pkg.NexusId ?? "0"}\r\nversion={pkg.Version}\r\ninstallationFile={pkg.SourceName}\r\n");
            else Json.Save(StandaloneWorkspace.MetaFile(build), new ModMeta { Name = name, NexusId = pkg.NexusId, Version = pkg.Version ?? "", InstallationFile = pkg.SourceName });
            Directory.Move(build, target); Log.Info($"Installed '{name}' from {pkg.SourceName}"); return target;
        }
        catch { if (Directory.Exists(build)) Directory.Delete(build, true); throw; }
    }
}
