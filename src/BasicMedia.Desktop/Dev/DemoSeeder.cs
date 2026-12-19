using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;

namespace BasicMedia.Desktop.Dev;

/// <summary>
/// <c>--seed-demo</c>: fills an empty library with invented profiles (general, series, course) so every page can be
/// looked at and screenshotted without anyone's real data. Pictures are drawn here; media files are empty stand-ins.
/// </summary>
public static class DemoSeeder
{
    public static void Seed(Library lib)
    {
        if (lib.Settings.Get("demo.seeded") == "1" || lib.Profiles.All().Count > 0) return;
        var s = new Session(lib);
        s.FilmClub();
        s.Series();
        s.Tutorials();
        lib.Settings.Set("demo.seeded", "1");
    }

    private sealed class Session(Library lib)
    {
        private readonly string _media = Path.Combine(lib.Paths.DataDir, "demo-media");
        private readonly string _src = Path.Combine(lib.Paths.CacheDir, "demo-src");
        private int _seed = 7;

        // ---------------- general: a film club ----------------
        public void FilmClub()
        {
            var pid = lib.Profiles.Create("Film Club", PageStyles.General, "", "#22C55E", "Feature films, shorts and documentaries.");
            var scifi = Category(pid, "Sci-fi", "#22C55E", [("year", "Year", "number"), ("director", "Director", "text"), ("country", "Country", "text")]);
            var drama = Category(pid, "Drama", "#F59E0B", [("year", "Year", "number"), ("director", "Director", "text")]);
            var docs = Category(pid, "Documentary", "#3B82F6", [("year", "Year", "number"), ("topic", "Topic", "text")]);

            var neon = Catalog(pid, "Neon Horizons", scifi, rating: 5, favorite: true, tags: ["retro", "space", "synth"],
                description: "A loose collection of retro-futurist features and the shorts that inspired them. Late-night viewing: long takes, neon skylines and slow synth scores.",
                fields: new() { ["year"] = "1986–1994", ["director"] = "Various", ["country"] = "Worldwide" }, backdrop: true, gallery: 5);
            Clips(neon, "Main features", "The long ones.", ["Neon Horizons", "City of Glass", "The Last Broadcast", "Orbital", "Cold Signal"], watched: 2, progressOn: 2);
            Clips(neon, "Shorts", "Under twenty minutes.", ["Night Drive", "Static", "Afterglow", "Paper Moon"], watched: 1);
            Journal(neon, "Rewatched the opening of City of Glass; the score holds up better than the effects.");
            Journal(neon, "Idea: add the director's early shorts as a separate section.");
            Spotlight(neon, 3);

            var rivers = Catalog(pid, "Quiet Rivers", drama, rating: 4, tags: ["slow", "family"], description: "Small stories about families, rivers and leaving home.",
                fields: new() { ["year"] = "2009", ["director"] = "M. Aldridge" }, gallery: 2);
            Clips(rivers, null, null, ["Quiet Rivers", "The Ferry", "Low Water", "Homecoming", "Late Summer", "Two Bridges"], watched: 3);

            var deep = Catalog(pid, "Deep Field", docs, rating: 5, favorite: true, tags: ["space", "science"], description: "Telescopes, patience and very old light.",
                fields: new() { ["year"] = "2021", ["topic"] = "Astronomy" }, backdrop: true);
            Clips(deep, null, null, ["Deep Field", "First Light", "The Mirror Lab", "Dark Sky Places", "Counting Galaxies"], watched: 1, progressOn: 1);
            Screenshots(neon, 6);
            Screenshots(rivers, 4);
            Screenshots(deep, 3);

            foreach (var (name, cat, r, fav) in new[]
                     {
                         ("Signal Lost", scifi, 3, false), ("Paper Lanterns", drama, 4, false), ("Tidal", docs, 3, false), ("Glass City", scifi, 4, true),
                         ("Winter Harbor", drama, 0, false), ("Salt and Stone", docs, 4, false), ("Afterimage", scifi, 2, false), ("The Long Table", drama, 5, false),
                     })
            {
                var id = Catalog(pid, name, cat, rating: r, favorite: fav, tags: [], description: null, cover: name.Length % 3 != 0);
                Clips(id, null, null, Enumerable.Range(1, 2 + name.Length % 5).Select(i => $"{name} · part {i}").ToArray(), watched: name.Length % 3);
            }

            var playlist = lib.Catalogs.Create(pid, "Friday picks", "playlist");
            Clips(playlist, null, null, ["Opening credits", "Night Drive", "Low Water", "First Light"], watched: 0, cover: true);

            foreach (var (url, title) in new[]
                     {
                         ("https://example.com/watch/aurora-timelapse", "Aurora timelapse, 4K"), ("https://example.com/watch/making-of-neon", "Making of: the neon city set"),
                         ("https://example.org/talks/film-scores", "A talk on synth film scores"), ("https://example.net/clips/harbor-fog", "Harbor fog at dawn"),
                     })
                lib.Web.Add(pid, url, title);

            Dump(pid, neon, rivers, deep);

            Directory.CreateDirectory(Path.Combine(_media, "Film Club"));
            lib.Folders.AddFolder(pid, _media, "Demo media");
            foreach (var f in lib.Folders.Folders(pid)) new LibraryScanner(lib).Scan(f);
            lib.Settings.Set("ui.lastProfile", pid.ToString(CultureInfo.InvariantCulture));
        }

