using System.Text.Json;
using System.Text.Json.Serialization;

namespace BasicMedia.Core.Models;

/// <summary>How a catalog page is laid out. Stored as text so new styles can be added freely.</summary>
public static class PageStyles
{
    public const string General = "general";   // the Docker app's catalog page: hero, gallery, sections of clip tiles
    public const string Series = "series";     // seasons (sections) → numbered episodes, "next up"
    public const string Course = "course";     // modules (sections) → lessons checklist, progress

    public static readonly (string Id, string Label, string Hint)[] All =
    [
        (General, "General", "Hero backdrop, gallery, clip tiles grouped by section"),
        (Series, "Series", "Seasons and numbered episodes with a Continue button"),
        (Course, "Course", "Modules and a lesson checklist with progress"),
    ];

    public static string Label(string? id) => All.FirstOrDefault(s => s.Id == id).Label ?? "General";
    public static string Normalize(string? id) => All.Any(s => s.Id == id) ? id! : General;
}

public sealed class Profile
{
    public long Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string Icon { get; set; } = "";
    public string Color { get; set; } = "#22C55E";
    public string PageStyle { get; set; } = PageStyles.General;
    public string? Theme { get; set; }
    public string? PinHash { get; set; }
    public string? CoverPath { get; set; }
    public int Position { get; set; }
    public string Prefs { get; set; } = "{}";
    public string? CreatedAt { get; set; }
    public string? LastOpenedAt { get; set; }
    // computed by queries
    public int CatalogCount { get; set; }
    public bool IsLocked => !string.IsNullOrEmpty(PinHash);
}

public sealed class FieldDef
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("label")] public string Label { get; set; } = "";
    /// <summary>text | longtext | number | date | birthdate (shows the age) | country | url | choice</summary>
    [JsonPropertyName("type")] public string Type { get; set; } = "text";
    /// <summary>The choices of a "choice" field.</summary>
    [JsonPropertyName("options")] public List<string>? Options { get; set; }
    /// <summary>A block: a heading with the text under it, across the About card (long text such as a biography).
    /// Otherwise the piece is a short fact, shown with the others in the About card's grid.</summary>
    [JsonPropertyName("wide")] public bool Wide { get; set; }
    /// <summary>Hide the row on the catalog page while it has no value.</summary>
    [JsonPropertyName("hideEmpty")] public bool HideEmpty { get; set; } = true;
    [JsonPropertyName("placeholder")] public string? Placeholder { get; set; }

    public static readonly (string Id, string Label)[] Types =
    [
        ("text", "Text"), ("longtext", "Long text"), ("number", "Number"), ("date", "Date"), ("birthdate", "Birth date (age)"),
        ("country", "Country"), ("url", "Link"), ("choice", "Choice"),
    ];

    /// <summary>Shown in the About card's blocks (a heading and text) rather than its grid of facts.</summary>
    [JsonIgnore] public bool IsBlock => Wide || Type == "longtext";
}

/// <summary>A named list of About pieces ("Person": Born, Country, Height, Biography…), a "field set". See schema v4.</summary>
public sealed class FieldSet
{
    public long Id { get; set; }
    public long ProfileId { get; set; }
    public string Name { get; set; } = "";
    public string Fields { get; set; } = "[]";
    public bool IsDefault { get; set; }
    public int Position { get; set; }
    public int CatalogCount { get; set; }

    public List<FieldDef> FieldDefs => Json.Read<List<FieldDef>>(Fields) ?? [];
}

public sealed class Category
{
    public long Id { get; set; }
    public long ProfileId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? Color { get; set; }
    public string? Icon { get; set; }
    public string? PageStyle { get; set; }
    public string Fields { get; set; } = "[]";
    public int Position { get; set; }
    public int CatalogCount { get; set; }

    public List<FieldDef> FieldDefs => Json.Read<List<FieldDef>>(Fields) ?? [];
}

