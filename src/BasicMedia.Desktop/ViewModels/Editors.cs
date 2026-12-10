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
        var eff = Lib.FieldSets.Effective(c);
        var defs = eff.Defs;
        var values = c.FieldValues;
        var f = new Form();
        var from = eff.Source switch
        {
            "set" => $"Fields of the set “{eff.Set!.Name}”.",
            "category" => "Fields of this catalog's category.",
            "default" => $"Fields of the default set “{eff.Set!.Name}”.",
            _ => "No field set yet: make one with Field sets… on the Details card (or in Settings › Profile), or add free fields below as “Name: value” lines.",
        };
        f.Note(from);
        var getters = new List<(string Key, Func<string?> Get)>();
        foreach (var d in defs)
        {
            var label = string.IsNullOrWhiteSpace(d.Label) ? d.Key : d.Label;
            var v = values.GetValueOrDefault(d.Key);
            Func<string?> get = d.Type switch
            {
                "longtext" => f.Text(label, v, d.Placeholder, multiline: true),
                "choice" => f.Combo(label, new[] { ("", "–") }.Concat((d.Options ?? []).Concat(v is { Length: > 0 } && d.Options?.Contains(v) != true ? [v] : []).Select(o => (o, o))), v ?? ""),
                "date" => f.Text(label, v, d.Placeholder ?? "e.g. 1985-04-12 or 1985"),
                "number" => f.Text(label, v, d.Placeholder ?? "a number"),
                "url" => f.Text(label, v, d.Placeholder ?? "https://…"),
                _ => f.Text(label, v, d.Placeholder),
            };
            getters.Add((d.Key, get));
        }
        var extra = values.Where(kv => defs.All(d => !d.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))).Select(kv => $"{kv.Key}: {kv.Value}");
        var free = f.Text("Other fields", string.Join(Environment.NewLine, extra), "Name: value — one per line (values of fields from other sets are kept here)", multiline: true);
        if (!await Dialogs.Show("Details", f.Panel, "Save", width: 600)) return false;
        var map = new Dictionary<string, string>();
        foreach (var (k, get) in getters) if (get() is { } val && !string.IsNullOrWhiteSpace(val)) map[k] = val.Trim();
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
        var cur = o.Clone();
        void Preview() => vm.SaveBackdropPreview(cur);

        var left = new StackPanel { Margin = new Thickness(0, 0, 14, 0) };
        var right = new StackPanel { Margin = new Thickness(14, 0, 0, 0) };
        var custom = new StackPanel { Visibility = cur.Height == "custom" ? Visibility.Visible : Visibility.Collapsed };
        var fitBack = new StackPanel { Visibility = cur.Fit == "fit" ? Visibility.Visible : Visibility.Collapsed };
        var colorRow = new StackPanel { Visibility = cur.FitBack == "color" ? Visibility.Visible : Visibility.Collapsed };

        // ---- left: size and framing
        left.Children.Add(Label("Height"));
        left.Children.Add(Seg([("sm", "S"), ("md", "M"), ("lg", "L"), ("xl", "XL"), ("xxl", "XXL"), ("custom", "Custom")], cur.Height, v =>
        {
            cur.Height = v; custom.Visibility = v == "custom" ? Visibility.Visible : Visibility.Collapsed; Preview();
        }));
        custom.Children.Add(Label("Custom height (px)"));
        custom.Children.Add(Slider(60, 900, cur.CustomHeight, v => { cur.CustomHeight = v; Preview(); }));
        left.Children.Add(custom);
        left.Children.Add(Label("Image"));
        left.Children.Add(Seg([("fill", "Fill the banner (crop)"), ("fit", "Show the whole image")], cur.Fit, v =>
        {
            cur.Fit = v; fitBack.Visibility = v == "fit" ? Visibility.Visible : Visibility.Collapsed; Preview();
        }));
        fitBack.Children.Add(Label("Around the image"));
        fitBack.Children.Add(Seg([("blur", "Blurred copy"), ("color", "Solid color")], cur.FitBack, v =>
        {
            cur.FitBack = v; colorRow.Visibility = v == "color" ? Visibility.Visible : Visibility.Collapsed; Preview();
        }));
        colorRow.Children.Add(ColorRow(cur.BackColor, v => { cur.BackColor = v; Preview(); }));
        fitBack.Children.Add(colorRow);
        left.Children.Add(fitBack);
        left.Children.Add(Label("Zoom (%)"));
        left.Children.Add(Slider(50, 400, cur.Zoom, v => { cur.Zoom = v; Preview(); }));
        left.Children.Add(Label("Horizontal position"));
        left.Children.Add(Slider(0, 100, cur.PosX, v => { cur.PosX = v; Preview(); }));
        left.Children.Add(Label("Vertical position"));
        left.Children.Add(Slider(0, 100, cur.PosY, v => { cur.PosY = v; Preview(); }));
        var mirror = new CheckBox { Content = "Mirror (flip left to right)", IsChecked = cur.Mirror, Margin = new Thickness(0, 0, 0, 8) };
        mirror.Checked += (_, _) => { cur.Mirror = true; Preview(); };
        mirror.Unchecked += (_, _) => { cur.Mirror = false; Preview(); };
        left.Children.Add(mirror);

        // ---- right: look and title
        right.Children.Add(Label("Darken"));
        right.Children.Add(Slider(0, 90, cur.Overlay, v => { cur.Overlay = v; Preview(); }));
        right.Children.Add(Label("Shade under the title"));
        right.Children.Add(Slider(0, 100, cur.Gradient, v => { cur.Gradient = v; Preview(); }));
        right.Children.Add(Label("Blur"));
        right.Children.Add(Slider(0, 30, cur.Blur, v => { cur.Blur = v; Preview(); }));
        var show = new CheckBox { Content = "Show the title on the image", IsChecked = cur.ShowTitle, Margin = new Thickness(0, 4, 0, 10) };
        show.Checked += (_, _) => { cur.ShowTitle = true; Preview(); };
        show.Unchecked += (_, _) => { cur.ShowTitle = false; Preview(); };
        right.Children.Add(show);
        right.Children.Add(Label("Title across"));
        right.Children.Add(Seg([("left", "Left"), ("center", "Center"), ("right", "Right")], cur.TitleAlign, v => { cur.TitleAlign = v; Preview(); }));
        right.Children.Add(Label("Title up / down"));
        right.Children.Add(Seg([("top", "Top"), ("center", "Middle"), ("bottom", "Bottom")], cur.TitleV, v => { cur.TitleV = v; Preview(); }));

        var cols = new Grid();
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        cols.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(right, 1);
        cols.Children.Add(left);
        cols.Children.Add(right);
        var panel = new StackPanel();
        panel.Children.Add(cols);

        var pick = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var choose = new Button { Content = "Choose image…", Margin = new Thickness(0, 0, 8, 0) };
        Ui.SetIcon(choose, Glyph.Photo);
        choose.Click += async (_, _) =>
        {
            var rel = await ImagePicker.PickAsync(vm, "Backdrop image");
            if (rel is not null) vm.SetBackdrop(rel.Length == 0 ? null : rel);
        };
        pick.Children.Add(choose);
        var edit = new Button { Content = "Edit image…", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Crop, rotate or mirror the backdrop picture itself" };
        Ui.SetIcon(edit, Glyph.Edit);
        edit.Click += async (_, _) => await vm.EditHeroImageAsync();
        pick.Children.Add(edit);
        var reset = new Button { Content = "Reset framing", ToolTip = "Back to the default options (the image is kept)" };
        reset.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
        Action<bool>? close = null;
        reset.Click += (_, _) => { cur = new BackdropOptions(); Preview(); close?.Invoke(true); };
        pick.Children.Add(reset);
        panel.Children.Add(pick);

        var ok = await Dialogs.Show("Backdrop", panel, "Save", width: 760, subtitle: "Changes preview live on the page.", closer: x => close = x);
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
            var s = new Slider { Minimum = min, Maximum = max, Value = Math.Clamp(value, min, max), Margin = new Thickness(0, 0, 0, 12) };
            s.ValueChanged += (_, e) => changed(Math.Round(e.NewValue));
            return s;
        }
        static Border Seg((string Value, string Label)[] options, string selected, Action<string> changed)
        {
            var host = new Border { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
            host.SetResourceReference(FrameworkElement.StyleProperty, "SegmentHost");
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            var group = Guid.NewGuid().ToString("N");
            foreach (var (v, l) in options)
            {
                var rb = new RadioButton { Content = l, GroupName = group, IsChecked = v == selected };
                rb.SetResourceReference(FrameworkElement.StyleProperty, "Segment");
                rb.Checked += (_, _) => changed(v);
                sp.Children.Add(rb);
            }
            host.Child = sp;
            return host;
        }
        static FrameworkElement ColorRow(string value, Action<string> changed)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            foreach (var hex in new[] { "#000000", "#111827", "#1F2937", "#374151", "#6B7280", "#D1D5DB", "#FFFFFF", "#1E3A8A", "#14532D", "#7F1D1D", "#78350F", "#4C1D95" })
            {
                var b = new Border
                {
                    Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, BorderThickness = new Thickness(2),
                    Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)), ToolTip = hex,
                };
                b.SetResourceReference(Border.BorderBrushProperty, "B.Border");
                b.MouseLeftButtonUp += (_, _) => changed(hex);
                wrap.Children.Add(b);
            }
            var tb = new TextBox { Text = value, Width = 90, Margin = new Thickness(0, 0, 0, 6), ToolTip = "Any color as #RRGGBB" };
            tb.TextChanged += (_, _) => { if (Regex.IsMatch(tb.Text.Trim(), "^#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})$")) changed(tb.Text.Trim()); };
            wrap.Children.Add(tb);
            return wrap;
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

