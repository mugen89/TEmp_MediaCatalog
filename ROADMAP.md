# Roadmap

Ideas for what to build next: features and quality-of-life fixes, not promises.

Sizes are rough:
- **S**: small, an evening.
- **M**: medium, a few days.
- **L**: large, a week or more.

Tags:
- **web app**: the Docker web app has it and this app doesn't yet.
- **groundwork**: the tables or code it needs already exist.

## New in 0.14.1

- Side by side on the Rankings page and in a tournament's match: every tile has a Pick (or Wins) button, and the
  next clips load in the window; Skip these and Another match are in its bar.

## New in 0.14.0

- Clips play inside their cards on the Rankings page and in a tournament's match (**In the cards**), several at once.
- Rating, renaming and screenshots wherever a clip plays: the player's bar, Play together tiles, cards.
- The player's queue: Ctrl+click or Play next / Add to the queue from any page that plays clips, move and remove in
  the queue's menu, and Save as a playlist.
- Tags: a chip editor with suggestions, tags on clip tiles and rows, a filter by tags, and tags for several clips at
  once.
- Pin the top of a catalog page (down to the cover) or the filters of the Catalogs, Playlists and Read pages.
- A renamed link clip shows its new name. A catalog opened after scrolling another starts at the top, and Back
  returns to where you were.

## New in 0.13.0

- Settings › Storage › Move comics into the library: every chapter is encrypted into the data folder (checked before
  its original goes to the Recycle Bin, or for good if you choose), and chapters from web pages are saved there from
  then on.
- Settings › Storage › Hide file names: every file the library keeps gets a random name with no ending, and new ones
  too; the real names stay in the library, so exports are properly named.
- Export for comics: a comic, picked chapters or picked comics, as properly named .cbz files or folders of pictures.
- The Read page: zoom (bar, Ctrl+wheel, Ctrl+plus/minus), sorting by last read, name, date added, last chapter added,
  unread chapters, progress, chapters, new chapters, rating or last opened, each either way round; a reading filter
  (with unread chapters, reading, not started, all read); a Read button and a progress bar on tiles; chapter and
  unread counts in the header.

## New in 0.12.0

- A comic's chapters as tiles of their first pages (small, medium or large), or a line each as before.
- Picking several chapters (Select, Ctrl+click, Shift+click, Ctrl+A) to mark them read or unread at once, read the
  first or take them off, with Undo. On the Read page, picking comics marks every chapter of them read or unread.
- The bookmark: the chapter read last has a ribbon with where you stopped and when; the Continue card says it too, and
  a comic read to the end offers Read again. A chapter's menu has Mark unread from here on.
- The reader: brightness (☀, or B a step at a time) and a warmer tint; each comic keeps its page width; scrolling by
  itself goes on to the next chapter after a 3-second countdown; full screen shows the page number in a corner; coming
  back to a half-read chapter says where you are.

## New in 0.11.0

- Videos can be saved on this PC: the player's Save button, a web clip's Save the video, or the video's own ⋮ menu ›
  Download (which the player used to stop without a word). A saved link then plays from the PC. Straight streams are
  saved from their address; videos in a site's own player, or in pieces, with yt-dlp.
- Downloads, in the title bar of the main window and of the player, shows every save's progress, speed and time left,
  and stops one or shows it in Explorer.
- A video, music or picture file a site's own page offers is saved (other files are still stopped), and closing the
  player doesn't cut it off.
- Settings › Saving videos: where they go (Videos\BasicMedia by default, each profile its own).

## New in 0.10.0

- Chapters from a web page come up to four at once (each in a page of its own at full size, shown by tabs), and up
  to five of these windows can be open at once, one comic each.
- Comics are ongoing or completed: set by hand, or taken from the series' page when it says so in words.
- New chapters are looked for every week (or day) on each ongoing comic's series page, out of sight, reading only its
  chapter list: tiles show **N NEW**, the Read page can show only those, and **Get N new chapters** gets them.
- In the reader, Space goes down a screen and Shift+Space up, as in a browser.
- GIF covers and backdrops play on their catalog's page, and on tiles when you point at them.

## New in 0.9.1

- Chapters from a web page work on many more sites: they load the pictures a page names in its HTML or scripts (lazy
  pages, readers that show one page at a time), scroll reading boxes as well as pages, keep the pictures a reader
  drops as you scroll, take pictures sent as plain data or held as blob:, don't wait on pictures that never finish,
  wait for you when a notice covers the page, and say per chapter what they got or why not (with a log). A Block ads
  switch in the window.