        // ---------------- series ----------------
        public void Series()
        {
            var pid = lib.Profiles.Create("Series", PageStyles.Series, "", "#3B82F6", "Shows by season, with what to watch next.");
            var sf = Category(pid, "Science fiction", "#3B82F6", [("network", "Network", "text"), ("years", "Years", "text")]);
            var comedy = Category(pid, "Comedy", "#F43F5E", [("network", "Network", "text")]);

            var orbit = Catalog(pid, "Orbit Station", sf, rating: 5, favorite: true, tags: ["space", "ensemble"],
                description: "A crew of six keeps an ageing station running while the supply ships stop coming.",
                fields: new() { ["network"] = "Northlight", ["years"] = "2019–2023" }, backdrop: true, gallery: 3);
            Season(orbit, 1, ["Pilot", "Dock Seven", "Pressure", "The Long Night", "Fuel", "Signal"], watched: 6);
            Season(orbit, 2, ["Drift", "Spare Parts", "Visitors", "Quarantine", "The Vote", "Red Light", "Breach"], watched: 3, progress: true);
            Season(orbit, 3, ["Homeward", "Static", "The Last Ship", "Open Doors", "Landfall"], watched: 0);

            var night = Catalog(pid, "Night Shift", comedy, rating: 4, tags: ["workplace"], description: "A hotel front desk between midnight and six.",
                fields: new() { ["network"] = "Channel 9" }, backdrop: true);
            Season(night, 1, ["Check-in", "Room Service", "The Wedding", "Fire Drill", "Lost and Found"], watched: 5);
            Season(night, 2, ["New Manager", "Blackout", "The Critic", "Overbooked"], watched: 1);

            var shop = Catalog(pid, "The Workshop", comedy, rating: 3, tags: ["family"], description: null);
            Season(shop, 1, ["Grand Opening", "Measure Twice", "Sawdust", "The Order"], watched: 0);
        }

