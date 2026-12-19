# BasicMedia Desktop

A portable Windows app for building catalogs of clips (local files and links from any site) and playing them.
It is the desktop successor of the BasicMedia web app (Docker), and imports that app's catalogs, links and images.

> Early days (0.x): things move fast and the library format may still change between versions.

## Features

- **Profiles.** Each profile is its own space with its own categories, catalogs, links and folders, for example one for
  films, one for series and one for tutorials. A profile can have an optional PIN, a theme and a default page style.
- **Catalogs.** Each catalog has a cover, backdrop, an About card, tags, sections, an image gallery,
  ratings, favorites, watched state with resume, a journal and a spotlight. Links wear a red frame and a red badge so
  they stand apart from files (amber when the page is gone), here, on the Dump and on Home.
- **Catalog name.** Select the name with the mouse to copy part of it, or use the copy button (Ctrl+Shift+C) for the
  whole name; rename with the button next to it, F2 or a double-click.
- **The About card.** A catalog's About is made of pieces: short facts in a grid (Born, Country, Height, Website…),
  long text under its own heading (Biography, Career…), and the description. Each piece has a kind: text, long text,
  number, date, **birth date** (the card shows the age: *12 April 1985 · 41 years old*), **country** (type or pick from
  the list), link (opens in the browser) or choice. Right-click a piece to copy it, open its link or remove it.
  - **Pieces of one catalog.** **+** on the card adds a piece to that catalog only; **Edit the About** (Ctrl+E) edits
    the description and every value, and takes new pieces typed as `Name: value` lines (paste a whole list at once).
  - **About sets.** Predefined lists of pieces for many catalogs: start one from a template (*Person*, *Film*,
    *Series*, *Course*, *Channel*) or from a catalog's pieces (**Save these pieces as a set…**), mark one as the
    default, and switch a catalog to another set with the set button on its About card (or Settings › Profile ›
    **About sets…**). Values are kept by piece, so switching sets loses nothing.
  - **Make pieces of a description.** Lines such as `Born: 12 April 1985` and `Heading:` sections in a description
    become pieces: for one catalog (the card's **…** menu), or for every catalog at once (**About sets… › Make pieces
    of the descriptions…**), which counts the names, can make a set of them, backs the library up first and can be
    undone.
  - A category's own piece list still works for catalogs that choose no set.
  - **How it looks.** The view button on the card switches between **tiles** (each piece in its own box, side by side,
    in three sizes), a **list** and a **table** (names on the left, values on the right). By default the card stops
    level with the bottom of the cover and **Show more** opens the rest; the same menu turns that off. The choice is
    the same for every catalog.
- **Backdrop.** Small to XXL or a custom height in pixels; fill the banner (crop) or show the whole picture with a
  blurred copy or a solid color around it; zoom, horizontal and vertical position, mirror, darken, blur, the shade
  under the title, and where the title sits. Changes preview live.
- **Picture editing.** Crop (free or a fixed ratio), rotate and mirror gallery pictures, covers and backdrops: **Edit…**
  in the picture viewer, or **Edit image…** in the backdrop settings. Saving replaces the picture everywhere it is used.
- **Drag and drop on a catalog page.** Drop video files from Explorer onto the page, a section or next to a clip to add
  them there; drop one file on a file clip to relink it (undo from the message); drop pictures on the cover or the
  backdrop to use them, anywhere else to add them to the gallery. Drag clips onto a clip to put them before it
  (Manual order) or onto a section header to move them there, and drag a section header onto another to reorder.
- **Keyboard shortcuts.** F1 lists them all. Settings › Keyboard changes them: going to pages (Ctrl+1–9), the catalog
  page (play, shuffle, rename, details, backdrop…), the player window and the player's own keys (play/pause, seek,
  volume, next, screenshot…).
