using BasicMedia.Core.Data;

namespace BasicMedia.Core;

/// <summary>The app's data layer in one place: paths, the database and every store.</summary>
public sealed class Library
{
    public AppPaths Paths { get; }
    public Db Db { get; }
    public ProfileRepo Profiles { get; }
    public CategoryRepo Categories { get; }
    public FieldSetRepo FieldSets { get; }
    public CatalogRepo Catalogs { get; }
    public ClipRepo Clips { get; }
    public WebRepo Web { get; }
    public DumpRepo Dump { get; }
    public LibraryRepo Folders { get; }
    public SettingsRepo Settings { get; }
    /// <summary>Seals and opens the app's own pictures (see <see cref="AssetVault"/>).</summary>
    public AssetVault Vault { get; }
    public PictureRepo Pictures { get; }
    public FileRefRepo FileRefs { get; }
    public TournamentRepo Tournaments { get; }
    /// <summary>Comics' chapters and reading positions.</summary>
    public ChapterRepo Chapters { get; }
    /// <summary>Where the app's own files go and what they're called (readable or hidden names).</summary>
    public AssetStore Store { get; }
    /// <summary>Chapters' files: opened wherever they are, moved into the library, exported.</summary>
    public ChapterFiles ChapterFiles { get; }

    public Library(AppPaths paths)
    {
        Paths = paths;
        Db = new Db(paths.DbPath);
        Db.Migrate();
        Profiles = new ProfileRepo(Db);
        Categories = new CategoryRepo(Db);
        FieldSets = new FieldSetRepo(Db);
        Vault = new AssetVault(Db, paths);
        try { Vault.LoadKeys(); } catch (Exception e) when (e is IOException or Microsoft.Data.Sqlite.SqliteException) { } // made on first use instead
        Catalogs = new CatalogRepo(Db, paths, Vault);
        Clips = new ClipRepo(Db, paths, Vault);
        Web = new WebRepo(Db);
        Dump = new DumpRepo(Db);
        Folders = new LibraryRepo(Db);
        Settings = new SettingsRepo(Db);
        FileRefs = new FileRefRepo(Db, paths, Clips);
        Pictures = new PictureRepo(Db, paths, Vault);
        Tournaments = new TournamentRepo(Db, Clips);
        Chapters = new ChapterRepo(Db);
        Store = new AssetStore(Db, paths);
        ChapterFiles = new ChapterFiles(Db, paths, Vault, Store);
    }
}
