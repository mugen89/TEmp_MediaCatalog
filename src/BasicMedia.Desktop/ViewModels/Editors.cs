using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;
using BasicMedia.Desktop.Theming;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>Edit dialogs for catalogs (details, custom fields, backdrop).</summary>
public static class CatalogEditor
{
    private static Library Lib => App.Lib;

    public static async Task<bool> EditAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var cats = Lib.Categories.ForProfile(c.ProfileId);
        var f = new Form();
        var name = f.Text("Name", c.Name);
        Func<string?>? cat = null;
        if (c.Kind == "catalog")
            cat = f.Combo("Category", new[] { ("", "None") }.Concat(cats.Select(g => (g.Id.ToString(), g.Name))), c.CategoryId?.ToString() ?? "");
        var style = f.Combo("Page style", new[] { ("", "Inherit from category / profile") }.Concat(PageStyles.All.Select(s => (s.Id, $"{s.Label} — {s.Hint}"))), c.PageStyle ?? "");
        var desc = f.Text("Description", c.Description, multiline: true);
        var tags = f.Text("Tags", string.Join(", ", Lib.Catalogs.TagsOf(id)), "comma separated");
        var rating = f.Segments("Rating", Enumerable.Range(0, 6).Select(i => (i.ToString(), i == 0 ? "–" : new string('★', i))), c.Rating.ToString());
        var fav = f.Check("Favorite", c.Favorite);
        var excl = f.Check("Exclude from rankings", c.ExcludeFromRankings);
        Func<string?>? kind = f.Combo("Kind", [("catalog", "Catalog (cover, sections, gallery)"), ("playlist", "Playlist (plain list)")], c.Kind);
        if (!await Dialogs.Show(c.Kind == "playlist" ? "Edit playlist" : "Edit catalog", f.Panel, "Save", width: 560)) return false;
        try
        {
            if (name().Trim() != c.Name) Lib.Catalogs.Rename(id, name());
        }
        catch (DuplicateNameException e) { ShellVM.Instance.Toast(e.Message, "error"); }
        if (cat is not null) Lib.Catalogs.Set(id, "category_id", long.TryParse(cat(), out var cid) ? cid : null);
        Lib.Catalogs.Set(id, "page_style", string.IsNullOrEmpty(style()) ? null : style());
        Lib.Catalogs.Set(id, "description", string.IsNullOrWhiteSpace(desc()) ? null : desc().Trim());
        Lib.Catalogs.Set(id, "rating", int.Parse(rating()));
        Lib.Catalogs.Set(id, "favorite", fav());
        Lib.Catalogs.Set(id, "exclude_from_rankings", excl());
        if (kind() is { } k && k != c.Kind) Lib.Catalogs.Set(id, "kind", k);
        Lib.Catalogs.SetTags(id, tags().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        return true;
    }

