<p align="center"><img src="assets/logo.png" width="128" alt="Tamriel Manager logo"></p>
<h1 align="center">Tamriel Manager</h1>
<p align="center">A mod manager and conflict analyzer for Skyrim Special Edition and Anniversary Edition.<br>See which mod changes what, which change wins, and what to do about it.</p>
<p align="center"><a href="#install">Install</a> · <a href="#guide">Guide</a> · <a href="#performance">Performance</a> · <a href="#architecture">Architecture</a> · <a href="#build">Build</a> · <a href="#limits">Limits</a></p>

![Dashboard in the dark theme](docs/screenshots/dashboard.png)

Skyrim setups break quietly: one mod's texture hides another's, or the last plugin throws away a balance change three others relied on. Tamriel Manager reads the game's files, your mods, their plugins and their archives, and shows the result field by field. Every number comes from your own files.

The dashboard sky shows the state of your setup: green when nothing is wrong, amber when something needs a look, red when the game is likely to break.

## Features

**Conflict analysis**
- Finds files that several mods provide, shows which copy the game uses, and says why it wins.
- Compares plugin records field by field and reports a conflict only when a mod's change is actually lost.
- Recognizes compatibility patches and harmless overrides, so they don't look like errors.
- Draws a map of which mods affect each other.

**Mod and plugin management**
- Installs ZIP, 7z, RAR and FOMOD packages; handles priorities, categories, notes and bulk changes.
- Drag-and-drop load order, missing and circular masters, light plugin slots, and sorting with the LOOT masterlist.
- Works on its own, edits an existing Mod Organizer 2 instance, or analyzes a Vortex setup.
- Profiles for different playthroughs, with a backup before every change.

**Looking inside files**
- Previews textures, 3D meshes, compiled script structure, text and WAV audio.
- Opens BSA archives without extracting them.
- Compares mods side by side: files, images, text and records.

**Interface**
- Dark and light themes, a command palette (`Ctrl+K`), collapsible navigation, resizable columns and full keyboard shortcuts.
- Animations follow the Windows "Animation effects" setting.

## Screenshots

These were taken by the program itself on a demo setup: a real Skyrim installation with 22 mods generated for this purpose. The mods are not real releases.

| | |
|---|---|
| ![File conflicts](docs/screenshots/file-conflicts.png) **File conflicts**, with both versions side by side | ![Record conflicts](docs/screenshots/record-conflicts.png) **Record conflicts**: red was lost, green wins |
| ![Mod Manager](docs/screenshots/mods.png) **Mod Manager** | ![Plugin Manager](docs/screenshots/plugins.png) **Plugin Manager** |
| ![Conflict map](docs/screenshots/conflict-map.png) **Conflict map** | ![Diagnostics](docs/screenshots/diagnostics.png) **Diagnostics** with a suggested fix |
| ![Mod Comparison](docs/screenshots/compare.png) **Mod Comparison** | ![Command palette](docs/screenshots/command-palette.png) **Command palette** |
| ![Light theme](docs/screenshots/dashboard-light.png) **Light theme** | ![File Explorer](docs/screenshots/file-explorer-light.png) **File Explorer** with a mesh preview |

<h2 id="install">Install</h2>

1. Download `TamrielManager.exe` from the repository's **Releases** page.
2. Run it. There is no installer, and .NET is included.

You need 64-bit Windows 10 or 11 and Skyrim Special Edition. The program is not code-signed, so Windows SmartScreen may ask you to confirm the first start.

On first start it looks for Skyrim and opens a standalone setup. If you already use a mod manager, choose it under **Settings**:

| Setup | What the app can do |
|---|---|
| Tamriel Manager | Install, order and uninstall mods, and link them into `Data` when you press **Deploy** |
| Mod Organizer 2 | Read and edit an existing instance and its profiles. Locked while MO2 is running |
| Vortex | Analysis only. Vortex decides which files win |

<h2 id="guide">Guide</h2>

### Two orders, two effects

- **Install priority** (Mod Manager) decides which mod's *files* win: textures, meshes, scripts. The highest number wins, and loose files beat archives.
- **Load order** (Plugin Manager) decides which plugin's *records* win: characters, weapons, places. The last plugin wins.

### Example: two mods change the same sword

`Balanced Blades` raises the steel sword's damage from 8 to 11. `Rare Loot` loads later and doubles its price, but carries the original damage.

1. The dashboard lists *May need a patch: Balanced Blades.esp*.
2. **Conflict Analyzer › Plugin records** shows the sword. Damage 11 is red (lost) and 8 is green (in use).
3. Move `Balanced Blades` below `Rare Loot` to keep the damage, or use a patch that has both changes.

### Example: choosing between two textures

Select the file under **Conflict Analyzer › Files** to see both images. Give the mod you prefer the higher priority in the Mod Manager, by dragging it or with **Set priority**.

### Status colours

| Colour | Meaning |
|---|---|
| Green | No detected problems |
| Blue | Information, such as patches and harmless overrides |
| Yellow | Needs attention |
| Red | Serious problem, such as a missing master |
| Gray | Disabled |