        // ---------------- course ----------------
        public void Tutorials()
        {
            var pid = lib.Profiles.Create("Tutorials", PageStyles.Course, "", "#F59E0B", "Courses split into modules and lessons.");
            var prog = Category(pid, "Programming", "#F59E0B", [("level", "Level", "text"), ("teacher", "Teacher", "text"), ("link", "Course page", "url")]);
            var design = Category(pid, "Design", "#8B5CF6", [("level", "Level", "text"), ("tool", "Tool", "text")]);

            var cs = Catalog(pid, "C# from Zero", prog, rating: 5, favorite: true, tags: ["dotnet", "beginner"],
                description: "From the first console app to async code and a small desktop project.",
                fields: new() { ["level"] = "Beginner", ["teacher"] = "A. Rivera", ["link"] = "https://example.com/courses/csharp" }, backdrop: true, gallery: 2);
            Module(cs, 1, "Getting started", ["Installing the SDK", "Your first program", "How a project is laid out"], done: 3);
            Module(cs, 2, "Types and variables", ["Numbers and text", "Booleans and conditions", "Converting values", "Exercise: a tip calculator"], done: 4);
            Module(cs, 3, "Control flow", ["if and switch", "Loops", "Methods", "Exercise: guess the number"], done: 1, progress: true);
            Module(cs, 4, "Collections", ["Arrays", "Lists and dictionaries", "LINQ basics"], done: 0);
            Module(cs, 5, "Async", ["Tasks", "async and await", "Cancelling work", "Project: a downloader"], done: 0);

            var color = Catalog(pid, "Color Theory Basics", design, rating: 4, tags: ["color"], description: "Hue, value and contrast, with small exercises.",
                fields: new() { ["level"] = "Beginner", ["tool"] = "Any" });
            Module(color, 1, "Seeing color", ["Hue, saturation, value", "Warm and cool"], done: 2);
            Module(color, 2, "Building palettes", ["Analogous", "Complementary", "Accent colors"], done: 0);

            var blender = Catalog(pid, "3D in a Weekend", design, rating: 0, tags: ["3d"], description: null);
            Module(blender, 1, "Day one", ["The interface", "Modeling a mug", "Materials"], done: 0);
            Module(blender, 2, "Day two", ["Lights", "Camera", "Rendering"], done: 0);
        }

        /// <summary>
        /// The Dump and the Gallery's loose pictures: links waiting to be filed (two already are, one page is gone, one
        /// address is there twice), files on the Dump (one is missing on purpose) and pictures not in a catalog.
        /// </summary>
        private void Dump(long pid, long neon, long rivers, long deep)
        {
            var links = new (string Url, string? Title, string Status, double Duration)[]
            {
                ("https://example.com/watch/lighthouse-keepers", "The lighthouse keepers", "ready", 1460),
                ("https://example.com/watch/night-ferry", "Night ferry crossing", "ready", 812),
                ("https://example.org/talks/building-miniatures", "Building miniatures for film", "ready", 2290),
                ("https://example.net/clips/rain-on-glass", "Rain on glass, one hour", "ready", 3600),
                ("https://example.com/watch/old-observatory", "Inside an old observatory", "ready", 1745),
                ("https://example.org/shorts/paper-boats", "Paper boats (short film)", "ready", 640),
                ("https://example.com/watch/removed-video", null, "error", 0),
                ("https://example.net/clips/harbor-lights", "Harbor lights", "ready", 420),
                ("http://www.example.net/clips/harbor-lights/", "Harbor lights", "ready", 420),
                ("https://example.com/watch/dunes-at-dusk", "Dunes at dusk, a timelapse", "ready", 980),
                ("https://example.org/shorts/kite-festival", "Kite festival", "ready", 515),
                ("https://example.com/watch/tram-line-nine", "Tram line nine, end to end", "ready", 2710),
            };
            var (ids, _) = lib.Web.AddMany(pid, links.Select(l => l.Url), Shelves.Dump);
            for (var i = 0; i < ids.Count; i++)
            {
                if (lib.Web.Get(ids[i]) is not { } w) continue;
                (w.Title, w.Status, w.Duration) = (links[i].Title, links[i].Status, links[i].Duration);
                w.Error = w.Status == "error" ? "The page is gone (404)" : null;
                w.LastCheck = Db.Now(); // read already: no network while screenshotting
                if (i % 4 != 3 && w.Status != "error") w.Thumbnail = Picture($"demo/web-{w.Id}.jpg", 480, 270, Next());
                lib.Web.Update(w);
            }
            lib.Clips.AssignWebItems(neon, [ids[1], ids[4], ids[6]]); // the gone page too: dead links show amber
            lib.Clips.AssignWebItems(deep, [ids[4], ids[9]]);

            var (spare, _) = lib.Web.AddMany(pid, ["https://example.org/talks/sound-design", "https://example.net/clips/city-at-night"], Shelves.Web2);
            foreach (var (id, title) in spare.Zip(new[] { "Sound design for small films", "City at night" }))
                if (lib.Web.Get(id) is { } w)
                {
                    (w.Title, w.Status, w.Duration, w.LastCheck) = (title, "ready", 1320, Db.Now());
                    lib.Web.Update(w);
                }

            var dir = Path.Combine(_media, "Dump");
            Directory.CreateDirectory(dir);
            var files = new[] { "Street parade.mp4", "Interview, raw.mp4", "Field recording.mp3" }.Select(n => Path.Combine(dir, n)).ToList();
            foreach (var f in files) if (!File.Exists(f)) File.WriteAllBytes(f, []);
            lib.Dump.Mark(pid, files.Append(Path.Combine(dir, "Moved away.mp4")));
            lib.Clips.AssignFiles(rivers, [Path.GetFullPath(files[0])]);

            Directory.CreateDirectory(_src);
            var loose = new (int W, int H)[] { (1600, 900), (800, 1200), (1000, 1000), (2400, 800), (900, 1350), (1280, 720), (1200, 1500) }
                .Select((s, i) =>
                {
                    var f = Path.Combine(_src, $"loose-{i + 1}.jpg");
                    File.WriteAllBytes(f, Draw(s.W, s.H, Next())); // a plain "picked" file: the gallery seals its copy
                    return f;
                }).ToList();
            lib.Catalogs.AddUnassignedImages(pid, loose);
        }