    public static async Task<bool> EditFieldsAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var defs = c.CategoryId is long cid ? Lib.Categories.Get(cid)?.FieldDefs ?? [] : [];
        var values = c.FieldValues;
        var f = new Form();
        var getters = new List<(string Key, Func<string> Get)>();
        if (defs.Count == 0) f.Note("This catalog's category has no custom fields. Add them under Categories (field list), or add free fields below as “Name: value” lines.");
        foreach (var d in defs)
            getters.Add((d.Key, f.Text(string.IsNullOrWhiteSpace(d.Label) ? d.Key : d.Label, values.GetValueOrDefault(d.Key), multiline: d.Type == "longtext")));
        var extra = values.Where(kv => defs.All(d => !d.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))).Select(kv => $"{kv.Key}: {kv.Value}");
        var free = f.Text("Other fields", string.Join(Environment.NewLine, extra), "Name: value — one per line", multiline: true);
        if (!await Dialogs.Show("Details", f.Panel, "Save", width: 540)) return false;
        var map = new Dictionary<string, string>();
        foreach (var (k, get) in getters) if (!string.IsNullOrWhiteSpace(get())) map[k] = get().Trim();
        foreach (var line in free().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var i = line.IndexOf(':');
            if (i > 0 && line[(i + 1)..].Trim() is { Length: > 0 } v) map[line[..i].Trim()] = v;
        }
        Lib.Catalogs.Set(id, "fields", Json.Write(map));
        return true;
    }

    /// <summary>Backdrop options with a live preview on the page behind the dialog.</summary>
    public static async Task<bool> EditBackdropAsync(CatalogVM vm)
    {
        var c = Lib.Catalogs.Get(vm.Id);
        if (c is null) return false;
        var o = c.Backdrop;
        var cur = new BackdropOptions { Height = o.Height, PosY = o.PosY, Overlay = o.Overlay, Blur = o.Blur, ShowTitle = o.ShowTitle };
        var panel = new StackPanel();
        void Preview() => vm.SaveBackdropPreview(cur);

        var heights = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14) };
        heights.SetResourceReference(FrameworkElement.StyleProperty, "SegmentHost");
        var hp = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (v, l) in new[] { ("sm", "Small"), ("md", "Medium"), ("lg", "Large"), ("xl", "X-Large") })
        {
            var rb = new RadioButton { Content = l, GroupName = "bh", IsChecked = cur.Height == v };
            rb.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
            rb.Checked += (_, _) => { cur.Height = v; Preview(); };
            hp.Children.Add(rb);
        }
        heights.Child = hp;
        panel.Children.Add(Label("Height"));
        panel.Children.Add(heights);
        panel.Children.Add(Label("Vertical position"));
        panel.Children.Add(Slider(0, 100, cur.PosY, v => { cur.PosY = v; Preview(); }));
        panel.Children.Add(Label("Darken"));
        panel.Children.Add(Slider(0, 90, cur.Overlay, v => { cur.Overlay = v; Preview(); }));
        panel.Children.Add(Label("Blur"));
        panel.Children.Add(Slider(0, 30, cur.Blur, v => { cur.Blur = v; Preview(); }));
        var show = new CheckBox { Content = "Show the title on the image", IsChecked = cur.ShowTitle, Margin = new Thickness(0, 4, 0, 14) };
        show.Checked += (_, _) => { cur.ShowTitle = true; Preview(); };
        show.Unchecked += (_, _) => { cur.ShowTitle = false; Preview(); };
        panel.Children.Add(show);

        var pick = new StackPanel { Orientation = Orientation.Horizontal };
        var choose = new Button { Content = "Choose image…", Margin = new Thickness(0, 0, 8, 0) };
        Ui.SetIcon(choose, Glyph.Photo);
        choose.Click += async (_, _) =>
        {
            var rel = await ImagePicker.PickAsync(vm, "Backdrop image");
            if (rel is not null) vm.SetBackdrop(rel.Length == 0 ? null : rel);
        };
        pick.Children.Add(choose);
        panel.Children.Add(pick);

        var ok = await Dialogs.Show("Backdrop", panel, "Save", width: 460, subtitle: "Changes preview live on the page.");
        if (!ok) { vm.SaveBackdropPreview(o); return false; }
        Lib.Catalogs.Set(vm.Id, "backdrop_opts", Json.Write(cur));
        return true;

        static TextBlock Label(string text)
        {
            var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
            return t;
        }
        static Slider Slider(double min, double max, double value, Action<double> changed)
        {
            var s = new Slider { Minimum = min, Maximum = max, Value = value, Margin = new Thickness(0, 0, 0, 12) };
            s.ValueChanged += (_, e) => changed(Math.Round(e.NewValue));
            return s;
        }
    }
}

/// <summary>Pick an image from the catalog's gallery or from disk. Returns the asset path, "" for none, null when cancelled.</summary>
public static class ImagePicker
{
    public static async Task<string?> PickAsync(CatalogVM vm, string title)
    {
        string? result = null;
        var panel = new StackPanel();
        var wrap = new WrapPanel();
        Action<bool>? close = null;
        void Close() => close?.Invoke(true);
        foreach (var g in vm.Gallery)
        {
            var tile = new Border { Width = 112, Height = 112, Margin = new Thickness(0, 0, 8, 8), Cursor = Cursors.Hand, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent };
            tile.Child = new CoverView { Source = g.Path, Radius = 6, Fallback = ThemeManager.FallbackGradient(g.Id) };
            tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BorderBrushProperty, "B.Accent");
            tile.MouseLeave += (_, _) => tile.BorderBrush = Brushes.Transparent;
            tile.MouseLeftButtonUp += (_, _) => { result = g.Path; Close(); };
            wrap.Children.Add(tile);
        }
        if (vm.Gallery.Count == 0) panel.Children.Add(Dialogs.Para("The gallery is empty. Add an image from a file:"));
        panel.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        var file = new Button { Content = "From file…", Margin = new Thickness(0, 0, 8, 0) };
        Ui.SetIcon(file, Glyph.Folder);
        file.Click += (_, _) => { var added = vm.PickImages(multi: false); if (added.Count > 0) { result = added[0].Path; Close(); } };
        var none = new Button { Content = "No image" };
        none.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
        none.Click += (_, _) => { result = ""; Close(); };
        row.Children.Add(file);
        row.Children.Add(none);
        panel.Children.Add(row);

