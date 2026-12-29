<p align="center"><img src="assets/banner.png" alt="Tamriel Manager: see what every Skyrim mod changes, and which change wins"></p>

<p align="center">
  <a href="../../releases/latest"><img src="https://img.shields.io/badge/version-2.1.0-3E93A0?style=flat-square" alt="Version 2.1.0"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-1D3B47?style=flat-square" alt="Windows 10 and 11">
  <img src="https://img.shields.io/badge/Skyrim-SE%20%7C%20AE-1D3B47?style=flat-square" alt="Skyrim Special Edition and Anniversary Edition">
  <img src="https://img.shields.io/badge/.NET-10-1D3B47?style=flat-square" alt=".NET 10">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licence-GPL--3.0-C9B98C?style=flat-square" alt="GPL-3.0"></a>
</p>

<p align="center">
  <a href="#features">Features</a> ·
  <a href="#a-look-around">Screenshots</a> ·
  <a href="#installation">Installation</a> ·
  <a href="#configuration">Configuration</a> ·
  <a href="#guide">Guide</a> ·
  <a href="#troubleshooting">Troubleshooting</a> ·
  <a href="#performance">Performance</a> ·
  <a href="#architecture">Architecture</a> ·
  <a href="#building">Building</a>
</p>

Skyrim setups break quietly. One mod's texture hides another's, or the last plugin in the list throws away a change three other mods rely on, and nothing tells you.

**Tamriel Manager is a mod manager and conflict analyzer that does tell you.** It reads the game, your mods, their plugins and their archives, then shows which mod changes what, which change the game actually uses, and what you can do about it. Every result comes from your own files.

![The dashboard, showing one serious problem](docs/screenshots/dashboard.png)

The sky above the dashboard shows the state of your setup before you read a word:

![Green sky: all clear. Amber sky: worth a look. Red sky: fix before playing.](docs/screenshots/sky-states.png)

## Features

<table>
<tr>
<td width="50%" valign="top"><img src="assets/icons/files.svg" alt=""><br><b>File conflicts</b><br>Finds every file that several mods provide, shows which copy the game uses, and explains why that one wins. Identical copies are not reported as conflicts.</td>
<td width="50%" valign="top"><img src="assets/icons/records.svg" alt=""><br><b>Plugin record conflicts</b><br>Compares weapons, characters, quests and other records field by field. You see a conflict only when a mod's change is really lost, and patches are recognized as patches.</td>
</tr>
<tr>
<td valign="top"><img src="assets/icons/map.svg" alt=""><br><b>Conflict map and diagnostics</b><br>Draws which mods affect each other, and lists missing requirements, bad installs and load order mistakes with a suggested fix for each.</td>
<td valign="top"><img src="assets/icons/manage.svg" alt=""><br><b>Mods, plugins and profiles</b><br>Installs ZIP, 7z, RAR and FOMOD mods, orders them by drag and drop, sorts plugins with LOOT's rules, and keeps a separate profile for each playthrough.</td>
</tr>
<tr>
<td valign="top"><img src="assets/icons/inspect.svg" alt=""><br><b>Look inside anything</b><br>Previews textures, 3D meshes, scripts, text and WAV audio, opens BSA archives without extracting them, and compares mods side by side.</td>
<td valign="top"><img src="assets/icons/safe.svg" alt=""><br><b>Careful with your files</b><br>Never replaces or deletes original game files. Backs up your mod list and load order before every change, and can undo an interrupted deployment.</td>
</tr>
</table>

It works on its own, edits an existing **Mod Organizer 2** instance, or analyzes a **Vortex** setup.

## A look around

The program took these pictures itself, on a real Skyrim installation with 22 mods generated for the demo. The mods are not real releases.

**File conflicts.** Both versions of a texture side by side, with the reason one of them wins.

![File conflicts](docs/screenshots/file-conflicts.png)

**Record conflicts.** Red values were lost, green ones are in use.

![Record conflicts](docs/screenshots/record-conflicts.png)

| Mod Manager | Plugin Manager |
|---|---|
| ![Mod Manager](docs/screenshots/mods.png) | ![Plugin Manager](docs/screenshots/plugins.png) |
| **Conflict map** | **Diagnostics** |
| ![Conflict map](docs/screenshots/conflict-map.png) | ![Diagnostics](docs/screenshots/diagnostics.png) |

<details>
<summary><b>More screenshots:</b> comparison, search, archives and the light theme</summary>

| Mod Comparison | Search everything with Ctrl+K |
|---|---|
| ![Mod Comparison](docs/screenshots/compare.png) | ![Command palette](docs/screenshots/command-palette.png) |
| **Archive Browser** | **File Explorer, light theme** |
| ![Archive Browser](docs/screenshots/archives.png) | ![File Explorer](docs/screenshots/file-explorer-light.png) |

![Dashboard in the light theme](docs/screenshots/dashboard-light.png)

</details>

## Installation