- **Catalog filters** on Home: category, tags, favorites, rating, and how many clips or gallery images a catalog has
  (none, 1–4, 5–9, 10–24, 25–49, 50 or more). Sort by most or fewest items or images too.
- **Tags.** Type a tag and press Enter (or a comma) to add it; × or Backspace takes one off. Tags you used before are
  suggested as you type, most used first, and a tag you type takes the spelling you used before. Catalogs and clips
  both have tags. On a catalog page a clip's tags show under its name, and the row above the clips lists them all:
  click one to show only the clips that have it (pick several to show the clips that have all of them). Select clips ›
  **Tags** adds tags to them all or takes one off, with Undo. Click a catalog's tag to see every catalog that has it.
- **Pin the top of a page.** The pin button next to a catalog's title keeps the top of the page (backdrop, title,
  cover, About and details) in place, down to the cover's bottom, while the clips scroll under it. On the Catalogs,
  Playlists and Read pages it keeps the filters in place. The app remembers your choice.
- **Rename a clip** wherever it is: its menu › **Rename…** or **Edit…**, the player's pencil (F2), or a Play together
  tile (double-click its name). A link clip keeps the name you give it. An empty name goes back to the link's title or
  the file's name.
- **Continue watching** on Home: clips you are partway through. **Clear** empties the strip, and right-click takes one
  clip off; resume positions are kept, and playing a clip again brings it back.
- **Files stay where they are.** A clip is a shortcut to its file. **Delete the file from disk…** (on a clip, a Dump
  file or a Folders file) sends the original to the Recycle Bin and removes every clip that played it.
- **Play together.** 2, 3, 4, 6 or 9 clips at once in one window, laid out to fill it. Only the tile you choose is
  heard (1–9, or its number badge); Space plays or pauses them all, F goes fullscreen. Each tile has its own rating,
  favorite, watched mark, screenshot, rename (the pencil, or double-click the name), its screenshots beside the tiles
  (click one to play that tile from there), **Another clip here…**, next clip and **Open in the player**; the clips
  panel shows the list with a search. Loop on: a clip starts over when it ends; off: the next clip from the list takes its
  tile. Start it from a catalog (**Together**, or the selection bar's **Play together**), the Dump, a tournament
  match or the rankings battle (**Side by side**). Resume points and watched marks stay as they are unless you change
  them there.
- **The player's queue.** When the player has several clips to play (a catalog, a section, a shuffle, a selection),
  the list button in its bar (Ctrl+L) shows them beside the video, like a media player's playlist: the one playing is
  marked, a click plays another, and the search box finds one by title. It stays out of fullscreen, and the app
  remembers if you hide it. While the player plays, Ctrl+click a clip (on a catalog page, in Continue watching, the
  rankings or a tournament; on Web links, the Dump and Folders, its play button) to add it to the queue, or right-click › **Play next** / **Add to the queue** (the
  selection bar's **Play** does both for several); each comes with Undo. Right-click a clip in the queue to move it or
  take it out. **Save as a playlist** keeps the queue, in its order, as a new playlist or adds it to one.
- **Edit while it plays.** The player's bar rates the clip, renames it (F2) and shows its screenshots beside the video
  (Ctrl+J): click one to play from that moment, right-click to make it the cover, save a copy or delete it.
- **Gallery.** Every catalog's images and the pictures not in a catalog yet, in justified rows: shuffle (spread out
  so no catalog fills the screen), newest, oldest, by name or by catalog, a category filter and ten zoom steps (the
  zoom bar, Ctrl + mouse wheel or Ctrl + plus / minus; Ctrl + 0 resets). Click a picture to view it full-window with
  next/previous and a slideshow; drag pictures in from Explorer to add them. Animated GIFs play when you point at them, and in the viewer; a GIF cover or backdrop plays all the while its catalog's (or comic's) page is open, and on its tile when you point at it. The **Pictures / Screenshots** switch
  shows the profile's screenshots in the Gallery too.