        await Dialogs.Show(title, panel, "Cancel", null, width: 640, closer: c => close = c);
        return result;
    }
}

/// <summary>Categories of a profile: name, color, page style and custom field list.</summary>
public static class CategoryManager
{
    private static Library Lib => App.Lib;

    public static async Task<bool> ShowAsync(long profileId)
    {
        var changed = false;
        var list = new StackPanel();
        void Refresh()
        {
            list.Children.Clear();
            var cats = Lib.Categories.ForProfile(profileId);
            if (cats.Count == 0) list.Children.Add(Dialogs.Para("No categories yet. Categories group catalogs on the home page, carry custom fields, and can set a page style for their catalogs."));
            foreach (var g in cats)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var dot = new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                if (g.Color is { } col) dot.Background = (Brush)new BrushConverter().ConvertFromString(col)!;
                else dot.SetResourceReference(Border.BackgroundProperty, "B.TextMute");
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var n = new TextBlock { Text = g.Name, FontWeight = FontWeights.SemiBold };
                n.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
                var meta = new TextBlock { Text = $"{g.CatalogCount} catalogs · {(g.PageStyle is null ? "inherits page style" : PageStyles.Label(g.PageStyle) + " pages")} · {g.FieldDefs.Count} fields", FontSize = 11 };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
                text.Children.Add(n);
                text.Children.Add(meta);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var up = IconBtn(Glyph.Up, "Move up", () => { Move(cats, g, -1); Refresh(); changed = true; });
                var edit = IconBtn(Glyph.Edit, "Edit", async () => { if (await EditAsync(g)) { Refresh(); changed = true; } });
                var del = IconBtn(Glyph.Delete, "Delete", async () =>
                {
                    if (!await Dialogs.Confirm($"Delete category “{g.Name}”?", "Its catalogs stay and become uncategorized.")) return;
                    Lib.Categories.Delete(g.Id); Refresh(); changed = true;
                });
                actions.Children.Add(up);
                actions.Children.Add(edit);
                actions.Children.Add(del);
                Grid.SetColumn(text, 1);
                Grid.SetColumn(actions, 2);
                row.Children.Add(dot);
                row.Children.Add(text);
                row.Children.Add(actions);
                list.Children.Add(row);
            }
            var add = new Button { Content = "Add category", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            Ui.SetIcon(add, Glyph.Add);
            add.Click += async (_, _) =>
            {
                var name = (await Dialogs.Prompt("New category", "Name", ok: "Add") ?? "").Trim();
                if (name.Length == 0) return;
                Lib.Categories.Ensure(profileId, name);
                Refresh(); changed = true;
            };
            list.Children.Add(add);
        }
        Refresh();
        await Dialogs.Show("Categories", list, "Done", null, width: 560);
        return changed;
    }

    private static void Move(List<Category> cats, Category g, int delta)
    {
        var ids = cats.Select(c => c.Id).ToList();
        var i = ids.IndexOf(g.Id);
        var j = i + delta;
        if (j < 0 || j >= ids.Count) return;
        (ids[i], ids[j]) = (ids[j], ids[i]);
        Lib.Categories.Reorder(ids);
    }