public sealed class BackdropOptions
{
    [JsonPropertyName("height")] public string Height { get; set; } = "md"; // sm | md | lg | xl
    [JsonPropertyName("posY")] public double PosY { get; set; } = 50;         // 0..100 vertical crop
    [JsonPropertyName("overlay")] public double Overlay { get; set; } = 40;   // 0..100 darkness
    [JsonPropertyName("blur")] public double Blur { get; set; }               // px
    [JsonPropertyName("showTitle")] public bool ShowTitle { get; set; } = true;
    /// <summary>A height in px when <see cref="Height"/> is "custom".</summary>
    [JsonPropertyName("customHeight")] public double CustomHeight { get; set; } = 220;
    [JsonPropertyName("posX")] public double PosX { get; set; } = 50;          // 0..100 horizontal crop
    [JsonPropertyName("zoom")] public double Zoom { get; set; } = 100;         // percent, 100 = just fills / fits
    /// <summary>fill (crop to the banner) | fit (the whole image, with <see cref="FitBack"/> around it)</summary>
    [JsonPropertyName("fit")] public string Fit { get; set; } = "fill";
    /// <summary>What shows around a fitted image: blur (a blurred copy of it) | color (<see cref="BackColor"/>)</summary>
    [JsonPropertyName("fitBack")] public string FitBack { get; set; } = "blur";
    [JsonPropertyName("backColor")] public string BackColor { get; set; } = "#000000";
    [JsonPropertyName("mirror")] public bool Mirror { get; set; }
    [JsonPropertyName("gradient")] public double Gradient { get; set; } = 65;  // 0..100 bottom shade under the title
    /// <summary>left | center | right</summary>
    [JsonPropertyName("titleAlign")] public string TitleAlign { get; set; } = "left";
    /// <summary>bottom | center | top</summary>
    [JsonPropertyName("titleV")] public string TitleV { get; set; } = "bottom";

    public double HeightPx => Height switch { "sm" => 112, "lg" => 240, "xl" => 320, "xxl" => 440, "custom" => Math.Clamp(CustomHeight, 60, 900), _ => 168 };

    public BackdropOptions Clone() => (BackdropOptions)MemberwiseClone();
}

/// <summary>A catalog as listed on the profile home (one tile).</summary>
public sealed class CatalogCard
{
    public long Id { get; set; }
    public long ProfileId { get; set; }
    public long? CategoryId { get; set; }
    public string? CategoryName { get; set; }
    public string Kind { get; set; } = "catalog";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    public string? BackdropPath { get; set; }
    public int Rating { get; set; }
    public bool Favorite { get; set; }
    public bool ExcludeFromRankings { get; set; }
    public string? PageStyle { get; set; }
    public int OpenCount { get; set; }
    public string? LastOpenedAt { get; set; }
    public string? CreatedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public int ItemCount { get; set; }
    public int WatchedCount { get; set; }
    /// <summary>Pictures in the catalog's gallery.</summary>
    public int ImageCount { get; set; }
    /// <summary>Up to 12 gallery image paths (for the collage when there is no cover).</summary>
    public List<string> Thumbs { get; set; } = [];
    public List<string> Tags { get; set; } = [];
    /// <summary>A comic's state: <see cref="ComicStates"/> (null: not known).</summary>
    public string? ComicStatus { get; set; }
    /// <summary>A comic's chapters on its series page that it doesn't have, at the last look.</summary>
    public int NewChapters { get; set; }
    /// <summary>A comic with a series page (one that can be looked at for new chapters).</summary>
    public bool HasSource { get; set; }
    /// <summary>A comic: when a chapter was last read (null: never).</summary>
    public string? LastReadAt { get; set; }
    /// <summary>A comic: when its newest chapter was added.</summary>
    public string? LastChapterAt { get; set; }
    /// <summary>A comic: chapters begun but not finished.</summary>
    public int StartedCount { get; set; }
    /// <summary>A comic: how much is read, in chapters (finished ones count 1, begun ones what's read of them).</summary>
    public double ReadUnits { get; set; }
}