- **Pictures are encrypted.** Gallery pictures, covers, backdrops, screenshots and link thumbnails are stored encrypted
  (AES-256), so only BasicMedia can open them: Explorer, photo viewers and Windows search see nothing. **Save a copy…**
  (right-click a picture, or in the viewer) and **Export pictures…** (Settings › Storage: every picture of the profile,
  in folders by catalog) make copies any app can open. The key is kept in `library.db` and in `Data\picture-key.txt`;
  keep them with the library. This keeps pictures out of casual view, like a profile PIN: anyone who can run the app
  with your Data folder can still see them in the app.
- **Comics in the library, and hidden file names** (Settings › Storage).
  - **Move comics into the library…** brings every chapter from your folders into BasicMedia's data folder, each one
    encrypted (AES-256) as a `.cbz`, so only BasicMedia can open it. Each copy is read back and checked before its
    original is removed: to the Recycle Bin, or for good if you tick that. Stopping or a crash loses nothing, and a
    copy of the library is saved first. From then on, chapters from web pages are saved in the library too; chapters
    you add from folders later stay where they are until you move them as well.
  - **Hide file names…** gives every file BasicMedia keeps (pictures, covers, screenshots, chapters, link thumbnails)
    a random name with no ending, in folders named by two letters, so nothing outside BasicMedia tells what a file
    is. New files get such names too. Each file's real name stays in the library.
  - **Export** gets comics back out as ordinary files, properly named: a folder named after the comic with
    *Series - Ch 0012.cbz* files, or folders of pictures. It's in a comic's ⋯ menu, a chapter's menu, the bar of
    picked chapters, a tile's menu on the Read page and the bar of picked comics. **Save a copy…** and **Export
    pictures…** use the real names too.
  - The library's own files (`library.db`, the key, logs and backups) keep their names, and `library.db` itself isn't
    encrypted: the names of catalogs and comics can be read there. Older versions of BasicMedia can't open moved
    comics or hidden names, so don't go back to one after using these.
- **Screenshots.** In the player, the camera button (or S) pauses the clip and shows the frame: drag a box to keep part
  of it (free, or 1:1, 3:2, 2:3, 4:3, 16:9, 9:16) or keep the whole frame, and playback goes on. They are saved on
  catalog clips, from files, streams, YouTube embeds and site pages alike. Right-click a clip › **Screenshots…** to view
  them, make one the clip's cover, play the clip from that moment, save a copy or delete one. The **Screenshots** page
  shows every screenshot of the profile: covers only at first (one per clip), shuffled across catalogs or newest first,
  with zoom and a slideshow, and the clip's rating; click one to play its clip from that moment. A catalog's page has
  its own **Screenshots** strip, apart from its picture gallery, once it has screenshots; both strips zoom
  (Ctrl + mouse wheel over them) and fold away with the arrow by their title (Screenshots starts folded). Point at a
  clip's picture on a catalog page and it runs through the clip's screenshots in time order, like a short preview.