/// <summary>
/// Field sets of a profile (schema v4): named lists of custom fields. One is the default for catalogs that pick none
/// and whose category has no fields of its own.
/// </summary>
public static class FieldSetManager
{
    private static Library Lib => App.Lib;

    public static async Task<bool> ShowAsync(long profileId)
    {
        var changed = false;
        var list = new StackPanel();
        void Refresh()
        {
            list.Children.Clear();
            var sets = Lib.FieldSets.ForProfile(profileId);
            if (sets.Count == 0)
                list.Children.Add(Dialogs.Para("No field sets yet. A field set is a list of details a catalog can show (for example Name, Born, Country, Biography). Make as many as you like, pick a default, and switch a catalog to another set from its Details card."));
            foreach (var g in sets)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var n = new TextBlock { Text = g.IsDefault ? $"{g.Name}  ·  default" : g.Name, FontWeight = FontWeights.SemiBold };
                n.SetResourceReference(TextBlock.ForegroundProperty, g.IsDefault ? "B.Accent" : "B.Text");
                var defs = g.FieldDefs;
                var meta = new TextBlock
                {
                    Text = $"{defs.Count} fields: {LinkActions.Short(string.Join(", ", defs.Select(d => d.Label)), 70)} · {g.CatalogCount} catalogs chose it",
                    FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
                };
                meta.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
                text.Children.Add(n);
                text.Children.Add(meta);
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                actions.Children.Add(IconBtn(g.IsDefault ? Glyph.StarFill : Glyph.Star, g.IsDefault ? "The default (click to have no default)" : "Make it the default", () =>
                {
                    Lib.FieldSets.SetDefault(profileId, g.IsDefault ? null : g.Id); Refresh(); changed = true;
                }));
                actions.Children.Add(IconBtn(Glyph.Up, "Move up", () =>
                {
                    var ids = sets.Select(x => x.Id).ToList();
                    var i = ids.IndexOf(g.Id);
                    if (i <= 0) return;
                    (ids[i], ids[i - 1]) = (ids[i - 1], ids[i]);
                    Lib.FieldSets.Reorder(ids); Refresh(); changed = true;
                }));
                actions.Children.Add(IconBtn(Glyph.Edit, "Edit", async () => { if (await EditAsync(profileId, g)) { Refresh(); changed = true; } }));
                actions.Children.Add(IconBtn(Glyph.Copy, "Duplicate", () =>
                {
                    Lib.FieldSets.Create(profileId, g.Name + " copy", g.FieldDefs); Refresh(); changed = true;
                }));
                actions.Children.Add(IconBtn(Glyph.Delete, "Delete", async () =>
                {
                    if (!await Dialogs.Confirm($"Delete the field set “{g.Name}”?", "Catalogs that use it fall back to their category's fields or the default set. Values already typed are kept.")) return;
                    Lib.FieldSets.Delete(g.Id); Refresh(); changed = true;
                }));
                Grid.SetColumn(actions, 1);
                row.Children.Add(text);
                row.Children.Add(actions);
                list.Children.Add(row);
            }
            var add = new Button { Content = "New field set", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
            Ui.SetIcon(add, Glyph.Add);
            add.Click += async (_, _) => { if (await EditAsync(profileId, null)) { Refresh(); changed = true; } };
            list.Children.Add(add);
        }
        Refresh();
        await Dialogs.Show("Field sets", list, "Done", null, width: 640);
        return changed;
    }