        // ---------------- helpers ----------------
        private long Category(long pid, string name, string color, (string Key, string Label, string Type)[] fields)
        {
            var json = JsonSerializer.Serialize(fields.Select(f => new FieldDef { Key = f.Key, Label = f.Label, Type = f.Type }).ToList());
            var id = lib.Categories.Ensure(pid, name, json);
            if (lib.Categories.Get(id) is { } g) { g.Color = color; lib.Categories.Update(g); }
            return id;
        }

        private long Catalog(long pid, string name, long category, int rating, bool favorite = false, string[]? tags = null, string? description = null,
            Dictionary<string, string>? fields = null, bool backdrop = false, int gallery = 0, bool cover = true)
        {
            var id = lib.Catalogs.Create(pid, name, "catalog", category);
            if (description is not null) lib.Catalogs.Set(id, "description", description);
            if (rating > 0) lib.Catalogs.Set(id, "rating", rating);
            if (favorite) lib.Catalogs.Set(id, "favorite", true);
            if (fields is not null) lib.Catalogs.Set(id, "fields", JsonSerializer.Serialize(fields));
            if (tags is { Length: > 0 }) lib.Catalogs.SetTags(id, tags);
            if (cover) lib.Catalogs.Set(id, "cover_path", Picture($"demo/cover-{id}.jpg", 600, 900, Next()));
            if (backdrop)
            {
                lib.Catalogs.Set(id, "backdrop_path", Picture($"demo/backdrop-{id}.jpg", 1800, 640, Next()));
                lib.Catalogs.Set(id, "backdrop_opts", JsonSerializer.Serialize(new BackdropOptions { Height = "lg", PosY = 45, Overlay = 35 }));
            }
            if (gallery > 0)
            {
                Directory.CreateDirectory(_src);
                var files = Enumerable.Range(1, gallery).Select(i =>
                {
                    var f = Path.Combine(_src, $"still-{id}-{i}.jpg");
                    File.WriteAllBytes(f, Draw(i % 2 == 0 ? 900 : 1280, i % 2 == 0 ? 1200 : 720, Next()));
                    return f;
                }).ToList();
                lib.Catalogs.AddImages(id, files);
            }
            return id;
        }