## New in 0.9.0

- Read: comics whose chapters are folders of pictures or .cbz/.zip files, imported from a folder (one series or a
  folder of series), or got from a series' web page in a private browser window that saves the pictures each chapter
  page shows as a .cbz file. The reader joins the pages with no seam at any display scale, remembers the place, and
  goes on to the next chapter. Continue reading on the Read page.
- The About card shows its pieces as tiles (three sizes), a list or a table, and stops level with the cover with
  Show more for the rest.
- `.vid` video files are found by scans and play (the real format is read from the file).
- The Hide watched and Hide read chips show their icon on Windows 10 too.

## New in 0.8.0

- The About card is made of pieces: facts in a grid (Born with the age, Country, Website…), long text under its own
  heading, and the description. Pieces of one catalog (+ on the card, or `Name: value` lines in Edit the About),
  About sets with templates (Person, Film, Series, Course, Channel), and making pieces of descriptions for one
  catalog or every catalog at once (with Undo).
- Shelf shortcuts in Web links, Folders and the Dump: Ctrl+D to the Dump, Ctrl+M to the other shelf (Web 1 ↔ Web 2,
  Video ↔ Video 2), Ctrl+Shift+D back from the Dump.

## New in 0.7.0

- Folders: shelves as in the web app (Inbox, Video, Video 2, Dump, All), tiles with Windows thumbnails, a Location
  column, sub-folders, and the File into… strip.
- A catalog's Gallery and Screenshots strips fold away (Screenshots starts folded).
- Paste a list of links into a catalog.
- Animated GIFs play; a clip's screenshots play as a preview on hover.
- The player's queue panel: jump to a clip, find one by title.
- Clear Dump works like a recycle bin: links no catalog uses are deleted, links a catalog uses stay (on no shelf).

## New in 0.6.0

- Field sets: named lists of catalog details, a default set, and a set per catalog.
- Customizable keyboard shortcuts, and F1 lists them all.
- Drag and drop on a catalog page: files, pictures, relinking a clip, reordering clips and sections.
- Picture editing: crop, rotate, mirror.
- More backdrop options: whole-picture mode, zoom, position, mirror, custom height, title placement.
- Catalog name can be selected, copied and renamed.
- Clear Dump; Reset rankings (Developer tools); fullscreen covers the taskbar.

## New in 0.5.0

- Web links as tiles.
- Dump: **Delete** takes files out of the library too.
- Settings › Maintenance: **Clean up missing files**.
- Zoom on the Gallery, the Screenshots page and a catalog's strips.
- Catalog filters by clip and image count.
- Screenshots apart from the picture gallery: a strip on each catalog page, and a switch in the Gallery.
- **Play together**: 2 to 9 clips at once.

## Top picks

A possible order:

1. **Thumbnails and durations for local videos** (M). File clips show a placeholder until they get a cover, and their
   length is known only after they have played. This is the biggest visual gap.
2. **Player bookmarks and an A–B loop** (M, web app, groundwork).
3. **Search everything** (M). One box over catalogs, clips, notes, tags and links.
4. **Home shelves and activity** (M, web app, groundwork).
5. **Undo the last ranking pick or tournament result** (S).
6. **Relink missing files** (M). The next step after the clean-up: find moved files instead of forgetting them.
7. **Scheduled backups and Restore** (M).
8. **Release automation** (S).
9. **Core tests** (M).

## Home and discovery

- **Smart shelves** (M, web app, groundwork). Recently added, Favorites, Top rated, Unwatched and Recently opened
  next to Continue watching. Each shelf can be hidden or moved.
- **Saved views** (S, web app, groundwork). Give the current Catalogs filters and sort a name, then pick them from a
  menu. Filters cover category, tags, rating and clip and image counts. The importer already brings the web app's
  saved views over.
- **Activity** (M, web app, groundwork). A 26-week heatmap of what you opened and watched, with streaks. Opens are
  already recorded.
- **Surprise me** (S, web app). Play a weighted-random clip, favoring unwatched and better-rated ones. Works for the
  whole profile or for one catalog.
- **Since your last visit** (S, web app, groundwork). A banner on a catalog listing what was added since you last
  opened it.
- **Pinned catalogs** (S). Keep a few catalogs at the top of Home and in the sidebar.
- **Rediscover** (S). A shelf of well-rated clips you haven't opened in months.
- **Stats** (M). For each catalog and category: clips, hours, watched share, most played and the spread of ratings.
  Also the library's size on disk.