1. Download `TamrielManager.exe` from the [latest release](../../releases/latest).
2. Put it in any folder and run it.

There is no installer, and .NET is included. You need 64-bit Windows 10 or 11 and Skyrim Special Edition or Anniversary Edition.

> [!NOTE]
> The program is not code-signed, so Windows SmartScreen may warn you the first time. Each release lists the file's SHA-256 checksum so you can check your download.

## Configuration

On first start the app looks for Skyrim and opens a standalone setup. If you already use a mod manager, choose it under **Settings › Setup**.

| Setup | What the app can do |
|---|---|
| **Tamriel Manager** | Install, order and uninstall mods, then link them into `Data` when you press **Deploy** |
| **Mod Organizer 2** | Read and edit an existing instance and its profiles, while MO2 itself is closed |
| **Vortex** | Analysis only. Mods are still changed in Vortex |

Settings worth knowing:

| Setting | Effect |
|---|---|
| Mod storage folder | Where standalone mods are kept. On the game's drive, deployed files are links and take no extra space; on another drive they are copied |
| Compare plugin records | Turn it off for a faster analysis of files only |
| Analyze automatically | Runs the analysis again after every change |
| Watch mod folders | Refreshes the list when files change on disk |
| Download masterlist | Fetches LOOT's community rules for sorting and warnings |

Settings, logs and backups are in `%LOCALAPPDATA%\TamrielManager`. To keep them somewhere else, set the `TM_HOME` environment variable to a folder.

## Guide

### Two orders, two effects

- **Install priority** (Mod Manager) decides which mod's *files* win: textures, meshes, scripts. The highest number wins, and loose files beat archives.
- **Load order** (Plugin Manager) decides which plugin's *records* win: characters, weapons, places. The last plugin wins.

### Your first mod

1. Drop an archive onto the window, or use **Install mod**.
2. Wait for the analysis and look at the dashboard. **Review problems** opens anything that needs you.
3. Press **Deploy** to put the files into the game folder. This step is only needed in a standalone setup.

### Two mods change the same sword

`Balanced Blades` raises the steel sword's damage from 8 to 11. `Rare Loot` loads later and doubles its price, but still carries the original damage.

1. The dashboard lists *May need a patch: Balanced Blades.esp*.
2. **Conflict Analyzer › Plugin records** shows the sword: damage 11 is red (lost), 8 is green (in use).
3. Move `Balanced Blades` below `Rare Loot` to keep the damage, or use a patch that combines both.

### Two mods replace the same texture

Select the file under **Conflict Analyzer › Files** to see both images. Give the mod you prefer the higher priority, by dragging it or with **Set priority**.

### What the colours mean

| Colour | Meaning |
|---|---|
| Green | No detected problems |
| Blue | Information, such as patches and harmless overrides |
| Yellow | Needs attention |
| Red | Serious problem, such as a missing master |
| Gray | Disabled |

A clean result means no *detected* problems. Reading files cannot prove how scripts behave in the game.

### Shortcuts

| Keys | Action | Keys | Action |
|---|---|---|---|
| `Ctrl+K` | Search mods, plugins, pages and actions | `F5` | Rescan folders |
| `Ctrl+1` to `9` | Open a page | `F6` | Analyze |
| `Ctrl+B` | Collapse the navigation | `Space` | Turn the selected mods or plugins on or off |
| `Ctrl+F` | Search the mod list | `Del` | Uninstall the selected mods |

## Troubleshooting

<details>
<summary><b>Skyrim was not found</b></summary>

Open **Settings**, choose the folder that contains `SkyrimSE.exe` and `Data`, and press **Open this setup**. The original 2011 edition is not supported.
</details>

<details>
<summary><b>I can't change mods in my Mod Organizer 2 setup</b></summary>

Close Mod Organizer 2 first. It keeps its lists in memory and would overwrite changes made here.
</details>

<details>
<summary><b>My mods don't show up in the game</b></summary>

In a standalone setup, press **Deploy** after making changes. Then check that the mod's plugin is on in the Plugin Manager. With Mod Organizer 2, start the game through MO2 as usual.
</details>

<details>
<summary><b>A mod shows "Files are nested one level too deep"</b></summary>

The mod folder contains another `Data` folder, so the game cannot find the files. Move the contents of the inner folder up one level, or reinstall the mod.
</details>

<details>
<summary><b>A deployment was interrupted</b></summary>

Open **Profiles** and press **Recover deployment**. The app keeps a journal and returns the game folder to its earlier state.
</details>

<details>
<summary><b>The analysis takes long</b></summary>

The first analysis after starting is the slowest; later ones reuse its results. On very large setups you can also turn off **Compare plugin records**.
</details>

<details>
<summary><b>Something else went wrong</b></summary>

**Settings › Activity log** shows what the app did, and **Open log folder** has the details. Please include the log when you report a problem, after removing any private folder names.
</details>

## Performance

Measured with Release builds on one 12-core PC with the same data. All versions found the same number of conflicts.

