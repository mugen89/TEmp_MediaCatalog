# Roadmap

Ideas for what to tackle next: features and quality-of-life fixes, not promises. **From the web app** marks what the
Docker app has and this app doesn't yet. Sizes are rough: **S** small, **M** medium, **L** large.

## Suggested next

1. **Thumbnails and durations for local videos** (M). A file clip shows a placeholder until you set a cover or take a
   screenshot, and its length is known only once it has played. Read them with ffprobe and ffmpeg when they are in
   `Tools` or on the PATH, or else from Windows' own thumbnail cache, and store the frames encrypted like the other
   pictures.
2. **Player: bookmarks, an A–B loop, loop and shuffle** (M, from the web app). A key drops a bookmark with an
   optional note, and a strip lists them to jump to; two keys set a loop over part of a clip; the queue gets loop
   and shuffle toggles.
3. **Home: smart views, saved views and activity** (M, from the web app). Recently added, Favorites, Top rated and
   Unwatched next to Continue watching (the queries exist), the saved views the importer already brings over, and a
   26-week heatmap of what you opened (opens are already recorded).
4. **Search everything** (M). One box (Ctrl+F) over catalogs, clips, sections, notes, tags and links; a result opens
   its catalog at the clip.
5. **Undo** (S) for the last ranking pick and the last tournament result.
6. **Release automation** (S). The GitHub Actions workflow that builds and publishes a release for a `v*` tag is
   written; pushing it needs the `workflow` scope on the GitHub token.

## From the web app

- **Surprise me** (S): play a weighted-random clip, favoring unwatched and higher-rated ones.
- **Focus review** (M): full screen, one clip at a time, with keys to rate (1–5), mark watched (W), favorite (F),
  remove (Del) and move on (← → Space).
- **Emoji reactions** on clips (S): the column exists; it needs the picker and the badges.
- **Since your last visit** (S): a banner in a catalog with what was added since you last opened it. Opening a
  catalog already returns the previous visit.
- **Duplicate finder** (S): clips that are in more than one catalog, with a jump to each.
- **Slideshow** of a catalog's covers (S), hands-free, with an interval.
- **Play audio only** (M): a catalog's clips as background audio.
- **Grid** (L): a video wall of 2 to 4 clips playing at once, muted except the one you solo, full screen split into
  tiles.
- **Download a link's video** (M) with yt-dlp, so it plays offline and survives the page going away.
- **Video tools** (L): convert, cut, merge, enhance and extract audio with ffmpeg, as jobs with progress (the web
  app's original core).

## Rankings and tournaments

- Rename a tournament, and **Run it again** with the same clips (S).
- Lines between the rounds of a bracket, and zoom to fit for 64 and 128 clips (M).
- Tournament titles and best placements on clip tiles and in the clip editor (S).
- An option to let tournament results count for ELO too (off by default, as in the web app) (S).
- The head-to-head record when two clips meet again (S).
- Random mode: choose what a pick does, such as add to a playlist or mark as favorite (S).
- Export results as CSV or Markdown (S).

## Screenshots and pictures

- After a screenshot in the player, update the clip's count and cover on the page that opened it (S). Cards keep
  the values they were drawn with until the page reloads.
- Select several screenshots to delete, export or use as covers (S).
- **Contact sheet** (M): evenly spaced frames of a local video, made with ffmpeg and kept as screenshots.
- **Protect the picture key** (M) with an optional passphrase or Windows' DPAPI, so a copied `Data` folder alone
  doesn't open the pictures.
- Find similar pictures in the Gallery, by perceptual hash (M).

## Player

- A mini player: small, always on top, playing while you browse (M).
- DASH streams (L): play sources that yt-dlp offers only as DASH, with a media-source player or by remuxing through
  ffmpeg into the local stream server.
- Subtitles for local files, from `.srt` or `.vtt` files next to the video (M).
- Keep the playback speed from one clip to the next (S).

## Library, folders and files

- **Watch folders** (M): pick up new, moved and deleted files without a manual scan.
- **Relink missing files** (M): find moved files by name and size, and point their clips at the new place.
- Duplicate files in Folders, by size and hash (M).
- Clip titles from file names in bulk, with patterns that strip junk such as resolution tags (S).

## Data safety

- Scheduled library backups that keep the last few, and **Restore** in Settings (M).
- Export a profile as one zip (catalogs, links and pictures) and import it into another copy of the app (M).
- **Check the library** (S): an integrity check, and a clean-up of pictures nothing uses.

## Engineering

- A Core test project built from the checks used so far: the bracket engine, the picture vault, the importer and
  the repositories (M).
- A performance pass at real-library scale: hundreds of catalogs, thousands of pictures and links (M).
- Code signing, so Windows SmartScreen stops warning on first start (M; needs a certificate).
- A diagnostics button in Settings: open the log folder, and copy the versions and paths for a bug report (S).