        private List<Clip> Clips(long catalogId, string? section, string? sectionNote, string[] titles, int watched, int progressOn = -1, bool cover = true)
        {
            long? sid = null;
            if (section is not null)
            {
                sid = lib.Catalogs.AddSection(catalogId, section);
                if (sectionNote is not null) lib.Catalogs.UpdateSection(sid.Value, section, sectionNote);
            }
            var dir = Path.Combine(_media, $"cat{catalogId}");
            Directory.CreateDirectory(dir);
            var files = titles.Select((t, i) => Path.Combine(dir, $"{i + 1:00} {Safe(t)}.mp4")).ToList();
            foreach (var f in files) if (!File.Exists(f)) File.WriteAllBytes(f, []);
            lib.Clips.AddFiles(catalogId, files, sid);
            var all = lib.Clips.ForCatalog(catalogId);
            var added = files.Select(f => all.First(c => string.Equals(c.Path, Path.GetFullPath(f), StringComparison.OrdinalIgnoreCase))).ToList();
            for (var i = 0; i < added.Count; i++)
            {
                var c = added[i];
                var rnd = new Random(_seed + i);
                lib.Clips.Patch(c.Id, new ClipPatch
                {
                    Title = titles[i],
                    Duration = 300 + rnd.Next(5400),
                    Watched = i < watched,
                    Progress = i == progressOn ? 0.35 + rnd.NextDouble() * 0.4 : null,
                    Rating = i < watched ? 3 + rnd.Next(3) : 0,
                    Favorite = i == 0 && watched > 0,
                    Tags = DemoTags(catalogId, i),
                });
                if (cover) lib.Clips.SetCover(c.Id, Picture($"demo/clip-{c.Id}.jpg", 480, 270, Next()), isShot: false);
            }
            return added;
        }

        private static readonly string[] TagPool = ["night", "music", "rewatch", "slow burn", "funny", "rain", "best scene"];

        /// <summary>Clip tags (every fourth clip has none): one or two from a small pool, the same for the same clip.</summary>
        private static List<string> DemoTags(long catalogId, int i)
        {
            if (i % 4 == 3) return [];
            var first = TagPool[(int)((catalogId * 3 + i * 2) % TagPool.Length)];
            var second = TagPool[(int)((catalogId + i * 5 + 1) % TagPool.Length)];
            return i % 3 == 0 && second != first ? [first, second] : [first];
        }

        private void Season(long catalogId, int n, string[] episodes, int watched, bool progress = false)
        {
            var clips = Clips(catalogId, $"Season {n}", n == 1 ? "Where it starts." : null, episodes, watched, progress ? watched : -1);
            var rnd = new Random(n * 31 + (int)catalogId);
            foreach (var c in clips.Where((_, i) => i % 2 == 0))
                lib.Clips.Patch(c.Id, new ClipPatch { Note = Notes[rnd.Next(Notes.Length)] });
        }

        private void Module(long catalogId, int n, string name, string[] lessons, int done, bool progress = false)
        {
            var clips = Clips(catalogId, name, n == 1 ? "Set up everything you need." : null, lessons, done, progress ? done : -1, cover: n <= 2);
            foreach (var c in clips) lib.Clips.Patch(c.Id, new ClipPatch { Duration = 240 + (c.Id * 97 % 900) });
        }

        private void Journal(long catalogId, string text) => lib.Catalogs.AddJournal(catalogId, text);

        /// <summary>One to three screenshots on each of the first <paramref name="clips"/> clips; every other clip uses its first one as the cover.</summary>
        private void Screenshots(long catalogId, int clips)
        {
            var list = lib.Clips.ForCatalog(catalogId).Take(clips).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var c = list[i];
                var n = 1 + Next() % 3;
                var length = c.Duration > 0 ? c.Duration : 1800;
                string? first = null;
                for (var k = 0; k < n; k++)
                {
                    var t = Math.Round(length * (k + 1) / (n + 1.0) + Next() % 30, 1);
                    var path = lib.Clips.AddScreenshot(c.Id, Draw(640, 360, Next()), t).Path;
                    first ??= path;
                }
                if (i % 2 == 0 && first is not null) lib.Clips.SetCover(c.Id, first, isShot: true);
            }
        }