public sealed class Catalog
{
    public long Id { get; set; }
    public long ProfileId { get; set; }
    public long? CategoryId { get; set; }
    public string Kind { get; set; } = "catalog";
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    public string? BackdropPath { get; set; }
    public string BackdropOpts { get; set; } = "{}";
    public string Fields { get; set; } = "{}";
    public int Rating { get; set; }
    public bool Favorite { get; set; }
    public long? SpotlightItemId { get; set; }
    public string? PageStyle { get; set; }
    public bool ExcludeFromRankings { get; set; }
    public string ViewPrefs { get; set; } = "{}";
    public int OpenCount { get; set; }
    public string? LastOpenedAt { get; set; }
    public string? CreatedAt { get; set; }
    public string? UpdatedAt { get; set; }
    public string? SourceRef { get; set; }
    /// <summary>The catalog's own field set; null = the category's fields, else the profile's default set.</summary>
    public long? FieldSetId { get; set; }
    /// <summary>Pieces of this catalog alone (a <see cref="FieldDef"/> list, schema v5), shown after its set's.</summary>
    public string OwnFields { get; set; } = "[]";
    /// <summary>A comic's series page, where new chapters come from (schema v6).</summary>
    public string? SourceUrl { get; set; }
    /// <summary>The folder a comic's downloaded chapters are saved to (schema v6).</summary>
    public string? ComicFolder { get; set; }
    /// <summary>A comic's state: <see cref="ComicStates"/> (null: not known; schema v7).</summary>
    public string? ComicStatus { get; set; }
    /// <summary>What the comic's series page said its state was, at the last look (schema v7).</summary>
    public string? SiteStatus { get; set; }
    /// <summary>When the comic's series page was last looked at for new chapters (schema v7).</summary>
    public string? CheckedAt { get; set; }
    /// <summary>The chapters on its series page it didn't have at that look (schema v7).</summary>
    public int NewChapters { get; set; }
    /// <summary>Why that look couldn't be done (null when it could; schema v7).</summary>
    public string? CheckNote { get; set; }
    public bool IsComic => Kind == CatalogKinds.Comic;

    public BackdropOptions Backdrop => Json.Read<BackdropOptions>(BackdropOpts) ?? new BackdropOptions();
    public Dictionary<string, string> FieldValues => Json.ReadStringMap(Fields);
    public List<FieldDef> OwnFieldDefs => Json.Read<List<FieldDef>>(OwnFields) ?? [];
}

/// <summary>The kinds of catalog.</summary>
public static class CatalogKinds
{
    public const string Catalog = "catalog", Playlist = "playlist", Comic = "comic";
}

/// <summary>A comic's state: still coming out, or done (no new chapters to look for).</summary>
public static class ComicStates
{
    public const string Ongoing = "ongoing", Completed = "completed";

    public static string? Normalize(string? s) => s switch { Ongoing or Completed => s, _ => null };

    public static string Label(string? s) => s switch { Ongoing => "Ongoing", Completed => "Completed", _ => "" };

    /// <summary>A state as a series page words it ("Ongoing", "Releasing", "Completed", "Finished"…), or null for anything else.</summary>
    public static string? FromPage(string? text) => text?.Trim().ToLowerInvariant() switch
    {
        "ongoing" or "on-going" or "on going" or "releasing" or "publishing" or "airing" => Ongoing,
        "completed" or "complete" or "finished" or "ended" or "concluded" => Completed,
        _ => null,
    };
}

/// <summary>A chapter of a comic: a folder of pictures or a .cbz/.zip, read top to bottom.</summary>
public sealed class Chapter
{
    public long Id { get; set; }
    public long CatalogId { get; set; }
    public double? Number { get; set; }
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>The web page it came from, when it was downloaded.</summary>
    public string? Url { get; set; }
    public int Pages { get; set; }
    /// <summary>The pages' sizes, "WxH,WxH…" (null until the chapter was opened once).</summary>
    public string? Sizes { get; set; }
    /// <summary>Where reading stopped: the page, and how far down it (0–1).</summary>
    public int ReadPage { get; set; }
    public double ReadOffset { get; set; }
    public bool Finished { get; set; }
    public string? ReadAt { get; set; }
    public string? AddedAt { get; set; }

