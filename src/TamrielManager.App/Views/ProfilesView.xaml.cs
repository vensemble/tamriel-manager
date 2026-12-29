using TamrielManager.Core.Workspaces;

namespace TamrielManager.App.Views;

public partial class ProfilesView : PageBase
{
    public sealed record Row(string Name, string State); private string? Sel => (List.SelectedItem as Row)?.Name;
    public ProfilesView()
    {
        InitializeComponent(); NewB.Click += async (_, _) => { if (Dialogs.Ask("New profile", "Name, for example Survival or Graphics Overhaul") is { } n) await Vm.ProfileOp($"Create profile {n}", w => w.CreateProfile(n, null)); }; CopyB.Click += async (_, _) => { if (Sel is { } s && Dialogs.Ask("Duplicate profile", "Name of the copy", s + " copy") is { } n) await Vm.ProfileOp($"Duplicate profile {s}", w => w.CreateProfile(n, s)); };
        RenB.Click += async (_, _) => { if (Sel is { } s && Dialogs.Ask("Rename profile", "New name", s) is { } n && n != s) await Vm.ProfileOp($"Rename profile {s}", w => w.RenameProfile(s, n)); }; DelB.Click += async (_, _) => { if (Sel is { } s && Dialogs.Confirm($"Delete the profile “{s}”?", "The profile is moved to the Recycle Bin. Your mods are not affected.", "Delete", true)) await Vm.ProfileOp($"Delete profile {s}", w => w.DeleteProfile(s)); };
        UseB.Click += async (_, _) => { if (Sel is { } s) await Vm.SwitchProfileAsync(s); }; List.MouseDoubleClick += async (_, _) => { if (Sel is { } s && s != Vm.ActiveProfile) await Vm.SwitchProfileAsync(s); }; List.SelectionChanged += (_, _) => Buttons(); Backs.SelectionChanged += (_, _) => Buttons(); BackB.Click += (_, _) => { if (Vm.Session is { } s) { s.Backups.Create("Manual backup", s.Workspace.StateFiles); Refresh(); Vm.Status = "Backup created"; } };
        RestB.Click += async (_, _) => { if (Backs.SelectedItem is BackupInfo b && Dialogs.Confirm("Restore this backup?", $"Your mod list and load order return to the state before “{b.Reason}” ({b.Created:g}). The current state is backed up first, so you can undo this.", "Restore")) { if (Vm.Session?.Workspace is ModOrganizerWorkspace { ReadOnlyReason: { } w }) { Dialogs.Info("Close Mod Organizer 2 first", w); return; } await Vm.RestoreAsync(b); } };
    }
    private void Buttons() { bool w = Vm.Session is not null && Vm.Session.Workspace.Kind != WorkspaceKind.Vortex; NewB.IsEnabled = w; CopyB.IsEnabled = RenB.IsEnabled = w && Sel is not null; UseB.IsEnabled = DelB.IsEnabled = w && Sel is not null && Sel != Vm.ActiveProfile; RestB.IsEnabled = Backs.SelectedItem is not null; BackB.IsEnabled = Vm.Session is not null; RecB.IsEnabled = Vm.IsStandalone; }
    protected override void Refresh() { List.ItemsSource = Vm.Profiles.Select(p => new Row(p, p == Vm.ActiveProfile ? "Active" : "")).ToList(); var mine = Vm.Session?.Workspace.StateFiles.Select(Path.GetDirectoryName).ToHashSet(StringComparer.OrdinalIgnoreCase); Backs.ItemsSource = Vm.Session?.Backups.List().Where(b => b.Files.Keys.Any(f => mine!.Contains(Path.GetDirectoryName(f)))).ToList(); Buttons(); }
}