- **Random catalog** (S). Open a catalog at random from the current filters.

## Search and navigation

- **Search everything** (M). One box (Ctrl+F) over catalogs, clips, sections, notes, tags, custom fields and links.
  A result opens its catalog with the clip highlighted.
- **Command palette** (M). Ctrl+P runs any action, or opens any page, catalog or playlist by name.
- **Search syntax** (S). Terms like `rating:>=4`, `tag:x`, `watched:no`, `duration:<10m` and `ext:mkv` in every search
  box.
- **Shortcut sheet** (S). `?` lists the keys of the current page.
- **Custom shortcuts** (M). Change the main keys in Settings.
- **Back and forward** (S). Alt+← and Alt+→, and the mouse's side buttons, move between pages and keep scroll
  positions.
- **Split view** (L). Two pages side by side, such as the Dump next to a catalog, so you can drag between them.

## Catalogs and clips

- **Catalog templates** (S). Start a catalog with another catalog's sections, custom fields, page style and category.
- **Duplicate and merge catalogs** (M). Copy a catalog with its clips, or merge two: clips, sections, tags, gallery and
  journal.
- **Tag manager** (S). Rename, merge and delete tags across the profile, with counts.
- **Archive** (S). Hide a catalog from Home without deleting it. An Archived filter brings it back.
- **Trash** (M). Deleted clips, sections and catalogs wait 30 days before they go for good.
- **Drag to reorder** (M). Clips and sections in Manual order, and catalogs on Home.
- **Emoji reactions** (S, web app, groundwork). The column exists; it needs a picker and badges.
- **Custom fields as sort keys and filters** (S). Sort or filter by a field such as year, director or source.
- **Collage covers** (S). A catalog without a cover shows four of its clips' pictures.
- **Episode numbers from file names** (S). Read SxxEyy or 1x02 and put episodes into their seasons, in order.
- **Skip intro** (S, series). Set an intro length per season; one key skips it.
- **Clip details panel** (M). A side panel you can edit in place:
  - the file's path, size, codec and resolution;
  - when the clip was added and last opened;
  - its notes, tags and screenshots.
- **Batch rename** (S). Clip titles from file names, with patterns that strip junk such as resolution tags.
- **Clips in several catalogs** (S, web app). List them, with a jump to each copy.
- **Copy or move to another profile** (M).

## Playlists and the queue

- **Drag to reorder in the queue panel** (S). The queue's menu moves and removes; dragging would be quicker.
- **Shuffle and repeat** (S, web app). Shuffle, repeat one and repeat all for the queue.
- **Smart playlists** (M). They fill themselves from rules: catalog, tag, rating, watched, duration.
- **M3U import and export** (S).
- **Sleep timer** (S). Stop after this clip, or after a number of minutes.
- **Audio only** (M, web app). A catalog's clips as background audio.

## Player

- **Bookmarks** (M, web app, groundwork). A key drops a bookmark, with an optional note. A strip lists the bookmarks
  to jump to.
- **A–B loop** (S, web app). Two keys loop part of a clip.
- **Mini player** (M). A small, always-on-top player that keeps playing while you browse.
- **Subtitles** (M). `.srt` and `.vtt` files next to the video, with size and delay.
- **Zoom, rotate, brightness** (S). Fill or fit, rotate 90°, and brightness and contrast for dark videos.
- **Volume boost** (S). Above 100% for quiet files.
- **Speed memory** (S). Keep the playback speed from one clip to the next, or per catalog.
- **Rate in the player** (S). Stars and tags in the player's bar, as on Play together's tiles.
- **Seek previews** (M). Thumbnails over the seek bar for local files.
- **Chapters** (M). From the file's own chapters, or from bookmarks.
- **Media keys** (S). Play, pause, next and previous from the keyboard's media keys and Windows' media flyout.
- **Watched threshold** (S). Choose when a clip counts as watched (now 97%).
- **DASH streams** (L). Play sources that are offered only as DASH, either with a media-source player or remuxed by
  ffmpeg.
- **Cast** (L). Send playback to a Chromecast or DLNA device.

## Play together

- **Play in sync** (S). Start, pause and seek every tile at once, with one shared seek bar for side-by-side
  comparisons.