    private sealed class FieldRowEdit
    {
        public string? Key;
        public required TextBox Label;
        public required ComboBox Type;
        public required TextBox Options;
        public required CheckBox Wide;
        public required Grid Row;
    }

    /// <summary>Create (<paramref name="set"/> null) or edit a field set: its name and any number of fields.</summary>
    public static async Task<bool> EditAsync(long profileId, FieldSet? set)
    {
        var name = new TextBox { Text = set?.Name ?? "", Margin = new Thickness(0, 0, 0, 14) };
        Ui.SetPlaceholder(name, "e.g. Person, Film, Course");
        var rows = new List<FieldRowEdit>();
        var host = new StackPanel();
        var makeDefault = new CheckBox { Content = "Make it the default for catalogs that choose no set", IsChecked = set?.IsDefault ?? false, Margin = new Thickness(0, 10, 0, 0) };

        void Layout()
        {
            host.Children.Clear();
            foreach (var r in rows) host.Children.Add(r.Row);
        }
        void Add(FieldDef? d)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            foreach (var w in new[] { 1.4, 0, 1.2, 0, 0, 0, 0 })
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w, GridUnitType.Star) : GridLength.Auto });
            var label = new TextBox { Text = d?.Label ?? "", Margin = new Thickness(0, 0, 6, 0) };
            Ui.SetPlaceholder(label, "Field name");
            var type = new ComboBox { Width = 112, Margin = new Thickness(0, 0, 6, 0) };
            foreach (var (id, l) in FieldDef.Types)
            {
                var item = new ComboBoxItem { Content = l, Tag = id };
                type.Items.Add(item);
                if (id == (d?.Type ?? "text")) type.SelectedItem = item;
            }
            if (type.SelectedIndex < 0) type.SelectedIndex = 0;
            var options = new TextBox { Text = string.Join(", ", d?.Options ?? []), Margin = new Thickness(0, 0, 6, 0) };
            Ui.SetPlaceholder(options, "Choices: a, b, c");
            void Sync() => options.Visibility = (type.SelectedItem as ComboBoxItem)?.Tag as string == "choice" ? Visibility.Visible : Visibility.Hidden;
            type.SelectionChanged += (_, _) => Sync();
            Sync();
            var wide = new CheckBox { Content = "Wide", IsChecked = d?.Wide ?? d?.Type == "longtext", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
                ToolTip = "Show the value under its name across the whole card (good for long text)" };
            var e = new FieldRowEdit { Key = d?.Key, Label = label, Type = type, Options = options, Wide = wide, Row = row };
            var up = IconBtn(Glyph.Up, "Move up", () => { var i = rows.IndexOf(e); if (i > 0) { (rows[i], rows[i - 1]) = (rows[i - 1], rows[i]); Layout(); } });
            var down = IconBtn(Glyph.Down, "Move down", () => { var i = rows.IndexOf(e); if (i < rows.Count - 1) { (rows[i], rows[i + 1]) = (rows[i + 1], rows[i]); Layout(); } });
            var del = IconBtn(Glyph.Delete, "Remove the field (values typed in catalogs are kept)", () => { rows.Remove(e); Layout(); });
            var items = new UIElement[] { label, type, options, wide, up, down, del };
            for (var i = 0; i < items.Length; i++) { Grid.SetColumn(items[i], i); row.Children.Add(items[i]); }
            rows.Add(e);
        }
        foreach (var d in set?.FieldDefs ?? []) Add(d);
        if (rows.Count == 0) { Add(null); Add(null); Add(null); }
        Layout();

        var panel = new StackPanel();
        panel.Children.Add(Caption("Name"));
        panel.Children.Add(name);
        panel.Children.Add(Caption("Fields"));
        panel.Children.Add(new ScrollViewer { Content = host, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var addBtn = new Button { Content = "Add field", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
        Ui.SetIcon(addBtn, Glyph.Add);
        addBtn.Click += (_, _) => { Add(null); Layout(); rows[^1].Label.Focus(); };
        panel.Children.Add(addBtn);
        panel.Children.Add(makeDefault);

        if (!await Dialogs.Show(set is null ? "New field set" : "Edit field set", panel, "Save", width: 720,
                validate: () => name.Text.Trim().Length > 0)) return false;
        var defs = new List<FieldDef>();
        foreach (var r in rows)
        {
            var label = r.Label.Text.Trim();
            if (label.Length == 0) continue;
            var key = r.Key ?? Slug(label);
            for (var n = 2; defs.Any(x => x.Key == key); n++) key = $"{Slug(label)}_{n}";
            var type = (r.Type.SelectedItem as ComboBoxItem)?.Tag as string ?? "text";
            defs.Add(new FieldDef
            {
                Key = key, Label = label, Type = type, Wide = r.Wide.IsChecked == true,
                Options = type == "choice" ? r.Options.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : null,
            });
        }
        long id;
        if (set is null) id = Lib.FieldSets.Create(profileId, name.Text, defs, makeDefault.IsChecked == true);
        else { Lib.FieldSets.Update(set.Id, name.Text, defs); id = set.Id; }
        if (makeDefault.IsChecked == true) Lib.FieldSets.SetDefault(profileId, id);
        else if (set?.IsDefault == true) Lib.FieldSets.SetDefault(profileId, null);
        return true;
    }

    public static string Slug(string s)
    {
        var slug = Regex.Replace(s.Trim().ToLowerInvariant(), @"[^\p{L}\p{N}]+", "_").Trim('_');
        return slug.Length == 0 ? "field" : slug;
    }

    private static TextBlock Caption(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) };
        t.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        return t;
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
