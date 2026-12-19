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
src\BasicMedia.Desktop\bin\Debug\net9.0-windows10.0.17763.0\BasicMedia.exe --data <dir> --seed-demo      # demo library in <dir>
# Render pages to PNG and exit: the way to check a UI change visually.
BasicMedia.exe --data <dir> --dev-shot <outDir> --themes matrix,daylight --shots catalog-series,folders --size 1440x900
.\publish.ps1 -Version 0.2.0 [-Out <dir>] [-NoZip]                                          # portable package + release zip
tools\BasicMedia.Cli\bin\Debug\net9.0\bmcli.exe --data <dir> stats|check|preview|import|sql  # console tool
```

- Dev-shot pages: `profiles,home,read,catalog-general,catalog-series,catalog-course,gallery,web,dump,folders,import,settings`
  (`DevShot.AllShots`); scripted ones open a page and act on it (`DevShot.ExtraShots`: viewer, selections, grid,
  duplicates, filing through the strip, Undo; the note after `|` in `shots.txt` logs counts before and after). And
  `player` with `--play <link or file> [--wait 8]`: the real player window (off screen, muted) plays it, then the
  window is saved and `shots.txt` logs the plan, notes, blocked count, focus state and the page's `<video>` state. Test
  web playback against synthetic pages served from 127.0.0.1, never real sites.
  Editing where clips play (`--play <video file>`, which becomes a clip of the first catalog): `player-edit` rates and
  renames it from the player's bar, plays from a screenshot in the side panel (seek), changes the run with Add to the
  queue, Play next and Undo, and saves it as a playlist (`-queue.png` shows the Queue tab), then queues a clip from Web
  links, the Dump and Folders as their play buttons' Ctrl+click does (once each; again adds nothing); `grid-edit` renames a tile
  in the page (double-click, Enter), opens its screenshots beside the tiles and jumps the tile to one;
  `rankings-incard` plays two battle cards in place at once, takes a screenshot in one, plays a third whose file is
  gone (a message, Stop alone on its bar, no screenshot), then Stop them; `tournaments-incard` starts an 8-clip
  tournament and plays a match's two clips in their cards (Play both here): ←
  in a playing card must not pick, a 2 the page posts back must (and stops both). Both play file clips only (a link
  clip would be looked up on its site; `Relink` leaves link clips alone). `rankings-together` opens Side by side on a
  catalog with no links: a pick on tile 2 counts and the next battle loads in the tiles, and Skip these and a pick on
  the page reach the window (each time the tiles must match the page); `tournaments-together` plays a whole 8-clip
  tournament of such catalogs with the tiles' Wins buttons (Another match once), ending without pick buttons. `nav-place`: a catalog opened after
  scrolling another starts at the top, and Back returns to each page's place. Pinned tops:
  `catalog-frozen`, `catalog-frozen-series`, `home-frozen` log the pinned part's height and that it left the list
  (`catalog-frozen-start` keeps the list at its start, where the cards under the About come first). Tags:
  `catalog-tags`, `catalog-tag-filter`, `clip-edit-tags`, `catalog-tag-bulk` (add, take off, Undo) and
  `catalog-tag-home` (a catalog's tag opens the Catalogs page filtered by it).
  Reading (`Dev/DevShot.Comics.cs`): `read-home`, `read-comic`, `reader`, `reader-panel` and `reader-seams` draw
  synthetic comics under `--data` (`demo-comics/`, always Demo Tower, Moonlit Harbor, Quiet Garden in that order);
  `reader-seams` checks every page boundary at page zoom 1–1.75 and
  two widths (dark rows in the capture, `__bmProbe` gaps and edges off whole device pixels: all must be 0).
  `read-comic-tiles` / `read-comic-picked` pick two chapters (tiles / lines); `read-comic-marked` and
  `read-home-marked` mark read, press the toast's Undo (logged: it must restore the counts), then mark again;
  `read-home-select` picks two comics. `reader-dim` logs the resume note, the filter and the corner counter (via the
  page's `fs` message: real fullscreen would move the off-screen window onto the monitor); `reader-auto` scrolls by
  itself into the countdown, must land on the next chapter still scrolling, and logs px/s before and after going back
  a chapter mid-scroll (equal: one loop). The marking and reader checks reset their comic first. `pull` with
  `--play http://127.0.0.1:<port>/<series page>` gets every chapter of a synthetic site and logs what was saved and
  each chapter's row (`DevRows`); the run's details are in `<data>\logs\pull.log`. With `BM_PULL_COPYONLY=1` in the
  environment every picture comes from the browser's own copy (the fallback). The synthetic site should have a chapter
  per awkward layout: lazy `data-src` pictures with no loader, a reader box with its own scroll, pictures sent as
  `binary/octet-stream`, blob: pictures, one page at a time with the list in a script, a reader that drops pictures
  as you scroll, a 503 page that reloads itself, a notice over the page, a page that never finishes loading, and a
  canvas reader, background pictures and a 429 (which must fail or stop). `BM_PULL_LANES=1`–`4` sets how many
  chapters are got at once; the pull shot also saves `-lanes.png` a few seconds in, with its second page in front (the
  pages behind it must still capture). `check` looks at the site's `/series/demo-quest` and `/series/edge-quest` (on
  `--play`'s host) as the weekly look does and logs each comic's new count, state and note, then saves the comic's page
  and the Read page (`-read`); `getnew` gets Demo Quest's new chapters as its Get button does. So the site should also
  say each series' state in words (a table cell, a `Status: …` line), have a chapter that only comes out later, and a
  switch that ends a series (new chapters found and got; the site's state change wins). `reader` also pages with Space
  from the app and in the page (CDP `Input.dispatchKeyEvent`) and logs where it scrolled. `cover-gif` with
  `--play <gif>` makes it a catalog's cover: it must play on the page and stay still on its tile until pointed at.
  `save` (`Dev/DevShot.Saves.cs`) with `--play http://127.0.0.1:<port>`, a stand-in site that sends
  `/v/test-pattern.mp4` slowly (with ranges, `?query` ignored) and serves `/page.html` (a `<video>`, an `a#dl download`
  link to the video and an `a#exe download` link to a dummy `/files/setup.exe`): it presses the video's own ⋮ ›
  Download through CDP (`DOM.getDocument` with `pierce` finds the `pseudo` attributes
  `-internal-media-controls-overflow-button` and `-download-button`; `Input.dispatchMouseEvent`), saves the player and
  the main window mid-way with their Downloads lists drawn in (`-main.png`), then checks the file is whole and the link
  plays its downloaded copy, the bar's Save, Stop (nothing left), the catalog's Save, and the page's video link saved
  while the player is closed (hidden until done) and its program link stopped. When a yt-dlp is found it also saves
  three page-mode links with it (one ends in a failure, one is stopped) and gives it a `/v/stream.m3u8` link the way
  the ⋮ menu hands over a stream in pieces (yt-dlp must get the link, not the playlist). A stand-in yt-dlp first on
  `PATH` that prints `BMDL`/`BMPP` lines covers the joined, failed and stopped cases without a network. The saves go to `<shots>\saved`.
  `settings-save` shows Settings › Saving videos.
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
  - Repositories: `ProfileRepo`, `CatalogRepo`, `ClipRepo`, `WebRepo`, `DumpRepo` and others. `Library` bundles them.
  - Schema v2 (the Gallery and the Dump): `gallery_images.width/height` (0 = not measured, -1 = unreadable; the Gallery
    page measures and saves them), unassigned images (`catalog_id` NULL, `profile_id` set, files in `assets/gallery/`),
    and `file_marks.profile_id` (dumped files belong to a profile).
  - Schema v3: `items.continue_hidden` (taken off Continue watching; any progress save clears it). v1–v2 shipped in
    0.3.0, so new columns need a new step.
  - Schema v4: `field_sets` (named `FieldDef` lists per profile, one `is_default`) and `catalogs.field_set_id`.
    `FieldSetRepo.Effective(catalog)`: the catalog's set, else its category's `fields`, else the profile's default set.
    Values stay in `catalogs.fields` by key whatever the set. `FieldDef` has `options` (choice), `wide`, `hideEmpty`.
  - Schema v5: `catalogs.own_fields`, a catalog's own About pieces (a `FieldDef` list like `field_sets.fields`), shown
    after its set's. `FieldSetRepo.Pieces(catalog)` is set pieces then own pieces whose key the set lacks;
    `CatalogRepo.AboutOf`/`SetAbout` read and write description + fields + own_fields + field_set_id together (Undo
    of the About dialogs restores those states). The UI calls field sets "About sets" and fields "pieces".
  - Schema v6 (comics): `catalogs.kind` 'comic' (`Models.CatalogKinds`; cards count chapters for them),
    `catalogs.source_url` (the series' web page) and `comic_folder` (where got chapters are saved), and `chapters`
    (`number` REAL, nullable; `path` is a .cbz/.zip or a folder of pictures, unique per comic; `sizes` caches each
    page's "WxH"; `read_page`/`read_offset` the place; `finished` is sticky: a progress save never clears it).
    `ChapterRepo` (`Library.Chapters`): `Add` (INSERT OR IGNORE), `Known` (URL keys and numbers, for "new"),
    `SaveProgress`, `SetFinished` (unread starts over), `Remove`/`Restore` (Undo), `InProgress` (one card per comic:
    `NextToRead`).
  - Schema v7 (comic states and new chapters): `catalogs.comic_status` ('ongoing', 'completed' or NULL,
    `Models.ComicStates`), `site_status` (what the series' page said last), `checked_at`, `new_chapters` and
    `check_note` (why the last look couldn't read the list). `CatalogRepo.SetCheck` changes `comic_status` only when
    the site's state differs from `site_status` (a state set by hand stays until the site's changes), keeps
    `new_chapters` when there is a note, and leaves `updated_at` alone. `DueChecks` (a series page, not completed, not
    looked at since a time; the oldest first), `Checkable`, `SetNewChapters`, `SetComicStatus`.
  - Schema v8 (the store): `asset_names` (a hidden file's readable name, `path` → `name`, such as `cat12/cover.jpg` or
    `comics/7/Series - Ch 0001.cbz`) and `asset_trash` (store files to delete once `due_at` has passed and nothing uses
    them: a chapter taken off its comic waits out its Undo, `ChapterRepo.UndoWindow`). The cards query also gives comics
    `last_read_at`, `last_chapter_at`, `started_count` and `read_units` (finished chapters count 1, begun ones what's
    read of them), for the Read page's orders, filter and progress bars.
  - `AssetStore` (`Library.Store`): names in the store. The settings `store.hideNames` and `store.comics` are read on
    every use (no cache), so every instance agrees at once.
    - Hidden names: `xx/<32 hex>` with no ending (`IsHidden`); the readable one is kept in `asset_names` (`NameOf`,
      `NamesOf`; exports and Save a copy name their files from it, the type sniffed from the bytes). New store files
      always come from `NewFile(folder, name)`, inside a transaction through the overload taking the caller's
      connection and transaction: writing `asset_names` through another connection while one holds the write lock
      deadlocks.
    - `HideAll` (Settings › Storage › Hide file names…) is crash-safe: a hard link (else a copy) under the new name, a
      batch of rows repointed in one transaction (`Refs` lists every column that holds a store path), then the old names
      deleted. The next run deletes hidden copies nothing uses or remembers (older than 10 minutes) and old names whose
      content equals their remembered copy. Link thumbnails in `cache/web` lose their `.img`.
    - Deleting: `DeleteIfUnused` never touches a path outside the store (`IsExternal`: rooted, a URL, `data:`) or one a
      row still uses. `TrashLater`/`PurgeTrash` delete only files listed in `asset_trash`, due and unused, so a
      restored backup can't make the store lose files it doesn't know about.
  - `ChapterFiles` (`Library.ChapterFiles`): where a chapter's file is. An absolute path is the user's own file; a
    relative one is in the store (`IsStored`), encrypted. `Open(path)` gives the `ComicBook`.
    - `MoveIn` (Settings › Storage › Move comics…) turns `store.comics` on and seals each chapter into `comics/<id>/`:
      a .cbz as it is (checked by SHA-256), a folder packed into a .cbz (checked page by page). The path update and the
      originals' list (`store.leftovers`) commit together; the remove callback (the Recycle Bin unless the user ticks
      "for good") gets the originals right after, and what stays is tried again first next time. A comic with nothing
      left outside forgets its `comic_folder`.
    - With `store.comics` on, chapters from web pages go straight into the store (`PullLane` with a null folder:
      `SavePulled`, then `AddPulled`, which replaces a chapter with the same URL, or number and title).
    - `Export` writes a folder named after the comic with "Series - Ch 0012.cbz" files, or folders of `001.ext`
      pages; it never overwrites (a taken name gets a number).
  - `Models/About.cs` (pure, no database): `FieldTemplates` (the set templates, `NewKey`, `Norm`, `GuessType`),
    `Countries` (names and aliases), `FieldDates` (lenient date parsing with precision, `WithAge` for the
    `birthdate` kind) and `AboutSplitter` (a description's `Label: value` lines and `Heading:` sections as pieces;
    `SplitResult.Rest` is the description without the taken lines).
  - `CatalogRepo.ReplaceAssetWithEdit`: the picture editor's save. It writes a new sealed `-edit` file and repoints every
    row (gallery, covers, backdrops, sections, clips, profiles, screenshots), so no cached thumbnail of the old file shows.
  - `TournamentRepo.ResetRankings` (Settings › Developer tools): ELO back to 1000 / 0 matches, and/or every tournament.
  - `ClipRepo.Relink`: point a file clip at another file (catalog page drop). `ClipRepo.AddInOrder(catalogId, sources)`
    (`ClipSource`: a clip, a link or a file) appends clips in that order and skips those already there: the player's
    Save as a playlist. `CatalogRepo.TagUse(profileId)`: every tag of the profile's catalogs and clips with its count,
    most used first (the tag boxes' suggestions).
  - `Clip.DisplayTitle`: a clip's own name wins over its link's title (`HasOwnTitle`: a title that isn't just the
    link's address). Up to 0.13.0 a link clip always showed the link's title, so renaming one seemed to do nothing.
  - `WebRepo.ClearDump` (the Dump's **Clear Dump**, a recycle bin): unused dump links are deleted; links any clip uses
    move to `Shelves.Filed` ("filed", no shelf, only under Web links › All) so no clip is lost.
  - `FileRefRepo` (`Library.FileRefs`): what in the library points at files on disk. `RemoveAll` (Settings › Developer
    tools), `Forget` (after a file was deleted from disk: its clips in every profile, Dump marks and index rows) and
    `Backup` (SQLite online backup into `Data\backups`, taken before bulk removals and before a delete that
    removes clips; `keep` prunes older copies of a tag, and the delete copies keep 5). It never deletes a file on disk;
    the Desktop's `FileActions.DeleteFromDiskAsync` does that, through the Recycle Bin (`SHFileOperation`).
    `Forget(files, index: false)` keeps the Folders index rows (the Dump's "Delete from the library" when the file
    stays on disk). `FindMissing` (Settings › Maintenance) collects every path the library points at (clips, Dump
    marks, index rows; all profiles), skips paths on a drive root that doesn't exist (counted as `Offline`) and returns
    those whose file is gone, with counts; the UI backs up, then calls `Forget`.
  - `AssetVault` (`Library.Vault`): the app's own pictures (`assets/` and the link thumbnails in `cache/web/`) are sealed
    with AES-256-GCM: magic `89 42 4D 58 0D 0A 1A 0A`, version, 4-byte key id, nonce, tag, ciphertext. File names don't
    change, so no path in the DB moves. Write pictures only through it (`WriteAllBytes`, `CopyIn`); read through
    `ReadAllBytes`/`OpenRead`, where plain files pass through (the user's own files, pictures from before sealing).
    - The key ring is in the settings table (`pictures.keys`) and in `Data\picture-key.txt`; loading merges both, so
      either restores the other (an old DB backup without the key still works).
    - `Library` calls `LoadKeys()` when it opens. Making the key later, inside another transaction (an import holds the
      write lock), would wait on itself until it times out.
    - `SealAll` seals in place: sealed copy, read back and compared, then moved over the original. Counts and the button
      are in Settings; `bmcli pictures --seal` does the same.
    - Comic chapters use version 2, a sealed stream (`CreateSealed`/`SealStream`; `IsChunked` tells it from the
      header): a 30-byte header (magic, 2, key id, chunk shift 16, a 16-byte salt), then 64 KiB chunks, each with its
      own GCM tag. The file key is HKDF-SHA256 of the master key and the salt; a chunk's nonce is its index plus a
      last-chunk flag, and the header is the AAD, so a chunk can't be cut off, moved or swapped in from another file.
      `OpenRead` gives a seekable stream for it (a .cbz is read as a zip straight from it); `ComicBook.Open(path,
      vault)` opens archives and files with no ending through it. `Count` counts chapters apart from pictures.
  - `PictureRepo` (`Library.Pictures`): a profile's pictures sorted into folders by catalog, and the plain-copy export.
  - `TournamentRepo` (`Library.Tournaments`): bracket tournaments, on the container's tables and statuses, so imported
    ones carry on. `Create` draws `size` clips at random from the pool (`TournamentFilter`), seeds them by rating, then
    ELO, and stores the entrants (with a name and catalog snapshot that outlives the clip) and every match. `Report`
    decides a match through `Tournaments/Bracket`; at the end it stores the placements, champion and runner-up. Results
    never touch ELO.
  - Shelves (`Models.Shelves`): links sit on `web1` (Inbox), `dump` or `web2`, as in the web app; files on the Dump are
    `file_marks` rows with bucket `dump`. A shelf never changes which catalogs use a link. "Filed" means used by a
    catalog or playlist of the same profile.
  - File shelves (`Models.FileShelves`, the Folders page): Inbox = no `file_marks` row (or an unknown bucket), Video =
    `video`, Video 2 = `browse2` (the web app's Browse 2), Dump = `dump`. Marks match `profile_id` strictly, as
    `DumpRepo.Files` does. `LibraryRepo.Files(folderId, …, profileId)` returns each file's `shelf`;
    `LibraryRepo.CatalogsOfFolder` (catalogs per file) and `DumpRepo.MarksOf` (marks before a move, for its undo)
    serve the page.
- `Comics/` (pure, no database): `ComicBook` (pages of a .cbz/.zip or a folder, natural order, `Sizes`),
  `ComicInfo` (ComicInfo.xml), `CbzWriter` (pages stored uncompressed + ComicInfo.xml, written to `.part` then moved;
  `FileName` "Series - Ch 0012.5.cbz"), `ImageSize` (dimensions and type from the header bytes: PNG, JPEG, GIF, WebP,
  BMP, AVIF), `ChapterNames` (numbers and titles from names, URLs and link texts), `ComicScan` (a folder → chapters or
  a shelf of series) and `ChapterLinks.Find` (a page's chapter links: same site, named or numbered like a chapter,
  navigation links such as next/first/latest left out, deduplicated by URL and number).
- `Import/`: `ExportBundle` reads the web-app export; `BasicMediaImporter` maps it into a profile, using path rules for
  file locations.
- `Tournaments/Bracket`: the bracket engine, a port of the container's `bracket.js` with no database: `SeedOrder`,
  `Build` (direct, or double with a losers bracket and a grand final that has a reset), `Seed`, `Apply`, `Placements`.
  Matches link by index (`win_to_idx`/`lose_to_idx` plus slot a or b). The ready order (winners, then losers, then the
  final, by round) is the container's.
- `Playback/`: `PlaybackService` runs resolvers in order: local file → downloaded copy → the link's custom embed → embed
  rules → direct media URL (incl. `.m3u8`) → yt-dlp → page details (`PageMetaResolver`: og:video, JSON-LD, `<video>`,
  probed with a 2-byte range request) → page → external. The play modes are `auto|direct|embed|page|external`.
  Built-in embed rules cover only public video sites; user rules live in the setting `playback.embedRules`.
  - yt-dlp's format choice prefers progressive http, then HLS; DASH is refused (no MSE player yet). Its `http_headers`
    and `cookies` travel with the plan; a link's own headers (Web links › Edit) are merged in and win.
  - `StreamServer`: a loopback HTTP/1.1 server (`http://127.0.0.1:<random port>`) for local files (`/media/<token>`)
    and proxied streams (`/proxy/<token>`, with the plan's headers). It streams progressively with Range, rewrites
    HLS playlists so every segment and key also goes through it, sends CORS for `https://bm.local` (canvas
    screenshots) and rejects other Host headers.
  - `Models.MediaSniff.Container(path)`: a file's real container from its first bytes (mp4, webm, ogg, avi), for
    extensions that say nothing such as `.vid` (in `MediaKinds.Video`); the play plan and `StreamServer`'s MIME use it.
- `Web/`: `LinkParser` (every http(s) link in any text or file, xlsx included; the container's bulk-add rule plus
  redirect-safe splitting), `PageInspector` (a page's title, picture, length, media and embeds), `WebProbe` (fills a
  link's details; 404/410 → status `error`, no answer → stays `pending` for 6 h) and `AdBlockList` (domain lists,
  hosts files, `||domain^` rules; `SiteOf` is a simple registrable-domain rule).
- `LibraryScanner`: library folders → `media_files`.
- `Updates/`:
  - `UpdateService`: GitHub Releases API or a local `releases.json` feed, SemVer, download with SHA-256 check, extract.
  - `UpdateInstaller`: copies the package over the app folder with a backup and rollback; it never touches `Data` or
    `Tools`.
  - `UpdateLog`: `Data\logs\update.log`.
  - `YtDlpInstaller`: the latest `yt-dlp.exe` from its GitHub releases into `Tools`, checked against the asset digest
    or `SHA2-256SUMS`. `ToolLocator` prefers `Tools` over PATH.

**`src/BasicMedia.Desktop`** (WPF, AssemblyName `BasicMedia`, RootNamespace `BasicMedia.Desktop`)
- `App.xaml.cs` parses the arguments. `--apply-update` switches to installer mode (`Infrastructure/UpdateRunner`) before
  any UI.
- The project targets `net9.0-windows10.0.17763.0`, not `net9.0-windows`: `WebView2CompositionControl` (the in-card
  player) needs the Windows SDK projection, which ships `Microsoft.Windows.SDK.NET.dll` (about 24 MB, 6 MB zipped).
- `Theming/Palettes.cs` holds 11 palettes, applied as `B.*` brushes and `C.*` colors. Always use them with
  `DynamicResource`. `Theming/Controls.xaml` holds every style (Btn*, Card, Pill, Chip, Segment, RowList, …).
  Links vs files: put a `LinkFrame` border over a thumbnail and use `BadgePill` for its badge; both read `IsLink` and
  `IsDeadLink` from the item (`ClipVM`, `DumpEntryVM`). Red `LinkRed` #BE0000 and amber `LinkDead` #CA8A04 match the
  container app.
- Pages are one virtualized `ItemsControl` (style `RowList`) of mixed rows (`Views/ViewKit.cs`).
  - Row types: `PageRow`, `SectionRow`, `ClipRow`, `ClipLineRow`, `TileRow`, `EmptyRow`, `SpacerRow`.
  - `RowTemplateSelector` picks `Row.<kind>`, `Line.<kind>` or `Section.<kind>`.
  - Code-behind rebuilds the rows through a `Debouncer` and diffs them with `Rows.Sync`; `Rows.Fit` computes grid columns.
  - Pinned tops: a catalog page's pin button (`CatalogVM.FreezeTop`, pref `catalog.freeze`) takes the header row
    (`Row.header`: backdrop, title row, cover, About, info column) out of the list into `FrozenBox` above it, so it stays
    while the clips scroll. The cards under the About (`Header.cards`: Read next, Spotlight, Up next, Course progress)
    then scroll as the list's first row (`Row.cards`), so the pinned part ends at the cover's bottom. It is capped at
    the page's height − 220 and scrolls itself when taller; the wheel over it scrolls the list. The Catalogs,
    Playlists and Read pages pin their filter rows the same way (`HomeVM.FreezeFilters`, `Row.filters`, prefs
    `freeze`, `pl.freeze`, `rd.freeze`).
  - Tags: `Controls/TagBox` is the tag editor everywhere (chips with ×; Enter, comma or Tab adds, Backspace takes the
    last off; suggestions of tags used before with their counts, from `CatalogRepo.TagUse`; a typed tag takes the
    spelling already used). The catalog's Tags card (a chip opens the Catalogs or Playlists page filtered by it,
    `HomeVM.ShowTag`), Edit catalog and Edit clip use it. Clip tags show as pills on tiles and rows (a click filters
    the page); the catalog toolbar's second row lists the clips' tags as toggles (`CatalogVM.ClipTagChips`, `ShowTag`;
    every one picked must match) and the selection bar's Tags adds tags or takes one off, with Undo.
- `Controls/ImageLoader` decodes every picture through `ImageLoader.Vault`; `Infrastructure/PictureExport` is **Save a
  copy…** and **Export pictures…** (pictures have no "Show in folder": the files there open nowhere else).
  - A `thumb:<path>` source (`ImageLoader.Thumb(path)`) asks Windows for a file's own thumbnail (`Controls/ShellThumbs`:
    `IShellItemImageFactory`, thumbnail only, two STA threads, newest request first). The app writes nothing: the
    picture stays in memory and in Windows' own thumbnail cache.
  - GIFs: `BitmapImage` shows only the first frame. `ImageLoader.LoadAnimationAsync` decodes every frame
    (`Controls/Animation.cs`: `GifFrames` composites them itself, with offsets, see-through pixels and disposal 2 and
    3, within 96 MB per animation; the last four stay in memory) and `FramePlayer` shows them in turn. `CoverView`
    plays while `Playing` is true (bound to a tile's `IsMouseOver`): the pictures of `Frames` in turn (a clip's
    screenshots, `ClipVM.ShotPaths`, starting after the one that is the still), else a GIF's own frames.
    `ImageViewer` always plays a GIF. Covers and backdrops: always on their catalog's page (the hero and the cover box;
    the blurred copy behind a fitted hero only while it shows), on Home/Read tiles only while pointed at (every tile
    playing would hold hundreds of MB of frames). A cover keeps its file's name, so `ImageLoader.IsGif` knows it
    (with hidden names, from the name the store remembers).
- `Player/`: `PlayerWindow` hosts WebView2.
  - `MediaServer` serves `player.html` (an embedded resource) on `https://bm.local` by interception; media goes through
    the `StreamServer`, never through interception (see WebView2 traps).
  - Blocking (`AdBlocker` + `PlayerWindow`): built-in, custom and downloaded lists (`Data\cache\filters`, weekly).
    Per-domain `WebResourceRequested` filters (one catch-all above 4000 domains); a blocked script gets an empty 200,
    anything else a 403; a site the user opened is never blocked as first party. New windows are refused (a site's own
    link that wanted a new tab opens in place). Top-level navigations the app did not start are cancelled unless
    same-site on a site page. Noisy permissions are denied. Downloads: see `DownloadsVM`.
  - `WebEnv`: the one browser profile (`Data\cache\webview`) for the player and `SignInWindow` (Google's sign-in page,
    so YouTube plays as the user). WebView2 needs identical environment options per profile folder: create
    environments only through `WebEnv.GetAsync()`. An embed's "Sign in" link opens `SignInWindow`; its "Watch on
    YouTube" link shows that page in the player (page plan).
  - The YouTube bridge (`player.html`, `yt*`): for YouTube embeds the page adds `enablejsapi=1&origin=https://bm.local` and talks the IFrame
    API's postMessage protocol (`listening` until the embed answers, then `addEventListener` commands; `infoDelivery`
    brings state, time and length). Progress is sent only after real playback (an unstarted embed never resets a
    resume point); `onError` shows Open on YouTube / Sign in / Open in the browser; no playback 10 s after ready shows
    a hint bar. The built-in rule uses youtube.com, not youtube-nocookie.com, so a sign-in carries over.
  - Screenshots: the page captures a local video or stream itself (canvas PNG, message `shot`) and pauses it; for
    embeds it pauses YouTube and asks the app (`shot-native`, `CapturePreviewAsync`), as for site pages. `ShotCropper`
    is the crop step inside the player window; WPF can't draw over WebView2, so `Web` is hidden while it is open. The
    kept area is saved as a JPEG on the clip (`ClipRepo.AddScreenshot`, sealed), then the app posts `resume` if it was
    playing. `PlayerWindow.Play(queue, index, owner, at)` starts the clip at a second (the `load` message's `at`):
    "play from here" on a screenshot.
  - `focus.js` (embedded, injected only for page plans, runs in every frame): once the main video plays, its player
    fills the window and the rest of the page is hidden; an iframe player asks its parent to show the iframe.
  - `GridWindow` + `grid.html` (embedded, served by `MediaServer` like `player.html`): **Play together**, 2–9 clips at
    once. `GridWindow.Open(pool, owner, title, slots)` reuses one window. Tiles are filled from the pool in order
    (`NextFromPool`: not shown yet, not `IsMissing`); each tile resolves its own `PlaybackPlan` (resolves run in
    parallel; the plan caches are concurrent). The page lays the tiles out for the most picture (16:9) at the window's
    size, keeps every tile muted except the heard one (`hear`), and has its own YouTube bridge per tile (`mute=1` until
    heard, `mute`/`unMute` commands, loop by `seekTo 0`). It never writes `bm.volume`/`bm.muted` (the player's), and
    the grid saves no progress: ratings, favorite, watched and screenshots go through `ClipRepo` like the player's.
    Video screenshots are a canvas JPEG saved as is; embeds hide the tile's overlay (`capturing`) and the app crops
    `CapturePreviewAsync` to the tile (CSS px × zoom × pixels per DIP). The clips panel sits beside the web view (WPF
    can't draw over it). Blocking as in the player, with each embed's site exempt. Prefs: `grid.slots`, `grid.loop`.
  - Battles in the grid (`IGridBattle`, implemented by `RankingsVM` and `TournamentsVM`; Side by side calls
    `GridWindow.OpenBattle`): every tile gets a pick button beside its number (the page's `battle` message, `win`
    back → `BattlePickAsync`), the bar a skip button (Skip these / Another match) in place of the layout and shuffle,
    and "another clip here", next and empty are hidden. The window follows the page's `BattleChanged` (raised at the
    end of `RankingsVM.Draw` and `TournamentsVM.Rebuild`: a pick in the window or on the page, a skip, other filters,
    another match) and, when none is left (a finished tournament), keeps its tiles without pick buttons. Opening it
    for anything else, or closing it, lets the battle go.
  - The player's queue panel (`QueuePanel`, beside the web view like the grid's clips panel) lists the run when it has
    more than one clip, the playing one marked. A click or Enter plays one through `Step` (progress is saved first);
    Enter in its search box plays the first match. `pw.queue` (Ctrl+L) or the bar's list button toggles it (pref
    `player.queue`, shown by default); it hides in fullscreen. While its search box has focus, text keys stay there
    (`IsTextKey`). A new run clears the search.
  - The panel has two tabs, Queue and Screenshots (`pw.shots` Ctrl+J or the bar's pictures button; pref
    `player.panel`). Screenshots is `Player/ShotsPanel` (the grid uses it too): a click plays from that moment (the
    `seek` message), right-click makes one the cover, saves a copy or deletes it (asked in the panel). The bar also
    rates the clip and renames it (pencil or `pw.rename` F2: the title becomes a box; empty goes back to the link's or
    file's own name). The run changes while it plays: `PlayerWindow.IsOpen`, `Enqueue(clips, next)` (at the end, or
    after the clip playing, which also moves one already in the run up), `Dequeue` (the undo). The queue's menu moves
    and removes; **Save as a playlist** makes a new playlist or adds to one (`ClipRepo.AddInOrder`; the name box is in
    the panel).
  - `Views/ClipActions`: a clip's edits wherever it shows or plays (`Rate`, `Rename`/`RenameAsync`, `Refresh` after a
    screenshot, `EditItems` = Rating, Rename…, Screenshots… for menus) and the queue (`QueueItems` = Play next and Add
    to the queue, only while the player plays; `QueueClick`: Ctrl+click on a clip that plays on a click goes into the
    queue while the player plays, except on a catalog page in Select mode, where Ctrl picks; on Web links, the Dump and
    Folders a click on a row picks it, so there the play buttons take Ctrl+click; `Enqueue`, toast with Undo). Clips
    built from links and files have no id (`CanEdit` false: no rating, rename or screenshots); the queue keys them by
    link id or path. Its static `Edited` event keeps the player and the grid showing a clip's new name and rating.
  - Grid tiles rename in place (pencil, or double-click the name: `rename`; `state` carries the `title`) and open their
    screenshots beside the tiles (pictures button: `shots`; `_shotsFor` is the tile, a click posts it `seek`).
  - `Player/InlinePlayer` (**In the cards** on Rankings and a tournament's match, prefs `rank.incard`, `tourn.incard`):
    a clip plays inside its card, several at
    once, each in a `WebView2CompositionControl` (drawn as a WPF element, so it clips to the card and scrolls with it)
    on `player.html` with `inline` in the `load` message (a compact bar; digits are posted back as `key` so 1–9 still
    pick). One shared `MediaServer`; the clip started last is heard (dev runs are muted). Page, external and missing
    plans show a message with Open in the player (the bar then keeps only Stop: no sound, screenshot or hand-over
    without a video; a file clip no resolver found says the file is missing); fullscreen and Open in the player hand over to `PlayerWindow` at the
    current second (`window.__bmNow()`). A screenshot saves the frame as it is (no crop step). It stops when the card
    unloads or hides, on a new draw or match (a tournament side that goes is set not playing), and when the page is
    left (`Deactivate`: Back doesn't start it again). Keys pressed in a playing card are the video's: those pages skip
    Space (and the tournament's ← / →) when they come from inside an `InlinePlayer`.
  - Settings keys: `player.autoNext`, `player.focusVideo`, `player.adblock`, `player.adblock.custom`,
    `player.adblock.lists`, `player.adblock.updated`.
- `ViewModels/` use CommunityToolkit.Mvvm (`[ObservableProperty]`, `[RelayCommand]`).
  - `ShellVM` handles navigation and toasts. A toast can carry an action (`Toast(text, kind, "Undo", action)`); it then
    stays 8 s. Navigation calls the old page's `PageVM.Deactivate()`. Every page gets a fresh view:
    `ShellWindow.ShowPage` wraps it in a new `ContentControl`, as WPF's implicit `DataTemplate` would reuse the view
    of a page of the same type, scroll and all. `Views/PagePlace` (ViewKit) records the list's scroll in
    `PageVM.ScrollOffset` and puts it back once the rows are in (`RowsReady`), so Back returns to the place and a new
    page starts at the top; a wheel, click or key meanwhile cancels the restore.
  - `UpdatesVM` is the updater UI and logic.
  - `AboutEditor`: the About card's dialogs (Edit the About, Add a piece, Arrange, Remove, Save as a set, Make pieces
    of one description or of every catalog's). `PieceRows` is the piece-list editor shared with `FieldSetManager`
    ("About sets", in `Editors.cs`). `CatalogVM.Facts`/`Blocks` are the card's grid and headed blocks (`FieldRow`;
    `Own` = the catalog's own piece, `Loose` = a value no current piece shows).
    The card's look (`CatalogVM.AboutLayout` tiles/list/table, `AboutTileSize`, `AboutCut`, prefs `about.*`):
    `Controls/TilePanel` (columns of at least `MinColumnWidth`, spare width shared, attached `Span` for wide pieces)
    and `Controls/ClampBox` (stops its child level with the cover's bottom, `MatchBottom`, with a fade and a reserved
    strip for **Show more**; `Overflows` says whether there is more).
  - `ScreenshotsVM`/`ScreenshotsView`: the Screenshots page (`ClipRepo.ProfileScreenshots`, with `IsCover` and the
    clip's `Rating`; the container's shuffle across catalogs). `Views/ClipShots`: one clip's screenshots panel.
    `ScreenshotsVM(catalogId)` is one catalog's screenshots (`ClipRepo.CatalogScreenshots`, all, newest first), the
    catalog page's Screenshots strip (`CatalogVM.Shots`, row `shots`, shown only when it has some; its `Changed` event
    reloads the page). `ScreenshotsVM(embedded: true)` is the Gallery's Screenshots side (`GalleryVM.Show`/`Shots`,
    pref `gallery.show`): the Gallery hosts a `ScreenshotsView` whose header then shows the Pictures / Screenshots switch.
    A catalog page's Gallery and Screenshots strips fold (`CatalogVM.GalleryOpen`/`ShotsOpen`, prefs
    `catalog.gallery.open`, open by default, and `catalog.shots.open`, folded by default); Slideshow and Add stay.
  - `Views/ZoomBar`: the − / slider / + zoom control (`Level`, `Max`) with `ZoomBar.Wheel` (Ctrl + wheel) and
    `ZoomBar.KeyStep` (Ctrl + plus / minus / 0) for the page's handlers. Zoom levels index a step table:
    `GalleryVM.ZoomSteps` (row heights, pref `gallery.zoom`), `ScreenshotsVM.ZoomSteps` (tile widths, `shots.zoom`),
    `CatalogVM.StripSteps` (both strips of a catalog page, `catalog.strip.zoom`). Old S/M/L prefs are carried over.
  - `RankingsVM`/`RankingsView`: ELO battles and standings. `ClipRepo.DrawBattle` (ranked: fewest `elo_matches`
    first; random: `random()`; different catalogs first, then backfill; `RankFilter`; catalogs with
    `exclude_from_rankings` only when battled alone), `ApplyBattle` (the pick beats each other clip in turn, K=32),
    `Standings` (clips with a match, plus `RankStats`). Random mode writes nothing; its picks live in the page.
  - `TournamentsVM`/`TournamentsView`: tabs New, Play, Standings and History. Play shows the current match (the first
    ready one, or one clicked in the bracket), the bracket (each round a `UniformGrid` column as tall as its section,
    so a match sits beside the two that feed it) and the results. `TournamentsVM(catalogId)` opens New with that
    catalog chosen. After a click on a pick button the view takes focus back, as the button goes with the old cards
    (Rankings too). **In the cards** (`InCard`, `PlayBothHere`, `StopAll`; `ContenderVM.IsPlaying`) plays the match's
    clips in their cards; a pick, another match, Watch and Side by side stop them.
  - `GalleryVM`/`GalleryView`: justified rows (`GalleryView.Justify`: aspect ratios clamped to 0.4–3, unknown = 1.5)
    and a seeded "spread" shuffle. `DumpVM`/`DumpView`: links and files of the Dump in one list or grid.
  - `FoldersVM`/`FoldersView`: library folders (a folder's `recursive` flag, **Include sub-folders**) and their files
    as a list (Location = the sub-folder, Catalog, Size; Name, Location and Size headers sort) or tiles
    (`ImageLoader.Thumb`, S/M/L), on the file shelves plus All. `FoldersVM.MoveTo` takes files off the shelf shown,
    and its undo puts back the exact old marks. The page is an `IAssignHost` for the File into… strip; pictures are
    left out (clips are videos).
  - The **File into… strip** (`AssignPanelVM` + `Views/AssignPanel`): a page implements `IAssignHost` (count, noun,
    membership of the selection, `AssignAsync` returning an `AssignOutcome` with an undo). Dragging a selection uses
    the data format `AssignPanel.DragFormat` with the host page as the value.
  - `Controls/ImageViewer`: the full-window picture viewer, drawn on the shell's dialog layer (`Dialogs.Layer`), with
    page-specific actions (`ViewerAction`). The Gallery page and a catalog's gallery both use it.
  - `Infrastructure/`: `Prefs` (per-profile UI settings in `profiles.prefs`: `gallery.*`, `dump.*`, `shots.zoom`, `catalog.strip.zoom`, `grid.*`, `web.layout`, `web.size`, `rank.mode`, `rank.size`, `tourn.size`, `tourn.mode`, `web.strip`,
    `assign.*`, `folders.*`, `catalog.gallery.open`, `catalog.shots.open`, `player.queue`, `player.panel`, `rank.incard`, `tourn.incard`, `catalog.freeze`, `freeze`/`pl.freeze`/`rd.freeze`), `LinkProber` (reads link pages in the background, 3 at a time, and raises the static `Probed`
    event), `LinkActions` (edit, delete, open, copy shared by Web links and the Dump).
  - `KeyMap`: every customizable shortcut (`KeyAction`: id, group, label, default; kind `App` = WPF gesture string
    "Ctrl+Shift+C" from `Key.ToString()`, kind `Player` = one browser `e.key` for `player.html`), user keys in the setting
    `keys.map`. `ShellWindow.OnKey` runs the Anywhere and Catalog page groups; `PlayerWindow`/`GridWindow` read `pw.*`;
    the player page gets its map in every `load` message (`keys`) and a `keys` message on change. `KeySheet` is F1,
    `KeyEditor` the rebinding dialog (captures on `Dialogs.Layer` so the dialog's Esc/Enter don't fire). New page
    shortcuts go in `KeyMap.Actions` (or `KeyMap.Fixed` when not rebindable), never as raw `Key` checks. The group
    `KeyMap.Shelves` (`shelf.dump`, `shelf.other`, `shelf.restore`) is matched by the Web links, Folders and Dump
    pages' own key handlers (`KeyMap.Match`), not the shell; the view-models' `ShelfKey` do the moves (`MoveEach`: one
    Undo for a selection that goes both ways). `KeyText.Of(id)` is an action's key for menus (null when turned off).
  - `FullscreenHelper`: true fullscreen for `WindowChrome` windows (monitor rect + topmost while active); a maximized
    chrome window stops at the work area and the taskbar covers the player's timeline.
  - `Controls/ImageEditor`: crop / rotate / mirror on the full-size picture with undo; `CoverView` has `FocusX`, `Zoom`,
    `Fit` and `Mirror` (the backdrop's options; defaults draw exactly as before).
  - Catalog page drag and drop (`CatalogView` code-behind): drop targets are found by walking up to a `ClipVM` or
    `SectionGroup` DataContext, or a `Tag="drop:cover|backdrop|gallery"` element; internal drags use the formats
    `bm.catalog.clips` / `bm.catalog.section`.
  - Links into a catalog: … › **Add a link…** and **Paste a list of links…** (also under **Add**) take every link of the
    text (`LinkParser.Extract`) to `CatalogVM.AddLinks`: new links go to the Inbox (`WebRepo.AddMany`), are probed
    (`LinkProber`) and are filed into the catalog once each (`WebRepo.IdsOf` + `ClipRepo.AssignWebItems`, into the
    season shown on a series), with an undo that removes only the clips it made.
- `Reader/` (comics):
  - `ReaderWindow` + `reader.html` (embedded; served on `https://bm.local` by interception, pages at
    `/pg/<token>/<i>` straight from the open `ComicBook`, `no-store`). **Seamless strip:** every page's top and height
    are whole device pixels taken from one running total in device pixels (`round(width·dpr·h/w)`), divided by dpr
    for CSS, and the column's width and left edge are whole device pixels too. Never size pages with CSS percentages
    or `height:auto`: fractional edges show as hairlines at 125–175% scaling. Placeholders keep each page's height
    until its picture loads (IntersectionObserver), and the place is kept as page + offset within it.
  - Saving: the place is saved every ~2 s while scrolling; `ReaderWindow.Saved` (pages reload) is raised only on a
    chapter switch, the end of a chapter, leaving the window and closing it. Only `SaveProgress` sets `read_at`, so the
    **bookmark** (the chapter with the latest `read_at`; a tie goes to the later chapter) never moves on a read/unread
    mark. Undo of a mark is `RestoreReading` with the chapters as they were (`ForComics` for whole comics).
  - Page messages beyond load/pos: `dim` (a CSS filter on `#strip`; prefs `reader.dim`, `reader.warm`), `fs` (the
    corner page counter), `note` in `load` (the resume hint). Width is kept per comic (`reader.width.<id>`, falling
    back to `reader.width`). Auto-scroll runs one rAF loop (`ticking`: `ShowChapter` re-posts `auto` on every load);
    at a chapter's end with a next one it counts down (`autoNext`, 3 s) and posts `next`; going up, A or any paging
    key turns it off and cancels the countdown.
  - Chapter tiles on a comic's page: `ImageLoader.FirstPage(path)` (`page:` source) decodes the first page in memory
    only (never the disk cache), shrunk to the tile and cropped to its top. Picks (chapters, and comics on the Read
    page) survive reloads by id and are dropped when a filter hides them.
  - Keys: the `Reader` group in `KeyMap` (`rd.*`). Character keys never reach WPF from WebView2, so the page posts
    the bound ones (`KeyMap.PageCode`, browser `KeyboardEvent.code`) back to the host. `rd.down`/`rd.up` (Space,
    Shift+Space) run in the page itself (`page(dir)`: 7/8 of the view, smooth, presses within 450 ms add up; at the
    end it posts next), so `PageKeys` sends each binding's action id. The bar's buttons are `Focusable="False"`: a
    focused WPF button would take Space as a click.
  - `PullWindow` ("From a web page"; the capture is `PullLane`, one per page; `SeriesPage` reads a series page's
    links, title, cover candidates and its state in words): a visible **InPrivate**
    WebView2 (shared `WebEnv`; cache disabled and the Page domain enabled over CDP). Ads are blocked per the window's
    own **Block ads** switch (pref `pull.adblock`, by default as Settings' ad blocking); `Image` requests are never
    blocked. It finds chapter links with `ChapterLinks.Find`, then for each ticked chapter:
    - Open: `NavigateAsync` is done on load, or 8 s after DOMContentLoaded when something never finishes; a
      401/403/503 gets 20 s to reload itself (checks that pass on their own); 401/403/503/429 then stop the run with a
      message, 404/410 fail the chapter. Redirects of the chapter's own navigation may change site (`_navIds`); once
      the page is open, `_holdPage` cancels every other navigation (ads, readers that move on by themselves).
    - The page helper `window.__bmPull` (`Helper`): `wake()` gives lazy pictures their real address from the usual
      `data-` attributes; `step()` scrolls the box holding the most picture height (or the page) and records every
      loaded picture (`seen`: readers that drop pictures as you scroll); `pics()` + `ColumnOf` find the reading
      column by rendered width; pictures in its line that didn't load are brought into view; `named()` lists picture
      addresses in the HTML per block (pictures, `<noscript>`, inline scripts with `\/` unescaped; never og:image or
      JSON-LD). `PlanFor` adds pictures a block names in the column's folders (between its pages, or anywhere when the
      column has 1–2 pictures) and, without a column, takes folders the page names 3+ pictures in; `load()` loads
      them in the page (`new Image`) so they arrive like the page's own; `Choose` keeps the column's size (85–230% of
      its natural width). SVG placeholders never count as pictures.
    - Bytes: as received in `WebResourceResponseReceived` (any type but a deny-list, kept when `ImageSize` sniffs a
      picture), else `Page.getResourceContent`, blob: through `Runtime.evaluate` (fetch, or a canvas when the page let
      the address go), data: decoded. Up to 10% missing on the second try is saved with a note.
    - A fixed element over the middle of the page without big pictures (an age question) makes it wait up to 2 min
      for the user, then try the chapter again.
    - Rows show `State` and `Why`; `Data\logs\pull.log` gets a line per chapter (counts and causes, no addresses).
      It stops after 3 failures in a row, or at once on a halt (429…).
    - **Lanes:** up to 4 pages at once (pref `pull.lanes`): the window's WebView2 plus extra ones in `LanesHost`, all
      full-size in one grid cell, InPrivate in the same session (cookies shared). The one shown is raised with
      `SetWindowPos(HWND_TOP)` from its tab. Never hide or shrink a lane: hidden pages are throttled (lazy pictures
      never come) and narrow ones get mobile layouts and small `srcset` pictures. The lanes take ticked chapters from
      one queue (everything on the UI thread), each with a 2.5 s pause between its chapters; a lane waiting for the
      user (`PullLane.Waiting`) comes to the front with its tab marked.
    - Up to 5 windows (`PullWindow.Open`): one per comic; a comic's own window is brought back. `Open(id, getNew)`
      gets the new chapters once its series page is listed. Listing the comic's own series page records a look
      (`SetCheck`); a run ends with `SetNewChapters`.
    - **Keep it generic:** no site-specific adapters, no bot-check or Cloudflare workarounds, no attaching to the
      user's browser, no canvas/blob descrambling, no clicking through a site's notices. The user handles anything a
      site asks for in the visible page. Test it only against synthetic pages on 127.0.0.1.
  - `ChapterChecker`: the look for new chapters (pref `comics.check`: week, day or off), online runs only. A timer (2
    min after start, then every 30 min) takes up to 12 due comics of the open profile, one at a time 6 s apart, in an
    off-screen InPrivate WebView2 (a `PullLane` numbered 0): it opens the series page, reads `SeriesPage.Script` up to
    3 times (lists that fill in late), compares with `Chapters.Known` and calls `SetCheck`; `Checked(id)` refreshes the
    comic's page and tiles. It reads links and text only: it never clicks, answers or downloads anything. The log
    gets counts only. A page it can't read gets a `check_note`; the user opens it in the pull window.
  - `ViewModels/ComicTools` (imports, covers from the first page, folder pickers), `CatalogVM.Comic.cs` (the
    chapter list, `ChapterVM`, Read next), `HomeVM("comic")` (the Read page, `ContinueChapters`).
  - Every chapter is opened through `App.Lib.ChapterFiles` (reader, first-page tiles, covers), never by its path. A
    stored chapter has no "Show in Explorer": its menu exports it instead.
  - The Read page: zoom (`HomeVM.ZoomSteps`, pref `rd.zoom`; the bar in the filters row, Ctrl + wheel, Ctrl + plus /
    minus / 0; tiles under 140 px wide show the name and counts only, `TileRow.Small`), its own orders
    (`HomeVM.ComicSorts`, each going one way first and reversed by the arrow: `rd.sort`, `rd.reverse`; comics without
    the key come last either way, ties by name), the reading filter (`rd.reading`), a Read button on tiles (on hover)
    and list rows, a progress bar, and Export in the tile menu and the selection bar.
  - `Infrastructure/ComicExport` (Export: a comic, picked chapters or picked comics; pref `comic.exportAs`, never into
    the data folder) and `Infrastructure/Busy` (a progress dialog whose button stops the work, for long jobs off the UI
    thread). `ViewModels/SettingsVM.Store.cs` holds Settings › Storage's Comics and File names rows: Move checks free
    space and backs up the library (`before-moving-comics`) first; Hide takes no backup, as an older copy would point
    at names that are gone.
- Saving videos (`ViewModels/DownloadsVM.cs`, `Core/Downloads/Saving.cs`, `Controls/DownloadsButton`).
  - `DownloadsVM` holds the session's saves (newest first, up to 40) for the Downloads button of the main window, the
    player and the grid; a save started from a window opens that window's list. Three run at once; the others wait.
  - `SaveClip` (the player's Save, the catalog's Save the video): a DirectStream plan that isn't HLS is saved by
    `HttpSaver` with the plan's headers (as the proxy sends them; it resumes with ranges after a drop); anything else
    goes to `YtDlpSaver` with the clip's link (`--progress-template` lines `BMDL …`/`BMPP …`, `--print
    after_move:filepath`, `--` before the link; with ffmpeg `-f bv*+ba/b --merge-output-format mp4/mkv`, else `-f b`).
    A link's own video sets `web_items.download_path` (`WebRepo.SetDownload`), so the downloaded-copy resolver plays it.
  - The player's `OnDownloadStarting`: its own video (the ⋮ menu's Download, Save video as; `MediaServer.SourceOf`)
    is cancelled and saved by the app (`SaveSource`: a copy for a file, `HttpSaver` for a stream, yt-dlp for HLS). A
    site page's video, music or picture file (`SaveFiles.IsMedia`) is saved by WebView2 itself into the save folder and
    followed (`TrackPage`); anything else is cancelled with a note. A Save as pick is kept: it's told apart from the
    browser's own folder (`Profile.DefaultDownloadFolderPath`). Closing the player while a page's file is saved hides
    it, muted, until `PageSaveEnded`; `App.Quitting` lets it close. The grid saves its tiles' own videos only.
  - Names come from `SaveFiles.Reserve` (no file of that name in the folder, none taken by a running save); files are
    written as `.part` and renamed when whole; a stopped or failed save leaves nothing. The folder is the profile pref
    `save.folder` (default `Videos\BasicMedia`). The main window asks before quitting while saves run.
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

## WebView2 traps (learned the hard way)

- `WebResourceRequested` reads a response stream completely before handing it to the page, and reads all intercepted
  responses one after another on one thread; aborting does not stop it. Never serve media through it: video stalls and
  seeking waits for whole files. That is why media goes through the loopback `StreamServer`.
- `https://bm.local` (intercepted) may load `http://127.0.0.1:<port>` without a local-network prompt. Keep the CORS
  header, or canvas screenshots of streams break.
- Runtime 158 plays HLS natively; DASH and HEVC do not play.
- `DownloadStarting`: `Handled = true` hides the browser's own download box; `ResultFilePath` set in the handler moves
  the file; `Cancel` stops it. The video controls' ⋮ menu offers Download for http(s) sources like the StreamServer's.
- `AddScriptToExecuteOnDocumentCreatedAsync` runs in iframes too; `NavigationStarting` fires only for the top level.
- A syntax error anywhere in `player.html`'s (or `grid.html`'s) script silently breaks all built-in playback (the page
  never posts `ready`). Run `node --check` on the script after editing; watch for apostrophes inside single-quoted strings.
- `WebView2CompositionControl` (web content drawn as a WPF element: no airspace, clipped like any element) needs the
  Windows SDK projection: without the `-windows10.0.17763.0` target it throws `FileNotFoundException:
  Microsoft.Windows.SDK.NET` on its first frame. `RenderTargetBitmap` doesn't capture it (dev shots draw
  `CapturePreviewAsync` frames over the window), and `FpsDivider` is internal in SDK 1.0.4314.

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
- A binding's `StringFormat` formats with en-US, not the user's culture, while C# `N0` uses the user's culture. Add
  `ConverterCulture={x:Static glob:CultureInfo.CurrentCulture}` or format the text in C#.
- `DataContext="{Binding X}"` on an element also re-targets that element's own other bindings. Put size or margin
  bindings that need the outer context on an outer element.
- A static event (such as `LinkProber.Probed`) keeps every subscribed page alive. Subscribe in `ActivateAsync` and
  unsubscribe in `Deactivate`.
- Collapsing a button inside a list row shifts the columns after it; use `Hidden` to keep rows aligned.
- `BitmapImage` decodes only a GIF's first frame, and `GifBitmapDecoder`'s frames are patches (an offset, see-through
  pixels, a disposal), not whole pictures. Compose them (`GifFrames`); check against another decoder (Pillow).
- `IsMouseOver` of an element under overlays (pills, frames, progress bars) turns false over them. Bind a hover effect
  to the container (`ElementName` of the tile, or `RelativeSource AncestorType=Grid`).