A clean result means no *detected* problems. Reading files cannot prove how scripts behave in the game.

### Shortcuts

`Ctrl+K` search everything · `Ctrl+1`–`9` pages · `Ctrl+B` navigation · `F5` rescan · `F6` analyze · `Space` toggle selected mods or plugins · `Del` uninstall

### Your files are safe

- Original game files are never replaced or deleted. Mods that try are held back and reported.
- Files of yours that are in the way are moved aside, and put back when the mod is disabled.
- Deployment keeps a journal, so an interrupted one can be undone under **Profiles**.
- Uninstalled mods go to the Recycle Bin.
- Settings, logs and backups are in `%LOCALAPPDATA%\TamrielManager`.

<h2 id="performance">Performance</h2>

Version 2 was profiled against version 1 on the same 12-core PC with the same data. Both found exactly the same conflicts.

| Test (Release builds, whole analysis) | Version 1 | Version 2 |
|---|---|---|
| Real game + 9 small mods | 5.5 s, 376 MB | **1.6 s, 268 MB** |
| 600 generated mods, 48,006 files, 13,439 overridden records | 13.1 s, 995 MB | **7.0 s, 531 MB** |

What changed:

- **Archive directories:** Mutagen's general reader took about 6 s to list the game's 248,000 archived files. A dedicated BSA directory reader does it in about 0.14 s. It was checked against Mutagen on every archive of a real installation: same file lists, and 635 sampled files with identical contents.
- **Records:** byte-identical copies of a record are decoded once. The generated test has many such copies, so real setups may gain less from this.
- **Memory:** repeated strings are shared, and records are compared in smaller batches.
- **Startup:** the program is compiled ahead of time (ReadyToRun).

**Why not Rust?** It was considered. The largest cost was a slow algorithm, which was fixed in C#. Most of the rest is decoding about 120 record types with Mutagen. Rewriting that in Rust would mean giving up a well-tested library for a new one, with a real risk of wrong results.

<h2 id="architecture">Architecture</h2>

```mermaid
flowchart LR
  App[App: WPF interface] --> Core
  Cli[Cli: command line] --> Core
  subgraph Core[Core: no interface code]
    D[Detection] --> W[Workspaces: own, MO2, Vortex]
    W --> F[File conflicts]
    A[Archives] --> F
    W --> P[Plugins and load order] --> R[Record conflicts]
    F --> G[Diagnostics]
    R --> G
    W --> I[Install, deploy, backups]
  end
```

| Folder | Contents |
|---|---|
| `src/TamrielManager.Core` | All engines, usable without the interface |
| `src/TamrielManager.App` | Desktop application |
| `src/TamrielManager.Cli` | `tamriel-cli detect` and `tamriel-cli analyze [--mo2 ini] [--game folder] [--no-records]` |
| `tests/TamrielManager.Tests` | Tests on generated plugins and archives in temporary folders |
| `tools/BrandKit` | Draws the logo and icon from the same code the app uses |

**How files are compared:** every loose file and archive entry is ranked the way the game loads it. Files of equal size are hashed with SHA-256, so identical copies are not called conflicts. Mesh previews run in a separate process, so a damaged mesh cannot crash the app.

**Built with** C#, .NET 10 and WPF, [Mutagen](https://github.com/Mutagen-Modding/Mutagen), [NiflySharp](https://github.com/ousnius/NiflySharp), [Pfim](https://github.com/nickbabcock/Pfim), [SharpCompress](https://github.com/adamhathcock/sharpcompress), [YamlDotNet](https://github.com/aaubry/YamlDotNet), [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) and the [Jost*](https://github.com/indestructible-type/Jost) typeface.

<h2 id="build">Build</h2>

With the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows:

```
dotnet test tests/TamrielManager.Tests
dotnet publish src/TamrielManager.App -c Release -o dist
```

The second command creates one self-contained `dist/TamrielManager.exe`.

For development, set `TM_HOME` to a folder to keep settings separate from your own. `TamrielManager.exe --screenshots <folder> [--pages Mods,Files]` renders pages to PNG. After changing the logo, run `dotnet run --project tools/BrandKit -- src/TamrielManager.App/Assets/app.ico assets/logo.png`.

<h2 id="limits">Limits</h2>

- **LOOT:** its masterlist is used, but this app does the sorting. LOOT also compares record overlaps, so its order can differ.
- **FOMOD:** requirements for script extender and manager versions are not checked.
- **Scripts:** variables, properties and functions are shown, not source code.
- **Little or no real-world testing yet:** RAR and BA2 files, GOG and Epic copies of the game, and Vortex setups.

Not built yet: script decompilation, animation previews, playback of XWM and FUZ audio, BSA packing, and merged or bashed patches.

## Licence

[GPL-3.0](LICENSE), as required by Mutagen. See [third-party components](THIRD-PARTY-NOTICES.md). Not affiliated with Bethesda Softworks.
