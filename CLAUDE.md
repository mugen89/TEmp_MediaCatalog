# CLAUDE.md

Guidance for Claude Code (claude.ai/code) in this repository.

## What this is

BasicMedia Desktop is a portable WPF (.NET 9) app for catalogs of clips: local files and links from any site, organised into
**profiles → categories → catalogs → sections → clips**. It succeeds the BasicMedia web app (Docker; not in this repo), and
imports its `basicmedia-export` zip (manifest.json + data.json + assets/). See README.md for features, options and
releasing.

**This repository is public.** Never commit personal data: no real library, catalog or clip names, paths from a real
machine, user names or e-mail addresses. Demo and test data must be synthetic (`Dev/DemoSeeder.cs`, example.com links).

## Commands

```powershell
dotnet build BasicMediaDesktop.sln -c Debug -nologo -v q
src\BasicMedia.Desktop\bin\Debug\net9.0-windows\BasicMedia.exe --data <dir> --seed-demo      # demo library in <dir>
# Render pages to PNG and exit: the way to check a UI change visually.
BasicMedia.exe --data <dir> --dev-shot <outDir> --themes matrix,daylight --shots catalog-series,folders --size 1440x900
.\publish.ps1 -Version 0.2.0 [-Out <dir>] [-NoZip]                                          # portable package + release zip
tools\BasicMedia.Cli\bin\Debug\net9.0\bmcli.exe --data <dir> stats|check|preview|import|sql  # console tool
```

- Dev-shot pages: `profiles,home,catalog-general,catalog-series,catalog-course,web,folders,import,settings`.
  `--placeholders` draws every image as a placeholder, for libraries whose images must not be looked at. The window
  height is clamped to the screen, about 1460 px.
- There is no test suite. Verify by building, running bmcli `check`, and dev-shots of the demo library.

## Architecture

**`src/BasicMedia.Core`** (net9.0, no UI)
- `AppPaths`: the portable data dir is `<exe>\Data`, holding `library.db`, `assets/`, `cache/{thumbs,web,webview,update}`
  and `logs/`. Override it with `--data` or `BASICMEDIA_DATA`. If the exe folder is read-only, it falls back to
  %LOCALAPPDATA%. Tools live in `<exe>\Tools`.
- `Data/`: SQLite through Dapper (`MatchNamesWithUnderscores`), WAL mode, timestamps as ISO-8601 UTC text (`Db.Now()`),
  JSON stored as TEXT.
  - `Schema.cs` is a list of steps applied by `Db.Migrate` using `PRAGMA user_version`. Append new steps; never edit
    shipped ones.
  - Repositories: `ProfileRepo`, `CatalogRepo`, `ClipRepo`, `WebRepo`. `Library` bundles them.
- `Import/`: `ExportBundle` reads the web-app export; `BasicMediaImporter` maps it into a profile, using path rules for
  file locations.
- `Playback/`: `PlaybackService` runs resolvers in order: local file → downloaded copy → the link's custom embed → embed
  rules → direct media URL → yt-dlp → page → external. The play modes are `auto|direct|embed|page|external`. Built-in embed rules cover only public video sites;
  user rules live in the setting `playback.embedRules`.
- `LibraryScanner`: library folders → `media_files`.
- `Updates/`:
  - `UpdateService`: GitHub Releases API or a local `releases.json` feed, SemVer, download with SHA-256 check, extract.
  - `UpdateInstaller`: copies the package over the app folder with a backup and rollback; it never touches `Data` or
    `Tools`.
  - `UpdateLog`: `Data\logs\update.log`.

**`src/BasicMedia.Desktop`** (WPF, AssemblyName `BasicMedia`, RootNamespace `BasicMedia.Desktop`)
- `App.xaml.cs` parses the arguments. `--apply-update` switches to installer mode (`Infrastructure/UpdateRunner`) before
  any UI.
- `Theming/Palettes.cs` holds 11 palettes, applied as `B.*` brushes and `C.*` colors. Always use them with
  `DynamicResource`. `Theming/Controls.xaml` holds every style (Btn*, Card, Pill, Chip, Segment, RowList, …).
- Pages are one virtualized `ItemsControl` (style `RowList`) of mixed rows (`Views/ViewKit.cs`).
  - Row types: `PageRow`, `SectionRow`, `ClipRow`, `ClipLineRow`, `TileRow`, `EmptyRow`, `SpacerRow`.
  - `RowTemplateSelector` picks `Row.<kind>`, `Line.<kind>` or `Section.<kind>`.
  - Code-behind rebuilds the rows through a `Debouncer` and diffs them with `Rows.Sync`; `Rows.Fit` computes grid columns.
- `Player/`: `PlayerWindow` hosts WebView2. `MediaServer` serves local files and `player.html` (an embedded resource) on
  `https://bm.local`.
- `ViewModels/` use CommunityToolkit.Mvvm (`[ObservableProperty]`, `[RelayCommand]`).
  - `ShellVM` handles navigation and toasts.
  - `UpdatesVM` is the updater UI and logic.
- `Dev/`: `DemoSeeder` (`--seed-demo`) and `DevShot` (`--dev-shot`).

## Updater contract

1. The old app downloads `BasicMedia-<v>-win-x64.zip` and checks it against the asset's `digest`, or against a sibling
   `.sha256` asset.
2. It extracts the zip to `Data\cache\update\v<v>`.
3. It starts the NEW exe from there with `--apply-update --source --target --pid --data --from --to --exe --ready
   [--keep-data]`.
4. The runner shows its window and sets the named event given by `--ready`. The old app waits for that event (up to 3
   min; it can cancel) and only then exits. Antivirus can delay a new unsigned exe by about 40 s.
5. The runner waits for the old PID to exit. It then runs `UpdateInstaller.Install`:
   - It backs up to `Data\cache\update\backup-v<from>`.
   - It moves files listed in the old `files.manifest` but no longer shipped.
   - On failure, it rolls back.
6. The runner writes `result.json` and starts the app from its own folder.
7. On the next start, the app reports the result and cleans up the staging folder.

- **The runner arguments are a contract between versions: only ever add to them.**
- Debug builds never install updates.
- The update source is `UpdateRepo` in `Directory.Build.props`. The setting `updates.repo` overrides it; it can be a path
  to a `releases.json` in GitHub's format, for local tests.

## WPF traps (learned the hard way)

- A `ToggleButton` or `CheckBox` that toggles itself overwrites its OneWay `IsChecked` binding. For a display-only check,
  handle `PreviewMouseLeftButtonDown` (set `Handled`) and change the model instead.
- A nested `ScrollViewer` swallows the mouse wheel. Use `Behave.WheelToParent="True"`.
- `SelectedValue = null` does not select an item whose key is null.
- WebView2 has an "airspace" problem: WPF content cannot be drawn over it.
- `Padding` on a ScrollViewer around a virtualizing panel clips the bottom of the content. Add a `SpacerRow` instead.
- A method named `Key` hides `System.Windows.Input.Key` inside its class.
- In primary-constructor classes, property initializers cannot read other instance properties. Use the constructor
  parameter.
- Freeze brushes created in view models (`Freeze(...)`) when they are shared.
