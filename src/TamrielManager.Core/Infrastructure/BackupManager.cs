namespace TamrielManager.Core.Infrastructure;

public sealed class BackupInfo
{
    public string Id { get; set; } = ""; public DateTime Created { get; set; } public string Reason { get; set; } = "";
    public Dictionary<string, string?> Files { get; set; } = []; // original path → stored name (null: file did not exist)
}

/// <summary>Snapshots of state files (mod lists, plugin lists, profiles). Mod contents are never part of a snapshot.</summary>
public sealed class BackupManager(string root)
{
    private const int Keep = 200;
    public BackupInfo Create(string reason, IEnumerable<string> files)
    {
        var b = new BackupInfo { Created = DateTime.Now, Reason = reason, Id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N")[..4] };
        var dir = Path.Combine(root, b.Id); Directory.CreateDirectory(dir); int i = 0;
        foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
            if (File.Exists(f)) { var n = $"{i++:D2}_{Path.GetFileName(f)}"; File.Copy(f, Path.Combine(dir, n)); b.Files[f] = n; } else b.Files[f] = null;
        Json.Save(Path.Combine(dir, "backup.json"), b);
        foreach (var old in List().Skip(Keep)) Directory.Delete(Path.Combine(root, old.Id), true);
        return b;
    }
    public IReadOnlyList<BackupInfo> List() => Directory.EnumerateDirectories(root).Select(d => Json.Load<BackupInfo>(Path.Combine(d, "backup.json"))).OfType<BackupInfo>().OrderByDescending(b => b.Id).ToList();
    /// <summary>Restores state files, after snapshotting the present state so a restore can itself be undone.</summary>
    public void Restore(BackupInfo b)
    {
        Create($"Before restoring backup from {b.Created:g}", b.Files.Keys);
        foreach (var (path, stored) in b.Files)
        {
            // The deployment manifest describes what is physically in Data and must not travel back in time.
            if (stored is null || Path.GetFileName(path).Equals("deployment.json", StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!); var tmp = path + ".tm-tmp"; File.Copy(Path.Combine(root, b.Id, stored), tmp, true); File.Move(tmp, path, true);
        }
        Log.Info($"Restored backup {b.Id} ({b.Reason})");
    }
}