- **Rankings.** ELO battles between your clips: 2, 4, 6 or 8 clips from different catalogs, the least-played first so
  the standings settle. Pick the best and it beats every other clip shown. Filter by rating, watched and cover; click a
  picture to watch the clip first; keys 1–8 pick and Space skips. **In the cards** plays the clips right in their
  cards instead of the player, several at once: click a picture to start it, or **Play them all here**. The clip
  started last is heard (each card's sound button switches), and each card's bar takes a screenshot or opens the
  player at that moment. Right-click a card to rate it, rename it, see its screenshots or add it to the queue.
  **Side by side** plays the clips at once in the Play together window, each tile with its own **Pick** button: pick
  there and the next clips load in the tiles (**Skip these** draws others).
  **Random** is the same screen with clips drawn at random: picks change no score, and they wait in a list to play
  afterwards. **Standings** lists the ranked clips, best
  first. A catalog's menu › **Rank the clips…** battles that catalog's clips alone; catalogs marked "Exclude from
  rankings" stay out of All catalogs.
- **Tournaments.** Bracket tournaments between your clips, a ranking of their own apart from ELO. A random draw of 8 to
  128 clips from all catalogs or chosen ones (filter by category, rating, watched, screenshots, tag and favorites) is
  seeded by rating, then ELO, so the best meet late. **Direct** elimination puts a clip out after one loss; **Double**
  gives every clip a second chance in a losers bracket, whose winner meets the unbeaten clip in the grand final (played
  again if the unbeaten one loses it). Matches come one at a time: click a picture to watch the clip first, rate it or
  open its screenshots, then pick the winner (1 or ←, 2 or →; Space plays another ready match first). **In the cards** plays the two clips
  right in their cards, as on the Rankings page: click a picture to start it, or **Play both here**. **Side by side**
  plays both in the Play together window with a **Wins** button on each tile, and the next match loads there. **Bracket** shows
  every round, and a click on a ready match plays it; at the end come the champion and the final places. **Standings**
  add up every tournament by clip and by catalog, and **History** carries one on or deletes it. A catalog's menu ›
  **Tournament of these clips…** sets one up with that catalog chosen.
- **The Dump.** Where incoming links and files wait until they are filed. Paste anywhere on the page (Ctrl+V) to add
  links; any text with links in it works. Filters: not in a catalog, problems (dead pages, missing files) and
  duplicates (the same address written differently), which merge into one. List or grid. The sidebar badge counts
  what is not filed yet. Files go on the Dump with **Add files** or from Folders (**Move to the Dump**). **Clear Dump** empties it like a
  recycle bin and leaves every catalog as it is: links no catalog uses are deleted, links a catalog uses leave the
  Dump for no shelf (still under Web links › All), and files come off it (they stay on disk, and so do their clips). A
  copy of the library is saved first. **Delete**
  takes links and files out of the library, with the catalog clips that play them; files stay on disk unless you tick
  **Also send the file(s) to the Recycle Bin**.
- **File into… strip.** A panel on the right of the Gallery, the Dump, Web links and Folders: pick where the selection goes.
  Search it (Ctrl+K, arrows, Enter), see recent targets and where the selection already is, create a catalog or
  playlist from the search text, or drag the selection onto a target. Every filing can be undone from its message.
- **Three page styles.** You can override the style per category and per catalog.
  - *General*: a thumbnail grid or list.
  - *Series*: seasons, the next episode, watched marks.
  - *Course*: modules, lessons with checkboxes, course progress.
- **Web links from any site.** Paste one link or many at once: a list, notes, a chat, a page's source. Every link in
  the text is added once. Links sit on three shelves, as in the web app: Inbox (Web 1), Dump and Web 2. Shortcuts move
  the selection: **Ctrl+D** to the Dump, **Ctrl+M** to the other shelf (Inbox ↔ Web 2) and **Ctrl+Shift+D** back from
  the Dump to the Inbox. **Import…** reads the
  links from a text, CSV, HTML or Excel file. On a catalog page, **… › Add a link…** or **Paste a list of links…** puts
  links straight into that catalog (the season shown, on a series), each once. Each link's title, picture and length
  are read from its page. Show them as a list or as tiles in three sizes. Choose how a link plays:
  - the media file directly (MP4, WebM, HLS `.m3u8` streams…), found by yt-dlp or in the page's own details;
  - an embed (rules for YouTube, Vimeo, Dailymotion and Streamable are built in, and you can add your own). YouTube
    embeds resume where you left off, count as watched and go on to the next clip. When YouTube refuses one (an age
    limit, a sign-in wall), the player offers **Open on YouTube**, **Sign in to YouTube** and **Open in the browser**.
    The player has its own browser, so sign in once with **Settings › Playback › Sign in to YouTube…**;
  - the page itself in the built-in browser;
  - your default browser.
  Streams play through a small local server inside the app, so they start at once and seek freely.
- **A cleaner player for web pages.** Ads, trackers, pop-ups and jumps to other sites are blocked in the player, and
  so is any download a page starts that isn't a video, music or a picture. It uses a built-in list of common networks,
  plus your own domains and any filter lists you add (Settings › Playback). On a site's own page, the player fills the
  window with the site's video, controls included, once it plays. The video button in the player's bar switches back
  to the whole page.
- **Save videos.** The player's **Save** button, a web clip's menu › **Save the video** (several at once too), or the
  video's own ⋮ menu › **Download** saves the video on this PC, by default in **Videos\BasicMedia** (Settings › Saving
  videos). A saved link then plays from the PC, even offline. A video that plays straight from its address is saved
  from there, with the headers its site wants; one that plays in a site's own player, or streams in pieces, is saved
  with yt-dlp (with ffmpeg there, the best video up to 1080p and its sound are saved apart and joined). A video, music
  or picture file a site's own page offers is saved too. **Downloads**, in the title bar of the main window and of the
  player, shows each save's progress, speed and time left, with a button to stop it and, once done, one to show it in
  Explorer. Three are saved at a time; the others wait their turn. Closing the player doesn't stop a page's download:
  it finishes out of sight. Quitting asks first while videos are being saved.