    public string NumberText => Comics.ChapterNames.Format(Number);
    public string Label => Comics.ChapterNames.Label(Number, Title);
    public bool Started => !Finished && (ReadPage > 0 || ReadOffset > 0.02);
    /// <summary>How much is read, 0–1.</summary>
    public double Progress => Finished ? 1 : Pages <= 0 ? 0 : Math.Clamp((ReadPage + ReadOffset) / Pages, 0, 1);

    public List<(int W, int H)> SizeList() =>
        (Sizes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(p =>
        {
            var xy = p.Split('x');
            return xy.Length == 2 && int.TryParse(xy[0], out var w) && int.TryParse(xy[1], out var h) ? (w, h) : (0, 0);
        }).ToList();

    public static string SizeText(IEnumerable<(int W, int H)> sizes) => string.Join(",", sizes.Select(s => $"{s.W}x{s.H}"));
}

/// <summary>A chapter being read, with its comic (for Continue reading).</summary>
public sealed class ChapterInProgress
{
    public required Chapter Chapter { get; init; }
    public required string ComicName { get; init; }
    public string? CoverPath { get; init; }
}

public sealed class Section
{
    public long Id { get; set; }
    public long CatalogId { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string? CoverPath { get; set; }
    public int Position { get; set; }
}

public sealed class GalleryImage
{
    public long Id { get; set; }
    public long? CatalogId { get; set; }
    public long? ProfileId { get; set; }
    public string Path { get; set; } = "";
    public int Position { get; set; }
    public string? AddedAt { get; set; }
    /// <summary>Pixel size: 0 = not measured yet, -1 = the file could not be read.</summary>
    public int Width { get; set; }
    public int Height { get; set; }
    // joined from the catalog (the Gallery page)
    public string? CatalogName { get; set; }
    public long? CategoryId { get; set; }
    public string? CategoryName { get; set; }

    public bool IsAssigned => CatalogId is not null;
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// The shelves a web link sits on. They come from the Docker app: Web (the inbox where new links land), Web 2 and the
/// Dump, where links wait to be filed into catalogs. A shelf never changes which catalogs use a link.
/// </summary>
public static class Shelves
{
    public const string Inbox = "web1", Web2 = "web2", Dump = "dump";
    /// <summary>On no shelf: a link a catalog uses, taken off the Dump by Clear Dump. Listed under Web links › All.</summary>
    public const string Filed = "filed";