- **Saved walls** (S). Keep a set of clips and a layout to open again.
- **Drag clips onto tiles** (S). From the clips panel, or between tiles to swap them.
- **Mix the sound** (S). Hear two tiles at once, each at a lower volume.
- **More layouts** (S):
  - 1 × 2 for portrait clips;
  - one big tile with three small ones;
  - 4 × 4.
- **Rate them all** (S). Keys for the heard tile's stars, so a whole wall can be rated quickly.
- **Matches in the window** (M). A tournament match plays side by side, and your pick moves on to the next match
  without leaving the window.

## Web links

- **Saves that outlast the app** (S). Pick an unfinished save up again after a restart, from where it stopped.
- **Background link checks** (S, groundwork). Look for dead pages on a schedule. The link-health log exists.
- **Refresh in bulk** (S). Read titles, pictures and lengths again for a selection.
- **Playlist and channel import** (M). Add every video of a public playlist or channel page.
- **Clipboard watcher** (S). Offer to add a link you copy while the app is open.
- **Send from the browser** (M). A `basicmedia:` link protocol or a bookmarklet that puts the current page in the
  Inbox.
- **Per-site defaults** (S). Choose how a site's links play: file, embed, page or browser.
- **Notes and tags on links** (S). Add them before a link is filed.

## The Dump and filing

- **Filing rules** (M). Links from a site, or files from a folder, go to a catalog automatically.
- **Keyboard filing** (S). Number keys for the strip's first targets.
- **Bulk edit** (S). Titles, tags and notes for a whole selection.
- **Snooze** (S). Take an item off the Dump for a week.

## Gallery and pictures

- **Favorites and ratings for pictures** (S).
- **Tags and captions** (M). Searchable.
- **Albums** (M). Sets of pictures inside a catalog's gallery.
- **Zoom and pan in the viewer** (S). Up to 100% and beyond.
- **Rotate and crop** (M). The result is saved as a new encrypted picture.
- **Slideshow options** (S). Interval, order and transitions, and a shuffle across catalogs.
- **Similar pictures** (M). Find near-duplicates by perceptual hash.
- **Import a folder** (S). Every picture of a folder goes into a catalog's gallery.
- **Unused pictures** (S). Find pictures nothing points at, show how much space they take, and clean them up.

## Screenshots

- **Live counts** (S). Screenshot counts and covers update on every page that shows the clip, not only its catalog.
- **Select several** (S). Delete or export them, or use them as covers, in one go.
- **Contact sheet** (M). Evenly spaced frames of a local video, made with ffmpeg and kept as screenshots.
- **Captions** (S). A note on a screenshot, shown in the viewer and searchable.
- **GIF or short clip from an A–B loop** (M). Needs ffmpeg.
- **Quick capture** (S). A key that keeps the whole frame without the crop step.

## Rankings and tournaments

- **Undo** (S). Take back the last ranking pick or the last tournament result.
- **Rename, run again** (S). Rename a tournament, or start a new one with the same clips.
- **Bracket lines and zoom** (M). Lines between the rounds, and zoom to fit for 64 and 128 clips.
- **Titles on tiles** (S). Tournament wins and best placements on clip tiles and in the clip editor.
- **ELO from tournaments** (S). An option to let results count for ELO. Off by default, as in the web app.
- **Head-to-head** (S). Show the record when two clips meet again.
- **Round robin and Swiss** (M). Formats where every clip plays several matches.
- **Any size** (S). Byes, so any number of clips can enter, not only powers of two.
- **ELO history** (S). A clip's rating over time.
- **Leaderboards and seasons** (S). Top clips per catalog and category, and standings that start over each year.
- **What a random pick does** (S). Choose it, such as adding the clip to a playlist or marking it as a favorite.
- **Export results** (S). As CSV or Markdown.
- **Catalog against catalog** (M). Tournaments between whole catalogs, played with their best clips.

## Files, folders and video tools

- **Thumbnails and durations** (M). Read them with ffprobe and ffmpeg when they are in `Tools` or on the PATH, or
  else from Windows' thumbnail cache. Store the frames encrypted, like the other pictures.
- **Media info** (S). Codec, resolution, bit rate and audio tracks in the clip's details.
- **Watch folders** (M). Pick up new, moved and deleted files without a manual scan.
- **Relink missing files** (M). Find moved files by name and size, and point their clips at the new place.
- **Duplicate files** (M). Find them in Folders, by size and hash.
- **Folder to catalogs** (S). One catalog per sub-folder, with sections from the folders below.
- **Organize on disk** (M). Move or rename files into a catalog's folder, with a preview and undo.
- **Video tools** (L, web app, groundwork). Convert, cut, merge, enhance and extract audio with ffmpeg, as jobs with
  progress. The Edits work list exists.