    public static async Task<bool> EditAsync(Category g)
    {
        var f = new Form();
        var name = f.Text("Name", g.Name);
        var desc = f.Text("Description", g.Description);
        var color = f.Color("Color", g.Color);
        var style = f.Combo("Page style for its catalogs", new[] { ("", "Inherit from profile") }.Concat(PageStyles.All.Select(s => (s.Id, s.Label))), g.PageStyle ?? "");
        var fields = f.Text("Custom fields", string.Join(Environment.NewLine, g.FieldDefs.Select(d => d.Type == "text" ? d.Label : $"{d.Label} | {d.Type}")),
            "One per line: Label or Label | type (text, number, date, url, longtext)", multiline: true);
        if (!await Dialogs.Show("Edit category", f.Panel, "Save", width: 540)) return false;
        var old = g.FieldDefs;
        var defs = new List<FieldDef>();
        foreach (var line in fields().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('|', StringSplitOptions.TrimEntries);
            var label = parts[0];
            if (label.Length == 0) continue;
            var type = parts.Length > 1 && parts[1] is "number" or "date" or "url" or "longtext" ? parts[1] : "text";
            var key = old.FirstOrDefault(d => d.Label.Equals(label, StringComparison.OrdinalIgnoreCase))?.Key ?? Slug(label);
            if (defs.Any(d => d.Key == key)) continue;
            defs.Add(new FieldDef { Key = key, Label = label, Type = type });
        }
        g.Name = string.IsNullOrWhiteSpace(name()) ? g.Name : name().Trim();
        g.Description = string.IsNullOrWhiteSpace(desc()) ? null : desc().Trim();
        g.Color = color();
        g.PageStyle = string.IsNullOrEmpty(style()) ? null : style();
        g.Fields = Json.Write(defs);
        try { Lib.Categories.Update(g); }
        catch (Microsoft.Data.Sqlite.SqliteException) { ShellVM.Instance.Toast("A category with that name already exists.", "error"); return false; }
        return true;
    }

    private static string Slug(string s)
    {
        var slug = Regex.Replace(s.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}]+", "_").Trim('_');
        return slug.Length == 0 ? "field" : slug;
    }

    private static Button IconBtn(string glyph, string tip, Action click)
    {
        var b = new Button { ToolTip = tip };
        b.SetResourceReference(FrameworkElement.StyleProperty, "BtnIcon");
        Ui.SetIcon(b, glyph);
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>Create / edit a profile, including its PIN.</summary>
public static class ProfileEditor
{
    private static Library Lib => App.Lib;

    public static async Task<bool> EditAsync(Profile? p)
    {
        var isNew = p is null;
        p ??= new Profile { Name = "", Color = Form.Swatches[0] };
        var f = new Form();
        var name = f.Text("Name", p.Name, "e.g. Tutorials, Series, Music videos");
        var desc = f.Text("Description", p.Description);
        var icon = f.Text("Badge", p.Icon, "1–2 letters or an emoji (empty = initials)");
        var color = f.Color("Color", p.Color);
        var style = f.Combo("Default page style", PageStyles.All.Select(s => (s.Id, $"{s.Label} — {s.Hint}")), p.PageStyle,
            "Catalogs use this unless their category or the catalog itself sets another.");
        var theme = f.Combo("Theme", new[] { ("", "App theme") }.Concat(Palettes.All.Select(x => (x.Id, x.Name + (x.IsDark ? "" : " (light)")))), p.Theme ?? "");
        Func<string>? pin = null;
        Func<bool>? removePin = null;
        f.Heading(p.IsLocked ? "PIN lock (set)" : "PIN lock");
        pin = f.Password(p.IsLocked ? "New PIN (leave empty to keep)" : "PIN (optional)");
        if (p.IsLocked) removePin = f.Check("Remove the PIN", false);
        f.Note("A PIN keeps the profile out of casual view. It does not encrypt anything: the library file can still be opened directly.");
        if (!await Dialogs.Show(isNew ? "New profile" : "Edit profile", f.Panel, isNew ? "Create" : "Save", width: 560)) return false;
        var n = name().Trim();
        if (n.Length == 0) { ShellVM.Instance.Toast("A profile needs a name.", "error"); return false; }
        if (isNew) p.Id = Lib.Profiles.Create(n, style() ?? PageStyles.General, icon().Trim(), color(), desc());
        p = Lib.Profiles.Get(p.Id)!;
        p.Name = n;
        p.Description = string.IsNullOrWhiteSpace(desc()) ? null : desc().Trim();
        p.Icon = icon().Trim();
        p.Color = color();
        p.PageStyle = style() ?? PageStyles.General;
        p.Theme = string.IsNullOrEmpty(theme()) ? null : theme();
        Lib.Profiles.Update(p);
        if (removePin?.Invoke() == true) Lib.Profiles.SetPin(p.Id, null);
        else if (!string.IsNullOrEmpty(pin())) Lib.Profiles.SetPin(p.Id, pin());
        return true;
    }
}