| Test | 1.0 | 2.0 | 2.1 |
|---|---|---|---|
| First analysis, real game + 9 small mods | 5.5 s | 1.6 s | 1.6 s |
| First analysis, 600 generated mods with 48,006 files | 13.1 s | 7.0 s | 6.9 s |
| Repeat analysis, same 600 mods, plugins unchanged | | 3.2 s | **0.3 s** |
| Memory in use after that analysis, app open | | 799 MB | **484 MB** |

How it gets there:

- **Unchanged records are not compared twice.** After you switch a texture mod on or off, only records whose plugins changed are read again. A test checks that reused results match fresh ones.
- **A dedicated BSA reader** lists the game's 248,000 archived files in about 0.14 s instead of 6 s. Its output was checked against Mutagen's on every archive of a real installation.
- **Identical copies of a record are decoded once.** The generated test has many of them, so real setups may gain less from this.
- **Memory is returned to Windows** shortly after an analysis, so it is free for the game.

**Why not Rust?** The largest cost was a slow algorithm, which was fixed in C#. Most of what remains is decoding about 120 record types with Mutagen. Replacing that library would risk wrong results for a modest gain.

## Architecture

```mermaid
flowchart LR
  App[App<br>WPF interface] --> Core
  Cli[Cli<br>command line] --> Core
  subgraph Core[Core: no interface code]
    D[Game detection] --> W[Workspaces<br>own, MO2, Vortex]
    A[Archives] --> F[File conflicts]
    W --> F
    W --> P[Plugins and<br>load order] --> R[Record conflicts]
    F --> G[Diagnostics]
    R --> G
    W --> I[Install, deploy,<br>backups]
  end
```

| Folder | Contents |
|---|---|
| `src/TamrielManager.Core` | All engines, usable without the interface |
| `src/TamrielManager.App` | Desktop application |
| `src/TamrielManager.Cli` | Read-only command line: `tamriel-cli detect`, `tamriel-cli analyze [--mo2 ini] [--game folder] [--no-records]` |
| `tests/TamrielManager.Tests` | Tests on plugins and archives generated in temporary folders |
| `tools/BrandKit` | Draws the logo and icon from the code the app uses |

Details that matter:

- **Files** are ranked the way the game loads them. Copies of equal size are compared by SHA-256.
- **Records** are compared with the original game's version, so the app can tell a lost change from a value nobody touched.
- **Deployment** writes a journal before touching anything, and moves files of yours that are in the way aside.
- **Mesh previews** run in a separate process, so a damaged mesh cannot crash the app.

<details>
<summary><b>Technologies and libraries</b></summary>

| Used for | Library |
|---|---|
| Application | C#, .NET 10, WPF, [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) |
| Plugins | [Mutagen](https://github.com/Mutagen-Modding/Mutagen) |
| Meshes and textures | [NiflySharp](https://github.com/ousnius/NiflySharp), [Pfim](https://github.com/nickbabcock/Pfim) |
| Archives | [SharpCompress](https://github.com/adamhathcock/sharpcompress), [K4os LZ4](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) |
| LOOT rules | [YamlDotNet](https://github.com/aaubry/YamlDotNet), [LOOT masterlist](https://github.com/loot/skyrimse) |
| Headings | [Jost*](https://github.com/indestructible-type/Jost) |

</details>

## Building

With the [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows:

```powershell
git clone https://github.com/vensemble/tamriel-manager.git
cd tamriel-manager
dotnet test tests/TamrielManager.Tests
dotnet publish src/TamrielManager.App -c Release -o dist
```

The last command creates one self-contained file, `dist/TamrielManager.exe`.

<details>
<summary><b>For contributors</b></summary>

- Set `TM_HOME` to an empty folder, so a development build does not use your own settings.
- `TamrielManager.exe --screenshots <folder> [--pages Mods,Files]` renders pages to PNG. `--pages Banner` renders the artwork at the top of this page.
- After changing the logo, run `dotnet run --project tools/BrandKit -- src/TamrielManager.App/Assets/app.ico assets/logo.png`.
</details>

## Limits

- **LOOT:** its rules are used, but this app does the sorting. LOOT also compares record overlaps, so its order can differ.
- **FOMOD:** requirements for script extender and manager versions are not checked.
- **Scripts:** variables, properties and functions are shown, not source code.
- **Little or no real-world testing yet:** RAR and BA2 files, GOG and Epic copies of the game, and real MO2 and Vortex setups.
- **Not built yet:** script decompilation, animation previews, playback of XWM and FUZ audio, BSA packing, and merged or bashed patches.

See the [changelog](CHANGELOG.md) for what is new.

## Author and licence

Created by **[Vensemble](https://github.com/vensemble/)**.

Released under [GPL-3.0](LICENSE), as Mutagen requires. See [third-party components](THIRD-PARTY-NOTICES.md). Not affiliated with or endorsed by Bethesda Softworks.
