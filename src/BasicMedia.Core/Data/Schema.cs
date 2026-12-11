namespace BasicMedia.Core.Data;

/// <summary>
/// SQLite schema. Versioned with <c>PRAGMA user_version</c>; <see cref="Db.Migrate"/> applies every step
/// above the database's current version, in order, inside a transaction. Never edit a shipped step —
/// add a new one. Timestamps are ISO-8601 UTC TEXT, booleans INTEGER 0/1, JSON bags TEXT.
/// </summary>
internal static class Schema
{
    private const string Now = "(strftime('%Y-%m-%dT%H:%M:%fZ','now'))";

    public static readonly string[] Steps =
    [
        // ---- v1 -------------------------------------------------------------------------------
        $$"""
        CREATE TABLE settings (
          key   TEXT PRIMARY KEY,
          value TEXT NOT NULL
        );

        -- A profile is its own space: categories, catalogs, web links and folders belong to one.
        CREATE TABLE profiles (
          id             INTEGER PRIMARY KEY,
          name           TEXT NOT NULL,
          description    TEXT,
          icon           TEXT NOT NULL DEFAULT '',
          color          TEXT NOT NULL DEFAULT '#22C55E',
          page_style     TEXT NOT NULL DEFAULT 'general',   -- default page style for its catalogs
          theme          TEXT,                              -- null = app theme
          pin_hash       TEXT,                              -- null = not locked
          cover_path     TEXT,
          position       INTEGER NOT NULL DEFAULT 0,
          prefs          TEXT NOT NULL DEFAULT '{}',        -- home view prefs (tiles, sort, filters…)
          created_at     TEXT NOT NULL DEFAULT {{Now}},
          last_opened_at TEXT
        );

        -- Categories (the Docker app's catalog "types"), per profile, with custom-field definitions.
        CREATE TABLE categories (
          id          INTEGER PRIMARY KEY,
          profile_id  INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          name        TEXT NOT NULL,
          description TEXT,
          color       TEXT,
          icon        TEXT,
          page_style  TEXT,                                 -- null = inherit the profile's
          fields      TEXT NOT NULL DEFAULT '[]',           -- [{key,label,type}]
          position    INTEGER NOT NULL DEFAULT 0,
          created_at  TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE UNIQUE INDEX ux_categories_name ON categories(profile_id, name COLLATE NOCASE);

        -- Catalogs (kind='catalog') and plain playlists (kind='playlist').
        CREATE TABLE catalogs (
          id                    INTEGER PRIMARY KEY,
          profile_id            INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          category_id           INTEGER REFERENCES categories(id) ON DELETE SET NULL,
          kind                  TEXT NOT NULL DEFAULT 'catalog',
          name                  TEXT NOT NULL,
          description           TEXT,
          cover_path            TEXT,
          backdrop_path         TEXT,
          backdrop_opts         TEXT NOT NULL DEFAULT '{}',
          fields                TEXT NOT NULL DEFAULT '{}',
          rating                INTEGER NOT NULL DEFAULT 0,
          favorite              INTEGER NOT NULL DEFAULT 0,
          spotlight_item_id     INTEGER,
          page_style            TEXT,                       -- null = inherit category → profile
          exclude_from_rankings INTEGER NOT NULL DEFAULT 0,
          view_prefs            TEXT NOT NULL DEFAULT '{}', -- clip grid/list, size, sort…
          open_count            INTEGER NOT NULL DEFAULT 0,
          last_opened_at        TEXT,
          created_at            TEXT NOT NULL DEFAULT {{Now}},
          updated_at            TEXT NOT NULL DEFAULT {{Now}},
          source_ref            TEXT                        -- import provenance, e.g. 'bm:playlist:142'
        );
        CREATE INDEX ix_catalogs_profile ON catalogs(profile_id, kind);
        CREATE INDEX ix_catalogs_source ON catalogs(source_ref);

        CREATE TABLE sections (
          id          INTEGER PRIMARY KEY,
          catalog_id  INTEGER NOT NULL REFERENCES catalogs(id) ON DELETE CASCADE,
          name        TEXT NOT NULL,
          description TEXT,
          cover_path  TEXT,
          position    INTEGER NOT NULL DEFAULT 0,
          created_at  TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_sections_catalog ON sections(catalog_id, position);

        -- Web links library. play_mode/embed_html/headers drive the pluggable playback resolvers.
        CREATE TABLE web_items (
          id              INTEGER PRIMARY KEY,
          profile_id      INTEGER REFERENCES profiles(id) ON DELETE CASCADE,  -- null = shared by all profiles
          url             TEXT NOT NULL,
          title           TEXT,
          provider        TEXT,
          video_id        TEXT,
          thumbnail       TEXT,
          duration        REAL NOT NULL DEFAULT 0,
          uploader        TEXT,
          status          TEXT NOT NULL DEFAULT 'pending',  -- pending | ready | error
          error           TEXT,
          download_path   TEXT,
          download_status TEXT NOT NULL DEFAULT 'none',     -- none | downloading | done | error
          bucket          TEXT NOT NULL DEFAULT 'web1',     -- web1 inbox | web2 dump
          position        INTEGER NOT NULL DEFAULT 0,
          last_check      TEXT,
          play_mode       TEXT NOT NULL DEFAULT 'auto',     -- auto | direct | embed | page | external
          embed_html      TEXT,
          headers         TEXT,                             -- extra HTTP headers as JSON
          created_at      TEXT NOT NULL DEFAULT {{Now}},
          source_ref      TEXT
        );
        CREATE INDEX ix_web_profile ON web_items(profile_id, bucket, position);
        CREATE INDEX ix_web_url ON web_items(url);
        CREATE INDEX ix_web_source ON web_items(source_ref);

        -- Clips: a local file (path) or a web link (web_item_id), with all per-clip enrichment.
        CREATE TABLE items (
          id             INTEGER PRIMARY KEY,
          catalog_id     INTEGER NOT NULL REFERENCES catalogs(id) ON DELETE CASCADE,
          position       INTEGER NOT NULL DEFAULT 0,
          source_type    TEXT NOT NULL DEFAULT 'file',      -- file | url
          path           TEXT,
          url            TEXT,
          web_item_id    INTEGER REFERENCES web_items(id) ON DELETE CASCADE,
          title          TEXT,
          section_id     INTEGER REFERENCES sections(id) ON DELETE SET NULL,
          rating         INTEGER NOT NULL DEFAULT 0,
          note           TEXT,
          watched        INTEGER NOT NULL DEFAULT 0,
          favorite       INTEGER NOT NULL DEFAULT 0,
          tags           TEXT NOT NULL DEFAULT '[]',
          reactions      TEXT NOT NULL DEFAULT '[]',
          progress       REAL NOT NULL DEFAULT 0,           -- resume position 0..1
          duration       REAL NOT NULL DEFAULT 0,           -- seconds, when known
          elo            REAL NOT NULL DEFAULT 1000,
          elo_matches    INTEGER NOT NULL DEFAULT 0,
          cover_path     TEXT,
          cover_is_shot  INTEGER NOT NULL DEFAULT 0,
          open_count     INTEGER NOT NULL DEFAULT 0,
          last_opened_at TEXT,
          added_at       TEXT NOT NULL DEFAULT {{Now}},
          source_ref     TEXT
        );
        CREATE INDEX ix_items_catalog ON items(catalog_id, position);
        CREATE INDEX ix_items_path ON items(path);
        CREATE INDEX ix_items_web ON items(web_item_id);

        CREATE TABLE gallery_images (
          id         INTEGER PRIMARY KEY,
          catalog_id INTEGER REFERENCES catalogs(id) ON DELETE CASCADE,  -- null = unassigned
          profile_id INTEGER REFERENCES profiles(id) ON DELETE CASCADE,
          path       TEXT NOT NULL,
          position   INTEGER NOT NULL DEFAULT 0,
          added_at   TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_gallery_catalog ON gallery_images(catalog_id, position);

        CREATE TABLE tags (
          id   INTEGER PRIMARY KEY,
          name TEXT NOT NULL UNIQUE COLLATE NOCASE
        );
        CREATE TABLE catalog_tags (
          catalog_id INTEGER NOT NULL REFERENCES catalogs(id) ON DELETE CASCADE,
          tag_id     INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
          PRIMARY KEY (catalog_id, tag_id)
        );

        CREATE TABLE bookmarks (
          id         INTEGER PRIMARY KEY,
          item_id    INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
          t          REAL NOT NULL DEFAULT 0,
          note       TEXT,
          created_at TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_bookmarks_item ON bookmarks(item_id, t);

        CREATE TABLE screenshots (
          id         INTEGER PRIMARY KEY,
          item_id    INTEGER NOT NULL REFERENCES items(id) ON DELETE CASCADE,
          catalog_id INTEGER,
          path       TEXT NOT NULL,
          t          REAL NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_shots_item ON screenshots(item_id);

        CREATE TABLE journal (
          id         INTEGER PRIMARY KEY,
          catalog_id INTEGER NOT NULL REFERENCES catalogs(id) ON DELETE CASCADE,
          body       TEXT NOT NULL,
          at         TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_journal_catalog ON journal(catalog_id, at DESC);

        -- Open events for the heatmap. No FK: history outlives deletes.
        CREATE TABLE activity (
          id         INTEGER PRIMARY KEY,
          at         TEXT NOT NULL DEFAULT {{Now}},
          kind       TEXT NOT NULL,                         -- catalog_open | item_open
          catalog_id INTEGER,
          item_id    INTEGER
        );
        CREATE INDEX ix_activity_at ON activity(at DESC);

        -- Edits: one work list of references to clips.
        CREATE TABLE edit_items (
          id       INTEGER PRIMARY KEY,
          item_id  INTEGER NOT NULL UNIQUE REFERENCES items(id) ON DELETE CASCADE,
          position INTEGER NOT NULL DEFAULT 0,
          added_at TEXT NOT NULL DEFAULT {{Now}}
        );

        -- Web link health / restore log (soft reference, outlives the link).
        CREATE TABLE web_item_events (
          id          INTEGER PRIMARY KEY,
          web_item_id INTEGER,
          profile_id  INTEGER,
          url         TEXT NOT NULL,
          title       TEXT,
          provider    TEXT,
          event       TEXT NOT NULL,
          detail      TEXT,
          at          TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_web_events_at ON web_item_events(at DESC);

        -- Files parked on an alternate shelf (the Docker app's Browse 2). Keyed by absolute path.
        CREATE TABLE file_marks (
          path     TEXT PRIMARY KEY,
          bucket   TEXT NOT NULL DEFAULT 'browse2',
          position INTEGER NOT NULL DEFAULT 0,
          added_at TEXT NOT NULL DEFAULT {{Now}}
        );

        CREATE TABLE tournaments (
          id               INTEGER PRIMARY KEY,
          profile_id       INTEGER REFERENCES profiles(id) ON DELETE CASCADE,
          name             TEXT,
          size             INTEGER NOT NULL,
          mode             TEXT NOT NULL DEFAULT 'single',
          scope            TEXT NOT NULL DEFAULT 'all',
          filters          TEXT NOT NULL DEFAULT '{}',
          status           TEXT NOT NULL DEFAULT 'active',
          champion_item_id INTEGER,
          runnerup_item_id INTEGER,
          created_at       TEXT NOT NULL DEFAULT {{Now}},
          completed_at     TEXT,
          source_ref       TEXT
        );
        CREATE TABLE tournament_entrants (
          id            INTEGER PRIMARY KEY,
          tournament_id INTEGER NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
          item_id       INTEGER,
          catalog_id    INTEGER,
          seed          INTEGER NOT NULL DEFAULT 0,
          wins          INTEGER NOT NULL DEFAULT 0,
          losses        INTEGER NOT NULL DEFAULT 0,
          placement     INTEGER,
          eliminated    INTEGER NOT NULL DEFAULT 0,
          out_order     INTEGER,
          name          TEXT,
          path          TEXT,
          source_type   TEXT,
          web_item_id   INTEGER,
          catalog_name  TEXT
        );
        CREATE INDEX ix_tentrants_t ON tournament_entrants(tournament_id);
        CREATE TABLE tournament_matches (
          id                INTEGER PRIMARY KEY,
          tournament_id     INTEGER NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
          idx               INTEGER NOT NULL,
          bracket           TEXT NOT NULL,
          round             INTEGER NOT NULL,
          slot              INTEGER NOT NULL DEFAULT 0,
          seed_a            INTEGER,
          seed_b            INTEGER,
          a_entrant_id      INTEGER,
          b_entrant_id      INTEGER,
          winner_entrant_id INTEGER,
          win_to_idx        INTEGER,
          win_to_slot       TEXT,
          lose_to_idx       INTEGER,
          lose_to_slot      TEXT,
          reset_idx         INTEGER,
          status            TEXT NOT NULL DEFAULT 'pending',
          created_at        TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_tmatches_t ON tournament_matches(tournament_id, idx);

        CREATE TABLE saved_views (
          id         INTEGER PRIMARY KEY,
          profile_id INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          name       TEXT NOT NULL,
          spec       TEXT NOT NULL DEFAULT '{}',
          position   INTEGER NOT NULL DEFAULT 0,
          created_at TEXT NOT NULL DEFAULT {{Now}}
        );

        -- The folder list that brings media in (replaces the Docker app's volumes).
        CREATE TABLE library_folders (
          id           INTEGER PRIMARY KEY,
          profile_id   INTEGER REFERENCES profiles(id) ON DELETE CASCADE,  -- null = all profiles
          path         TEXT NOT NULL,
          label        TEXT,
          recursive    INTEGER NOT NULL DEFAULT 1,
          enabled      INTEGER NOT NULL DEFAULT 1,
          file_count   INTEGER NOT NULL DEFAULT 0,
          last_scan_at TEXT,
          added_at     TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE TABLE media_files (
          id        INTEGER PRIMARY KEY,
          folder_id INTEGER NOT NULL REFERENCES library_folders(id) ON DELETE CASCADE,
          path      TEXT NOT NULL,
          name      TEXT NOT NULL,
          ext       TEXT NOT NULL,
          kind      TEXT NOT NULL,                          -- video | audio | image
          size      INTEGER NOT NULL DEFAULT 0,
          mtime     TEXT,
          duration  REAL NOT NULL DEFAULT 0,
          added_at  TEXT NOT NULL DEFAULT {{Now}},
          UNIQUE (folder_id, path)
        );
        CREATE INDEX ix_media_folder ON media_files(folder_id, name);

        CREATE TABLE imports (
          id          INTEGER PRIMARY KEY,
          at          TEXT NOT NULL DEFAULT {{Now}},
          source_file TEXT,
          format      TEXT,
          version     INTEGER,
          exported_at TEXT,
          profile_id  INTEGER,
          summary     TEXT
        );
        """,

        // ---- v2: the Gallery page and the Dump ----------------------------------------------------
        """
        -- Pixel size of each gallery image, for the Gallery page's rows (0 = not measured yet, -1 = unreadable).
        ALTER TABLE gallery_images ADD COLUMN width  INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE gallery_images ADD COLUMN height INTEGER NOT NULL DEFAULT 0;

        -- Dumped files belong to a profile, so one profile never lists another's files. Existing marks take the
        -- profile of a catalog that holds the file, else the profile of the only import, else the only profile
        -- (left empty when unsure; importing again fills those in).
        ALTER TABLE file_marks ADD COLUMN profile_id INTEGER REFERENCES profiles(id) ON DELETE CASCADE;
        UPDATE file_marks SET profile_id = (
          SELECT k.profile_id FROM items i JOIN catalogs k ON k.id = i.catalog_id
          WHERE i.path = file_marks.path ORDER BY k.updated_at DESC LIMIT 1);
        UPDATE file_marks SET profile_id = (SELECT MAX(profile_id) FROM imports)
        WHERE profile_id IS NULL AND (SELECT COUNT(DISTINCT profile_id) FROM imports WHERE profile_id IS NOT NULL) = 1
          AND EXISTS (SELECT 1 FROM profiles WHERE id = (SELECT MAX(profile_id) FROM imports));
        UPDATE file_marks SET profile_id = (SELECT MIN(id) FROM profiles)
        WHERE profile_id IS NULL AND (SELECT COUNT(*) FROM profiles) = 1;
        CREATE INDEX ix_file_marks_profile ON file_marks(profile_id, bucket);
        """,

        // ---- v3: Continue watching can be cleared ---------------------------------------------------
        """
        -- A clip taken off Continue watching keeps its resume position; playing it again brings it back.
        ALTER TABLE items ADD COLUMN continue_hidden INTEGER NOT NULL DEFAULT 0;
        """,

        // ---- v4: field sets ----------------------------------------------------------------------------
        $$"""
        -- Named lists of custom fields (Name, Born, Country, Biography…). One per profile can be the default; a catalog
        -- can pick another. Values stay in catalogs.fields by key, so switching sets never loses what was typed.
        CREATE TABLE field_sets (
          id          INTEGER PRIMARY KEY,
          profile_id  INTEGER NOT NULL REFERENCES profiles(id) ON DELETE CASCADE,
          name        TEXT NOT NULL,
          fields      TEXT NOT NULL DEFAULT '[]',
          is_default  INTEGER NOT NULL DEFAULT 0,
          position    INTEGER NOT NULL DEFAULT 0,
          created_at  TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_field_sets_profile ON field_sets(profile_id, position);
        ALTER TABLE catalogs ADD COLUMN field_set_id INTEGER REFERENCES field_sets(id) ON DELETE SET NULL;
        """,

        // ---- v5: About pieces of one catalog -----------------------------------------------------------
        """
        -- A catalog's own About pieces (a JSON list like field_sets.fields), shown after its set's pieces. Their values
        -- are in catalogs.fields with the set's, by key.
        ALTER TABLE catalogs ADD COLUMN own_fields TEXT NOT NULL DEFAULT '[]';
        """,

        // ---- v6: reading: comics and their chapters ------------------------------------------------------
        $$"""
        -- A comic is a catalog of kind 'comic'. Its chapters are folders of pictures or .cbz/.zip files, read in place;
        -- chapters taken from a web page are saved as .cbz files in the comic's folder. sizes: the pages' "WxH,WxH…".
        CREATE TABLE chapters (
          id           INTEGER PRIMARY KEY,
          catalog_id   INTEGER NOT NULL REFERENCES catalogs(id) ON DELETE CASCADE,
          number       REAL,
          title        TEXT NOT NULL DEFAULT '',
          path         TEXT NOT NULL,
          url          TEXT,
          pages        INTEGER NOT NULL DEFAULT 0,
          sizes        TEXT,
          read_page    INTEGER NOT NULL DEFAULT 0,
          read_offset  REAL NOT NULL DEFAULT 0,
          finished     INTEGER NOT NULL DEFAULT 0,
          read_at      TEXT,
          added_at     TEXT NOT NULL DEFAULT {{Now}}
        );
        CREATE INDEX ix_chapters_catalog ON chapters(catalog_id, number);
        CREATE UNIQUE INDEX ux_chapters_path ON chapters(catalog_id, path COLLATE NOCASE);
        CREATE INDEX ix_chapters_read ON chapters(read_at);
        -- a comic's series page (where new chapters come from) and the folder its downloaded chapters go to
        ALTER TABLE catalogs ADD COLUMN source_url TEXT;
        ALTER TABLE catalogs ADD COLUMN comic_folder TEXT;
        """,

        // ---- v7: a comic's state, and looking for its new chapters -------------------------------------------
        """
        -- comic_status: 'ongoing' or 'completed' (NULL: not known), as set on the comic's page or as its site says.
        -- site_status: what its series page said last; a change there changes comic_status (a state set by hand stays
        -- until then). The last look for new chapters on its series page: when, how many new it found, and why it
        -- couldn't be done (NULL when it could).
        ALTER TABLE catalogs ADD COLUMN comic_status TEXT;
        ALTER TABLE catalogs ADD COLUMN site_status TEXT;
        ALTER TABLE catalogs ADD COLUMN checked_at TEXT;
        ALTER TABLE catalogs ADD COLUMN new_chapters INTEGER NOT NULL DEFAULT 0;
        ALTER TABLE catalogs ADD COLUMN check_note TEXT;
        """,

        // ---- v8: hidden file names in the store ----------------------------------------------------------
        """
        -- A file in Data\assets with a random name (see AssetStore) and the name it had or would have had
        -- ("cat12/cover.jpg", "comics/7/Series - Ch 0001.cbz"): exports and copies name files from it.
        CREATE TABLE asset_names (
          path  TEXT PRIMARY KEY,
          name  TEXT NOT NULL
        );
        -- Files of the store to delete once due and unused: a chapter taken off its comic waits out its Undo.
        CREATE TABLE asset_trash (
          path    TEXT PRIMARY KEY,
          due_at  TEXT NOT NULL
        );
        """,
    ];
}