    public static string Label(string? bucket) => bucket switch { Dump => "Dump", Web2 => "Web 2", Filed => "No shelf", _ => "Inbox" };
    public static bool IsValid(string? bucket) => bucket is Inbox or Web2 or Dump or Filed;
}

/// <summary>
/// The Folders page's shelves for files, like the links' shelves. A file's shelf is its <c>file_marks</c> bucket (one
/// per file); a file without a mark is in the Inbox, so newly scanned files land there. Files on the Dump shelf are the
/// Dump page's files. Video 2 keeps the Docker app's "Browse 2" bucket, so imported Browse 2 files show up there.
/// </summary>
public static class FileShelves
{
    public const string Inbox = "inbox", Video = "video", Video2 = "browse2", Dump = Shelves.Dump;
    /// <summary>The shelf of a mark's bucket (no mark, or a bucket the page doesn't show: the Inbox).</summary>
    public static string Of(string? bucket) => bucket is Video or Video2 or Dump ? bucket : Inbox;
    public static string Label(string? shelf) => Of(shelf) switch { Video => "Video", Video2 => "Video 2", Dump => "Dump", _ => "Inbox" };
}

/// <summary>What a media file really is, from its first bytes: for names that don't say (such as <c>.vid</c>).</summary>
public static class MediaSniff
{
    /// <summary>"mp4" (MP4 and QuickTime), "webm" (WebM and Matroska), "ogg", "avi", or null when unknown or unreadable.</summary>
    public static string? Container(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
            var h = new byte[12];
            if (fs.ReadAtLeast(h, h.Length, throwOnEndOfStream: false) < h.Length) return null;
            var box = System.Text.Encoding.ASCII.GetString(h, 4, 4);
            if (box is "ftyp" or "moov" or "mdat" or "free" or "wide" or "skip") return "mp4";
            if (h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return "webm";
            var head = System.Text.Encoding.ASCII.GetString(h, 0, 4);
            if (head == "OggS") return "ogg";
            if (head == "RIFF" && System.Text.Encoding.ASCII.GetString(h, 8, 4) == "AVI ") return "avi";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}

/// <summary>A local file put on the Dump (the Docker app's combined Dump of files and links).</summary>
public sealed class DumpFile
{
    public string Path { get; set; } = "";
    public long? ProfileId { get; set; }
    public string Bucket { get; set; } = Shelves.Dump;
    public int Position { get; set; }
    public string? AddedAt { get; set; }
}

/// <summary>A catalog or playlist by id and name ("in: …" lines, the assign strip).</summary>
public sealed record CatalogRef(long Id, string Name);

/// <summary>A clip with everything a catalog page shows (web-link fields joined live).</summary>
public sealed class Clip
{
    public long Id { get; set; }
    public long CatalogId { get; set; }
    public int Position { get; set; }
    public string SourceType { get; set; } = "file";
    public string? Path { get; set; }
    public string? Url { get; set; }
    public long? WebItemId { get; set; }
    public string? Title { get; set; }
    public long? SectionId { get; set; }
    public int Rating { get; set; }
    public string? Note { get; set; }
    public bool Watched { get; set; }
    public bool Favorite { get; set; }
    public string Tags { get; set; } = "[]";
    public string Reactions { get; set; } = "[]";
    public double Progress { get; set; }
    public double Duration { get; set; }
    public double Elo { get; set; } = 1000;
    public int EloMatches { get; set; }
    public string? CoverPath { get; set; }
    public bool CoverIsShot { get; set; }
    public int OpenCount { get; set; }
    public string? LastOpenedAt { get; set; }
    public string? AddedAt { get; set; }
    // joined from web_items
    public string? WTitle { get; set; }
    public string? WUrl { get; set; }
    public string? WThumb { get; set; }
    public string? WProvider { get; set; }
    public double WDuration { get; set; }
    public string? WDownload { get; set; }
    public string? WDlStatus { get; set; }
    public string? WStatus { get; set; }
    public string? WPlayMode { get; set; }
    // counters
    public int BookmarkCount { get; set; }
    public int ShotCount { get; set; }
    public bool InEdits { get; set; }
    // cross-catalog views
    public string? CatalogName { get; set; }

    public bool IsWeb => SourceType == "url";
    /// <summary>The clip's own name when it has one (renamed, imported), else its link's title or its file's name.</summary>
    public string DisplayTitle => HasOwnTitle ? Title!.Trim()
        : IsWeb ? (WTitle ?? WUrl ?? Url ?? "(link)")
        : System.IO.Path.GetFileName(Path ?? "");
    /// <summary>A name of its own: set, and not just the link's address.</summary>
    public bool HasOwnTitle => !string.IsNullOrWhiteSpace(Title) && !(IsWeb && (Title == Url || Title == WUrl));
    public string? LinkUrl => WUrl ?? Url;
    public double EffectiveDuration => Duration > 0 ? Duration : WDuration;
    public string Ext => IsWeb ? "" : System.IO.Path.GetExtension(Path ?? "").TrimStart('.').ToLowerInvariant();
    public bool IsAudio => !IsWeb && MediaKinds.Audio.Contains(Ext);
    public List<string> TagList => Json.Read<List<string>>(Tags) ?? [];
    public List<string> ReactionList => Json.Read<List<string>>(Reactions) ?? [];
}

public sealed class Screenshot
{
    public long Id { get; set; }
    public long ItemId { get; set; }
    public long? CatalogId { get; set; }
    public string Path { get; set; } = "";
    public double T { get; set; }
    public string? CreatedAt { get; set; }
    // cross-catalog list
    public string? CatalogName { get; set; }
    public string? ClipTitle { get; set; }
    /// <summary>The clip's cover is this screenshot.</summary>
    public bool IsCover { get; set; }
    /// <summary>The clip's rating (0–5).</summary>
    public int Rating { get; set; }
}

public sealed class Bookmark
{
    public long Id { get; set; }
    public long ItemId { get; set; }
    public double T { get; set; }
    public string? Note { get; set; }
}

public sealed class JournalEntry
{
    public long Id { get; set; }
    public long CatalogId { get; set; }
    public string Body { get; set; } = "";
    public string? At { get; set; }
}

public sealed class WebItem
{
    public long Id { get; set; }
    public long? ProfileId { get; set; }
    public string Url { get; set; } = "";
    public string? Title { get; set; }
    public string? Provider { get; set; }
    public string? VideoId { get; set; }
    public string? Thumbnail { get; set; }
    public double Duration { get; set; }
    public string? Uploader { get; set; }
    public string Status { get; set; } = "pending";
    public string? Error { get; set; }
    public string? DownloadPath { get; set; }
    public string DownloadStatus { get; set; } = "none";
    public string Bucket { get; set; } = "web1";
    public int Position { get; set; }
    public string? LastCheck { get; set; }
    public string PlayMode { get; set; } = "auto";
    public string? EmbedHtml { get; set; }
    public string? Headers { get; set; }
    public string? CreatedAt { get; set; }
    public int UsedIn { get; set; }
}

public sealed class LibraryFolder
{
    public long Id { get; set; }
    public long? ProfileId { get; set; }
    public string Path { get; set; } = "";
    public string? Label { get; set; }
    public bool Recursive { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public int FileCount { get; set; }
    public string? LastScanAt { get; set; }
    public bool Exists => Directory.Exists(Path);
}

public sealed class MediaFile
{
    public long Id { get; set; }
    public long FolderId { get; set; }
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Ext { get; set; } = "";
    public string Kind { get; set; } = "video";
    public long Size { get; set; }
    public string? Mtime { get; set; }
    public double Duration { get; set; }
    public int UsedIn { get; set; }
    /// <summary>The file's mark bucket for the profile asked about (see <see cref="FileShelves"/>); null: the Inbox.</summary>
    public string? Shelf { get; set; }
}

public static class MediaKinds
{
    public static readonly HashSet<string> Video = new(StringComparer.OrdinalIgnoreCase)
        { "mp4", "m4v", "mkv", "webm", "mov", "avi", "wmv", "flv", "mpg", "mpeg", "ts", "m2ts", "3gp", "ogv", "vob", "divx", "rm", "rmvb", "asf", "vid" };
    public static readonly HashSet<string> Audio = new(StringComparer.OrdinalIgnoreCase)
        { "mp3", "wav", "flac", "aac", "ogg", "m4a", "opus", "wma", "aiff", "alac" };
    public static readonly HashSet<string> Image = new(StringComparer.OrdinalIgnoreCase)
        { "jpg", "jpeg", "png", "webp", "gif", "bmp", "avif", "jfif", "tif", "tiff" };

    /// <summary>"video", "audio", "image" or null. A <c>.vid</c> file counts as video (often an MP4 under another name).</summary>
    public static string? KindOf(string pathOrExt)
    {
        var ext = pathOrExt.Contains('.') ? System.IO.Path.GetExtension(pathOrExt).TrimStart('.') : pathOrExt;
        if (Video.Contains(ext)) return "video";
        if (Audio.Contains(ext)) return "audio";
        if (Image.Contains(ext)) return "image";
        return null;
    }
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static T? Read<T>(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return default;
        try { return JsonSerializer.Deserialize<T>(json, Options); } catch { return default; }
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>A JSON object of scalar values as strings (custom-field values may be text or numbers).</summary>
    public static Dictionary<string, string> ReadStringMap(string? json)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return map;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return map;
            foreach (var p in doc.RootElement.EnumerateObject())
                map[p.Name] = p.Value.ValueKind switch
                {
                    JsonValueKind.String => p.Value.GetString() ?? "",
                    JsonValueKind.Null => "",
                    _ => p.Value.GetRawText(),
                };
        }
        catch { /* bad json -> empty */ }
        return map;
    }
}