- **Remux for playback** (M). Rewrap files the player can't open, such as some MKV and AVI files, as MP4 on the fly
  with ffmpeg.
- **External player per format** (S). For example VLC or mpv for what the built-in player can't play.

## Privacy and security

- **Lock after idle** (S). Ask for the profile PIN again after some minutes away.
- **Panic key** (S). One key hides the window and pauses playback.
- **Hide from screen capture** (S). Keep the window out of screenshots and screen sharing.
- **Blur covers** (S). Per profile or catalog, sharp again on hover.
- **Private catalogs** (M). Catalogs that ask for the PIN even inside an open profile.
- **Incognito** (S). Playback that records no history, progress or activity.
- **Clear history** (S). A profile's opens, activity and Continue watching.
- **Protect the picture key** (M). An optional passphrase or Windows DPAPI, so a copied `Data` folder alone doesn't
  open the pictures.
- **Encrypted library** (L). Encrypt the database itself, with SQLCipher.
- **PIN lockout** (S). A wait after several wrong PINs.

## Data safety, import and export

- **Scheduled backups and Restore** (M). Keep the last few, and restore one from Settings.
- **Profile export and import** (M). One zip with catalogs, links and pictures, for another copy of the app.
- **Check the library** (S). Run the integrity check of `bmcli check` from Settings.
- **Export a catalog** (S). As CSV, JSON or a self-contained HTML page.
- **One running copy** (S). A second start brings the open window forward.

## Windows integration

- **Tray icon** (S). Keep running in the tray, with quick actions.
- **Global hotkeys** (S). Play, pause and show the app from anywhere.
- **Send To** (S). A BasicMedia entry in Explorer's Send To menu puts files on the Dump.
- **Jump list** (S). Recent catalogs on the taskbar icon.
- **Drag out** (S). Drag clips to Explorer or another app as files.
- **Start with Windows** (S). Minimized.
- **Notifications** (S). Windows notifications when a long job finishes.
- **Taskbar buttons** (S). Play, pause and next under the player's taskbar thumbnail.

## Appearance and accessibility

- **Accent colors** (S). Choose the accent of any theme.
- **Theme editor** (M). Make your own theme and share it.
- **Follow Windows** (S). Switch between a light and a dark theme with the system.
- **Scale and density** (S). A zoom for the whole app, and a compact mode.
- **Reduce motion** (S).
- **High contrast** (M). Follow Windows' contrast themes.
- **Screen readers** (M). Names and help texts for every control.
- **Translations** (L).

## Performance and reliability

- **Real-library scale** (M). A pass with hundreds of catalogs and thousands of clips, pictures and links.
- **Thumbnail cache** (S). Small decoded copies for grids, so big pictures aren't decoded at full size.
- **Faster start** (S). Show Home before background work finishes.
- **Crash recovery** (S). Reopen the last page and say what happened.
- **Diagnostics** (S). Open the log folder, and copy the versions and paths for a bug report.

## Engineering

- **Core tests** (M). Turn the checks used so far into tests: the bracket engine, the picture vault, the importer and
  the repositories.
- **Release automation** (S). The GitHub Actions workflow that builds and publishes a release for a `v*` tag is
  written. Pushing it needs the `workflow` scope on the GitHub token.
- **Code signing** (M). So Windows SmartScreen stops warning on first start. Needs a certificate.
- **Visual checks** (M). Compare `--dev-shot` pictures with the last release's.
- **Smaller updates** (M). Download only what changed.

## Comics and reading

- **Page by page** (M). One or two pages at a time, right to left for manga, as a choice next to the long strip.

- **Clean up read chapters** (S). Move the files of chapters you have read to the Recycle Bin.

- **Reading stats** (S). Chapters read per week, time spent, comics finished.

## Bigger ideas

- **Phone remote** (L). A small page on the local network to browse the library and control playback.
- **Online metadata** (L). Posters, descriptions and years from an online database. Opt-in, with your own API key.
- **Suggested tags** (L). Tags suggested from screenshots by a model that runs on your PC.
- **Scene detection** (M). Chapters and screenshots at scene changes, with ffmpeg.
- **Sync between PCs** (L). Through a folder you sync yourself.