- **Folders.** Add folders and scan them, with or without their sub-folders (a folder's menu › **Include
  sub-folders**). Files show as a list with their location (the sub-folder they are in) or as tiles with Windows' own
  thumbnails in three sizes, and sit on shelves as in the web app: **Inbox**, **Video**, **Video 2** and **Dump**
  (**All** shows every file). Moving files to another shelf takes them off the one you are on, and the message can
  undo it. **Ctrl+D** moves the selection to the Dump, **Ctrl+M** to the other shelf (Video ↔ Video 2; Inbox files go
  to Video) and **Ctrl+Shift+D** back from the Dump to the Inbox; on the Dump page Ctrl+Shift+D restores the selection.
  Every shortcut can be changed in Settings › Keyboard. File them into catalogs with the File into… strip (pictures are left out), or show only the files not in
  a catalog yet.
- **Read: comics, chapter by chapter.** The **Read** page holds comics. A comic's chapters are folders of pictures or
  `.cbz`/`.zip` files that stay where they are: **Add comic › From a folder…** on the Read page takes one series'
  folder, or a folder of series (each one becomes a comic), and a comic's **Chapters** button adds more folders or
  files (or drop them on its page). Chapter numbers and titles come from each file's ComicInfo.xml or from the names
  (*Chapter 12.5*, *Ep 3*…), and the cover is made from the first page when the comic has none. Chapters can also be
  moved into the library, encrypted (see *Comics in the library* above).
  - **The Read page** zooms its tiles (the zoom bar, Ctrl + mouse wheel or Ctrl + plus / minus; Ctrl + 0 resets) and
    sorts by last read, name, date added, last chapter added, unread chapters, progress, chapters, new chapters on
    their site, rating or last opened; the arrow next to the order turns it around. It can show only comics with
    unread chapters, those you are reading, those not started or those read to the end. A tile shows how far you've
    read along its bottom and, when you point at it, a button that reads on from where you left off; the header
    counts the chapters shown and the unread ones.
  - **The reader** puts a chapter's pages one under another with no gap or line between them, at any display scale,
    the way webtoons are read. It remembers where you stopped, marks a chapter read at its end, and goes on to the
    next (the button at the end, or going on past it). **Space** goes down a screen and **Shift+Space** up, as in a
    browser (at the end of a chapter, Space goes on to the next). **←/→** previous or next chapter, **Ctrl+wheel** or **Ctrl+=/−** the
    width (**Ctrl+0** fits the window; each comic keeps its own), **A** scrolls by itself (**↑/↓** set the speed; at a
    chapter's end it goes on to the next after a 3-second countdown, unless you scroll up or press A), **B** dims the
    pages a step at a time (the ☀ button also has a warmer tint for the night), **Ctrl+L** the chapter list, **F11** or a
    double-click full screen (the page number shows in a corner), **Esc** back. Coming back to a chapter you left
    halfway says where you are. Settings › Keyboard changes the keys.
  - **Continue reading** on the Read page: each comic's next chapter, or the one you are partway through.
  - **Chapters as lines or tiles.** A comic's page lists its chapters a line each, or as tiles of their first pages
    (small, medium or large); the choice is kept. **The bookmark**: the chapter you read last has a ribbon and says
    where you stopped (*page 8 of 40 · 2 h ago*), and so does the Continue card.
  - **Mark several at once.** **Select** (or Ctrl+click a chapter, Shift+click for a run, Ctrl+A for all) picks
    chapters; the bar then marks them read or unread, opens the first, or takes them off the comic, and Undo puts
    their marks and places back. A chapter's menu also has **Mark read up to here** and **Mark unread from here on**.
    On the Read page, Ctrl+click (Shift+click, Ctrl+A) picks comics to mark every chapter of them read or unread or to
    export them, and a comic's tile menu does it for one.
  - **Chapters from a web page.** **Add comic › From a web page…** on the Read page (or a comic's **Chapters** menu)
    opens a private browser window. Open a series' page there and its chapter links are listed, the new ones ticked
    for a comic you already have. **Get chapters** opens the ticked chapters and loads their pictures: it scrolls
    through each page (or the box the pages scroll in), and loads the pictures the page names in its HTML or its
    scripts without showing them yet (lazy pages, readers that show one page at a time). The pictures of the page's
    reading column are saved as a `.cbz` file (with a ComicInfo.xml) in the comic's folder
    (`Documents\BasicMedia Comics\<name>` unless you choose another), or encrypted in the library once comics have
    been moved there.
    - **Up to four chapters at once** (**At once**: 1 to 4, 4 at first). Each is got in a page of its own, at the
      window's full size so it shows and loads as it would alone; the tabs above the page show one or another, and a
      page that waits for you (a notice to answer) comes to the front with its tab marked. Each page takes the next
      ticked chapter, with a pause between its chapters.
    - **Up to five windows at once**, one comic each: getting chapters for another comic opens another window.
    - Each chapter's row says how many pictures it got, or why it couldn't be saved; `Data\logs\pull.log` keeps the
      details (counts only, no addresses).
    - It stops when you say so. It blocks ads; the **Block ads** switch at the top turns that off for sites that
      hide their pages when ads are blocked (pictures are never blocked).
    - Nothing on the site is worked around. If a notice covers the page (an age question, say), it waits for you to
      answer it. If the site answers with a check (403, 503) or asks to slow down (429), it stops and says so: do
      what the page asks, then press Get chapters again (with fewer at once if it asked to slow down). Pictures a site
      draws on a canvas or shows as backgrounds can't be saved.
  - **Ongoing or completed.** A comic's state is set on its page (the button next to *Comic*) or from its tile's
    menu, and is taken from its series' page when the page says it in words (*Status: Ongoing*, *Status Completed*).
    A change on the site wins; a state set by hand stays until the site's changes. Tiles show the state, and the Read
    page can show only ongoing comics, only completed ones or only those with new chapters.
  - **New chapters, looked for every week.** While BasicMedia is open, the series' page of each ongoing comic is
    looked at for chapters it doesn't have yet: once a week (Settings › Comics: once a day, or only when you ask), one
    page at a time, in a private page out of sight. Only the page's chapter list is read: nothing is downloaded, and
    nothing on the page is pressed or answered. A comic with new chapters shows **N NEW** on its tile and **Get N new
    chapters** on its page, which opens its series' page and gets them. **Check for new** on a comic's page, **Look
    for new chapters now** on its tile, or the ↻ button on the Read page (all ongoing comics) looks right away. A page
    that can't be read so (a check, a sign-in, a notice) is left for you: the comic's page says so, and **Open its
    page** shows it in the window.
- **Import** from a BasicMedia web app export (`basicmedia-export-….zip`).
- **Eleven themes:**
  - Dark: Matrix, Emerald, Forest, Toxic, Midnight, Graphite, Ember and OLED.
  - Light: Daylight, Mint and Paper.
- **Portable.** The library, images and caches live in the `Data` folder next to `BasicMedia.exe`. Copy the folder to
  move everything.
- **Maintenance** (Settings): **Clean up missing files…** finds every clip, Dump file and folder entry whose file is
  gone (moved, renamed or deleted outside BasicMedia) in all profiles, lists them and, once you confirm, takes them
  out of the library. Files on a drive that isn't connected are left alone, and a copy of the library is saved first.
- **Developer tools** (Settings): **Remove all files…** takes every file out of the library (file clips, the Dump's
  files and, if you tick it, the folder list) in all profiles, to connect files again from scratch. Links stay, files on
  disk are not touched, and a copy of the library is saved in `Data\backups` first. **Reset rankings…** wipes every ELO score and/or every tournament in all profiles
  (star ratings stay; a copy of the library is saved first). **Encrypt pictures** encrypts the
  pictures added before encryption existed (each one is checked before it replaces the original).
- **Fullscreen covers the whole screen**, taskbar included, so the player's timeline can always be reached.
- **Updates from GitHub Releases.** Each package is verified with SHA-256, and a failed install rolls back.

## Install

1. Download `BasicMedia-<version>-win-x64.zip` from [Releases](../../releases).
2. Unzip it to a folder you can write to. That means not `Program Files`: the app keeps its data next to itself.
3. Run `BasicMedia.exe`.

Requirements:
- Windows 10 or 11 (x64). No .NET install is needed: the package is self-contained.
- For web playback, the Microsoft Edge WebView2 Runtime. It is part of Windows 11 and of up-to-date Windows 10.

Optional tools go in the `Tools` folder next to the exe:
- `yt-dlp.exe` finds direct streams for web links, and saves videos that play in a site's own player.
  **Settings › Playback › Get yt-dlp** downloads the latest release from the yt-dlp GitHub page and checks its
  SHA-256. Sites change often, so update it from time to time.
- `ffmpeg.exe` lets yt-dlp join a video and its sound when a site keeps them apart. It and `ffprobe.exe` will also be
  used by the coming media tools.

## Updating

To update, open **Settings › Updates**, check, then click **Download and install**. The app then:
1. downloads the release package and checks its SHA-256;
2. restarts into the new version, which copies itself over the app folder;
3. opens again.

The `Data` and `Tools` folders are never touched. The replaced files are kept in `Data\cache\update` until the next update. If installing fails, they are restored automatically. Every step is logged in `Data\logs\update.log`.

To update from the command line, run `BasicMedia.exe --update`.

Antivirus programs sometimes hold a new, unsigned version for up to a minute before it starts. The app stays open and
says so while that happens.

## Build from source

Requirements: Windows and the .NET 9 SDK.

```powershell
dotnet build BasicMediaDesktop.sln
src\BasicMedia.Desktop\bin\Debug\net9.0-windows10.0.17763.0\BasicMedia.exe --data "$env:TEMP\bm-demo" --seed-demo
```

`--seed-demo` fills an empty library with made-up profiles, catalogs and images. Debug builds never install updates.

To build the portable package (`dist\BasicMedia-<version>-win-x64\`, plus the `.zip` and `.zip.sha256` release assets):

```powershell
.\publish.ps1                  # version from Directory.Build.props
.\publish.ps1 -Version 0.2.0
```

### Command-line options

| Option | What it does |
| --- | --- |
| `--data <dir>` | Use another data folder. The `BASICMEDIA_DATA` environment variable does the same. |
| `--theme <id>` | Start with a theme, such as `matrix` or `daylight`. |
| `--seed-demo` | Fill an empty library with demo content. |
| `--update` | Install the newest release without asking, then restart. |
| `--offline` | Skip the update check at startup. |
| `--dev-shot <dir>` | Render pages to PNG files and exit. Combine with `--shots`, `--themes`, `--size 1440x900` and `--placeholders` (draws every image as a placeholder). The pages are `profiles,home,catalog-general,catalog-series,catalog-course,gallery,screenshots,rankings,tournaments,web,dump,folders,import,settings` (the default), and scripted ones: `gallery-viewer`, `gallery-selected`, `gallery-filed`, `dump-selected`, `dump-grid`, `dump-dups`, `dump-filed`, `dump-undo`, `web-strip`, `settings-dev`, `settings-remove`, `settings-seal`, `home-cleared`, `catalog-end`, `screenshots-all` (every screenshot, newest first), `clip-shots` (a clip's screenshots panel), `rankings-8` (an 8-clip battle), `rankings-standings` (six picks, then the standings), `rankings-random` (three random picks; the log shows the scores did not change), `catalog-rank` (one catalog's battle), `tournament-match` (a 16-clip double elimination, 3 matches in), `tournament-bracket` (13 matches in, the bracket), `tournament-direct` (an 8-clip direct elimination, finished, its bracket), `tournament-results` (played to the end), `tournament-standings`, `tournament-history`, `catalog-tournament` (set up from a catalog's menu), and `signin` (the YouTube sign-in window, after `--wait` seconds). The `-filed` and `-undo` shots file things into catalogs, `home-cleared` clears Continue watching, `rankings-standings` changes ELO scores and the `tournament-` shots add tournaments, in the library given by `--data`. |
| `--play <link or file>` | With `--dev-shot <dir> --shots player`: play it in the real player (off screen and muted), wait `--wait <seconds>` (default 8), then save the window and log how it played. `player-crop` adds it to the first catalog, takes a screenshot after the wait, selects a box, saves the window and then the box (in the library given by `--data`); `player-from` adds it the same way and plays it from second 6. |

`tools/BasicMedia.Cli` builds `bmcli.exe`, a console tool for a library. Its commands are `stats`, `check`,
`preview <export>`, `import <export>`, `pictures [--seal] [--export <dir>]` (encrypted and plain counts, encrypt the
plain ones, plain copies of every picture) and `sql "<query>"`; add `--data <dir>` to pick the library.

## Releasing

1. Set `<Version>` in `Directory.Build.props` (SemVer, for example `0.2.0`) and commit.
2. Tag the commit and push the tag: `git tag v0.2.0` then `git push origin v0.2.0`.
3. The **Release** workflow (`.github/workflows/release.yml`) builds the self-contained package. It then publishes a
   GitHub release with `BasicMedia-<version>-win-x64.zip` and its `.sha256`. Tags with a hyphen, such as
   `v0.3.0-beta.1`, become pre-releases, which only users who opt in are offered.

To release by hand instead, run `.\publish.ps1 -Version 0.2.0` and attach the zip and `.sha256` from `dist\` to a
release tagged `v0.2.0`. The updater looks for an asset whose name ends in `-win-x64.zip`.

## Project layout

| Path | Contents |
| --- | --- |
| `src/BasicMedia.Core` | The library: SQLite and Dapper, schema migrations, repositories, import, the library scanner, playback rules, the local stream server, link and page readers, the block list and the updaters. No UI. |
| `src/BasicMedia.Desktop` | The WPF app: views, view models, themes, the player (WebView2) and the update installer mode. |
| `tools/BasicMedia.Cli` | `bmcli`, the console tool. |
| `publish.ps1` | Builds the portable package and the release zip. |