        private void Spotlight(long catalogId, int index)
        {
            var clips = lib.Clips.ForCatalog(catalogId);
            if (index < clips.Count) lib.Catalogs.Set(catalogId, "spotlight_item_id", clips.OrderBy(c => c.Position).ElementAt(index).Id);
        }

        private int Next() => _seed = unchecked(_seed * 1103515245 + 12345) & 0x7FFFFFFF;

        private static string Safe(string s) => string.Concat(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));

        private static readonly string[] Notes =
        [
            "The crew argues about whether to answer an unknown signal.",
            "A supply run goes wrong and someone has to stay behind.",
            "Quiet episode; sets up the rest of the season.",
            "Flashbacks to the first year on the station.",
            "Two characters are stuck in an airlock for most of the hour.",
        ];

        /// <summary>Draw an image into the asset store; returns its relative path.</summary>
        private string Picture(string rel, int w, int h, int seed)
        {
            var abs = lib.Paths.AssetAbs(rel)!;
            Directory.CreateDirectory(Path.GetDirectoryName(abs)!);
            lib.Vault.WriteAllBytes(abs, Draw(w, h, seed));
            return rel;
        }

        /// <summary>An abstract landscape (JPEG bytes): gradient sky, a sun, stars and layered hills.</summary>
        private static byte[] Draw(int w, int h, int seed)
        {
            var rnd = new Random(seed);
            var hue = rnd.NextDouble() * 360;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen())
            {
                var sky = new LinearGradientBrush(Hsl(hue, 0.55, 0.16), Hsl((hue + 35) % 360, 0.65, 0.46), new Point(0, 0), new Point(0, 1));
                dc.DrawRectangle(sky, null, new Rect(0, 0, w, h));
                for (var i = 0; i < 60; i++)
                {
                    var r = rnd.NextDouble() * 1.6 + 0.4;
                    dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)rnd.Next(60, 200), 255, 255, 255)), null,
                        new Point(rnd.NextDouble() * w, rnd.NextDouble() * h * 0.55), r * w / 600, r * w / 600);
                }
                var sun = new Point(w * (0.2 + rnd.NextDouble() * 0.6), h * (0.35 + rnd.NextDouble() * 0.2));
                var sr = Math.Min(w, h) * (0.12 + rnd.NextDouble() * 0.1);
                var glow = new RadialGradientBrush(Color.FromArgb(120, 255, 230, 180), Color.FromArgb(0, 255, 200, 150));
                dc.DrawEllipse(glow, null, sun, sr * 2.6, sr * 2.6);
                dc.DrawEllipse(new SolidColorBrush(Hsl((hue + 180) % 360, 0.85, 0.78)), null, sun, sr, sr);
                for (var layer = 0; layer < 4; layer++)
                {
                    var baseY = h * (0.55 + layer * 0.12);
                    var geo = new StreamGeometry();
                    using (var g = geo.Open())
                    {
                        g.BeginFigure(new Point(0, h), true, true);
                        var steps = 8 + layer * 3;
                        for (var i = 0; i <= steps; i++)
                            g.LineTo(new Point(w * i / (double)steps, baseY - rnd.NextDouble() * h * (0.16 - layer * 0.025)), true, true);
                        g.LineTo(new Point(w, h), true, true);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(new SolidColorBrush(Hsl((hue + 200 + layer * 8) % 360, 0.35, 0.22 - layer * 0.045)), null, geo);
                }
            }
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var enc = new JpegBitmapEncoder { QualityLevel = 86 };
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            return ms.ToArray();
        }

        private static Color Hsl(double h, double s, double l)
        {
            l = Math.Clamp(l, 0, 1);
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs(h / 60 % 2 - 1)), m = l - c / 2;
            var (r, g, b) = h switch { < 60 => (c, x, 0d), < 120 => (x, c, 0d), < 180 => (0d, c, x), < 240 => (0d, x, c), < 300 => (x, 0d, c), _ => (c, 0d, x) };
            return Color.FromRgb((byte)((r + m) * 255), (byte)((g + m) * 255), (byte)((b + m) * 255));
        }
    }
}
