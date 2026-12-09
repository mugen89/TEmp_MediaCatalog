using BasicMedia.Core.Data;

namespace BasicMedia.Core;

/// <summary>The app's data layer in one place: paths, the database and every store.</summary>
public sealed class Library
{
    public AppPaths Paths { get; }
    public Db Db { get; }
    public ProfileRepo Profiles { get; }
    public CategoryRepo Categories { get; }
    public CatalogRepo Catalogs { get; }
    public ClipRepo Clips { get; }
    public WebRepo Web { get; }
    public DumpRepo Dump { get; }
    public LibraryRepo Folders { get; }
    public SettingsRepo Settings { get; }
    public FileRefRepo FileRefs { get; }

    public Library(AppPaths paths)
    {
        Paths = paths;
        Db = new Db(paths.DbPath);
        Db.Migrate();
        Profiles = new ProfileRepo(Db);
        Categories = new CategoryRepo(Db);
        Catalogs = new CatalogRepo(Db, paths);
        Clips = new ClipRepo(Db, paths);
        Web = new WebRepo(Db);
        Dump = new DumpRepo(Db);
        Folders = new LibraryRepo(Db);
        Settings = new SettingsRepo(Db);
        FileRefs = new FileRefRepo(Db, paths, Clips);
    }
}
