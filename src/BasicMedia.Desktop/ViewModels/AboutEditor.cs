using System.Windows;
using System.Windows.Controls;
using BasicMedia.Core;
using BasicMedia.Core.Data;
using BasicMedia.Core.Models;
using BasicMedia.Desktop.Controls;
using BasicMedia.Desktop.Infrastructure;

namespace BasicMedia.Desktop.ViewModels;

/// <summary>
/// The dialogs of a catalog's About: edit the description and the pieces, add a piece, arrange the catalog's own
/// pieces, make pieces of a description's "Label: value" lines (one catalog, or every catalog of a profile), and save
/// a catalog's pieces as a set. Values live in <c>catalogs.fields</c> by key; own pieces in <c>catalogs.own_fields</c>.
/// </summary>
public static class AboutEditor
{
    private static Library Lib => App.Lib;
    private static ShellVM Shell => ShellVM.Instance;
    private static string Norm(string? s) => FieldTemplates.Norm(s);

    // ---- edit -------------------------------------------------------------------------------------------

    /// <summary>The description, every piece's value, and new pieces typed as "Name: value" lines.</summary>
    public static async Task<bool> EditAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var eff = Lib.FieldSets.Effective(c);
        var pieces = Lib.FieldSets.Pieces(c, eff);
        var values = c.FieldValues;
        var hasOwn = pieces.Any(p => p.Own);
        var f = new Form();
        f.Note(eff.Source switch
        {
            "set" or "default" => $"The pieces of the set “{eff.Set!.Name}”{(hasOwn ? ", then this catalog's own" : "")}. Empty pieces don't show on the page.",
            "category" => $"The pieces of this catalog's category{(hasOwn ? ", then this catalog's own" : "")}. Empty pieces don't show on the page.",
            _ => hasOwn ? "This catalog's own pieces. A piece of its own goes when its value is emptied."
                : "No set yet: choose one with the set button on the About card, or type pieces below.",
        });
        var desc = f.Text("Description", c.Description, "Any text: it shows under the facts", multiline: true);
        if (pieces.Count > 0) f.Heading("Pieces");
        var getters = new List<(string Key, Func<string?> Get)>();
        foreach (var (d, own) in pieces)
            getters.Add((d.Key, Input(f, d, values.GetValueOrDefault(d.Key), own ? "This catalog only" : null)));
        var known = Lib.FieldSets.KnownLabels(c.ProfileId);
        var loose = values.Where(kv => kv.Value.Trim().Length > 0 && pieces.All(p => !p.Def.Key.Equals(kv.Key, StringComparison.OrdinalIgnoreCase))).ToList();
        if (loose.Count > 0) f.Heading("Kept from another set");
        foreach (var (k, v) in loose)
            getters.Add((k, f.Text(known.GetValueOrDefault(k) ?? k, v, multiline: v.Contains('\n'), hint: "Not a piece of this catalog's set. Empty it to remove it.")));
        var more = f.Text("Add pieces", "", "Name: value — one per line", multiline: true,
            hint: "Each new name becomes a piece of this catalog. Paste a list such as “Born: 12 April 1985” to add many at once.");
        if (!await Dialogs.Show("Edit the About", f.Panel, "Save", width: 660)) return false;

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, get) in getters)
            if (get()?.Trim() is { Length: > 0 } v) map[k] = v;
        var ownDefs = c.OwnFieldDefs;
        var added = AddLines(more(), pieces.Select(p => p.Def).Concat(ownDefs).ToList(), loose.Select(kv => kv.Key).ToList(), known, map, ownDefs);
        ownDefs = ownDefs.Where(d => map.ContainsKey(d.Key)).ToList(); // a catalog's own piece lives while it has a value
        var text = desc().Trim();
        Lib.Catalogs.SetAbout([new AboutState
        {
            Id = id, Description = text.Length == 0 ? null : desc().TrimEnd(), Fields = Json.Write(map), OwnFields = Json.Write(ownDefs), FieldSetId = c.FieldSetId,
        }]);
        if (added > 0) Shell.Toast(added == 1 ? "Saved, with a new piece" : $"Saved, with {added} new pieces", "ok");
        return true;
    }

    /// <summary>
    /// "Name: value" lines into <paramref name="map"/>: a name of a piece (or a kept value) fills it; a new name becomes a
    /// piece in <paramref name="ownDefs"/>. Returns how many pieces were made.
    /// </summary>
    private static int AddLines(string text, IReadOnlyList<FieldDef> defs, IReadOnlyList<string> looseKeys, IReadOnlyDictionary<string, string> known,
        Dictionary<string, string> map, List<FieldDef> ownDefs)
    {
        var made = 0;
        foreach (var line in text.Split('\n'))
        {
            if (AboutSplitter.Match(line) is not { Value.Length: > 0 } m) continue;
            var n = Norm(m.Label);
            var key = defs.Concat(ownDefs).FirstOrDefault(d => Norm(d.Label) == n || Norm(d.Key) == n)?.Key
                      ?? looseKeys.FirstOrDefault(k => Norm(k) == n || Norm(known.GetValueOrDefault(k)) == n);
            if (key is null)
            {
                key = FieldTemplates.NewKey(m.Label, defs.Select(d => d.Key).Concat(ownDefs.Select(d => d.Key)).Concat(map.Keys));
                var type = FieldTemplates.GuessType(m.Label, m.Value);
                ownDefs.Add(new FieldDef { Key = key, Label = m.Label, Type = type, Wide = type == "longtext" });
                made++;
            }
            map[key] = m.Value;
        }
        return made;
    }

    /// <summary>The input for one piece, by its kind.</summary>
    private static Func<string?> Input(Form f, FieldDef d, string? v, string? hint = null)
    {
        var label = string.IsNullOrWhiteSpace(d.Label) ? d.Key : d.Label;
        switch (d.Type)
        {
            case "longtext":
                return f.Text(label, v, d.Placeholder, multiline: true, hint: hint);
            case "choice":
            {
                var opts = (d.Options ?? []).ToList();
                if (v is { Length: > 0 } && !opts.Contains(v)) opts.Add(v);
                return f.Combo(label, new[] { ("", "–") }.Concat(opts.Select(o => (o, o))), v ?? "", hint);
            }
            case "country":
            {
                var cb = CountryBox(v);
                f.Add(label, cb, hint);
                return () => cb.Text;
            }
            case "date":
                return f.Text(label, v, d.Placeholder ?? "e.g. 1985-04-12, 12.04.1985 or 1985", hint: hint);
            case "birthdate":
                return f.Text(label, v, d.Placeholder ?? "e.g. 12 April 1985 (the page shows the age)", hint: hint);
            case "number":
                return f.Text(label, v, d.Placeholder ?? "a number", hint: hint);
            case "url":
                return f.Text(label, v, d.Placeholder ?? "https://…", hint: hint);
            default:
                return f.Text(label, v, d.Placeholder, multiline: v?.Contains('\n') == true, hint: hint);
        }
    }

    /// <summary>A box to type a country in, with the list's names as suggestions.</summary>
    private static ComboBox CountryBox(string? value)
    {
        var cb = new ComboBox { IsEditable = true, IsTextSearchEnabled = true, StaysOpenOnEdit = true, HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 280 };
        foreach (var n in Countries.All) cb.Items.Add(n);
        cb.Text = value ?? "";
        return cb;
    }

    // ---- add one piece ----------------------------------------------------------------------------------------

    /// <summary>The kind a piece called <paramref name="label"/> most likely is (the Add dialog's first guess).</summary>
    public static string KindFor(string label) => Norm(label) switch
    {
        "born" or "birthday" or "birthdate" or "dateofbirth" or "dob" => "birthdate",
        "country" or "countryoforigin" => "country",
        "website" or "site" or "homepage" or "link" or "url" or "web" => "url",
        "biography" or "bio" or "about" or "notes" or "trivia" or "summary" or "plot" or "synopsis" or "history" or "career" or "description" => "longtext",
        "year" or "seasons" or "episodes" => "number",
        _ => "text",
    };

    /// <summary>Add one piece with its value: to this catalog, or to its set (then every catalog with the set has it).</summary>
    public static async Task<bool> AddPieceAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var eff = Lib.FieldSets.Effective(c);
        var pieces = Lib.FieldSets.Pieces(c, eff);

        var panel = new StackPanel();
        var name = new TextBox();
        Ui.SetPlaceholder(name, "e.g. Born, Country, Height, Biography");
        panel.Children.Add(Labelled("Name", name));
        var kind = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var (tid, l) in FieldDef.Types) kind.Items.Add(new ComboBoxItem { Content = l, Tag = tid });
        kind.SelectedIndex = 0;
        panel.Children.Add(Labelled("Kind", kind));
        var options = new TextBox();
        Ui.SetPlaceholder(options, "a, b, c");
        var optionsRow = Labelled("Choices", options);
        panel.Children.Add(optionsRow);
        var valueHost = new ContentControl { Focusable = false };
        panel.Children.Add(Labelled("Value", valueHost));
        var line = new TextBox();
        var area = new TextBox();
        area.SetResourceReference(FrameworkElement.StyleProperty, "TextArea");
        area.MinHeight = 110;
        area.MaxHeight = 260;
        var country = CountryBox("");
        CheckBox? toSet = null;
        if (eff.Set is { } set)
        {
            toSet = new CheckBox { Content = $"Add it to the set “{set.Name}”: every catalog with the set gets the piece", Margin = new Thickness(0, 4, 0, 0) };
            panel.Children.Add(toSet);
        }
        var touched = false;
        string Kind() => (kind.SelectedItem as ComboBoxItem)?.Tag as string ?? "text";
        string Value() => Kind() switch { "longtext" => area.Text, "country" => country.Text, _ => line.Text };
        void Sync()
        {
            var k = Kind();
            var keep = Value();
            valueHost.Content = k switch { "longtext" => area, "country" => country, _ => line };
            if (k == "longtext") area.Text = keep;
            else if (k == "country") country.Text = keep;
            else line.Text = keep;
            optionsRow.Visibility = k == "choice" ? Visibility.Visible : Visibility.Collapsed;
            Ui.SetPlaceholder(line, k switch
            {
                "birthdate" => "e.g. 12 April 1985 (the page shows the age)", "date" => "e.g. 1985-04-12, 12.04.1985 or 1985",
                "url" => "https://…", "number" => "a number", _ => "",
            });
        }
        var syncing = false;
        kind.SelectionChanged += (_, _) => { if (!syncing) touched = true; Sync(); };
        name.TextChanged += (_, _) =>
        {
            if (touched) return;
            var want = KindFor(name.Text);
            syncing = true;
            kind.SelectedItem = kind.Items.Cast<ComboBoxItem>().First(i => (string)i.Tag == want);
            syncing = false;
        };
        Sync();

        bool Valid() => name.Text.Trim().Length > 0 && (Value().Trim().Length > 0 || toSet?.IsChecked == true);
        if (!await Dialogs.Show("Add a piece", panel, "Add", width: 520, validate: Valid,
                subtitle: "A fact such as Born or Country goes in the About's grid; long text such as a biography gets a heading of its own.")) return false;

        var label = name.Text.Trim();
        var type = Kind();
        var value = Value().Trim();
        var values = c.FieldValues;
        var own = c.OwnFieldDefs;
        var same = pieces.FirstOrDefault(p => Norm(p.Def.Label) == Norm(label) || Norm(p.Def.Key) == Norm(label));
        string what;
        if (same is not null)
        {
            if (value.Length > 0) values[same.Def.Key] = value;
            what = $"“{same.Def.Label}” is already a piece: its value was set";
        }
        else
        {
            var def = new FieldDef
            {
                Key = FieldTemplates.NewKey(label, pieces.Select(p => p.Def.Key).Concat(values.Keys)), Label = label, Type = type, Wide = type == "longtext",
                Options = type == "choice" ? options.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : null,
            };
            if (toSet?.IsChecked == true && eff.Set is { } s)
            {
                Lib.FieldSets.Update(s.Id, s.Name, [.. s.FieldDefs, def]);
                what = $"“{label}” added to the set “{s.Name}”";
            }
            else
            {
                own.Add(def);
                what = $"“{label}” added";
            }
            if (value.Length > 0) values[def.Key] = value;
        }
        Lib.Catalogs.SetAbout([new AboutState { Id = id, Description = c.Description, Fields = Json.Write(values), OwnFields = Json.Write(own), FieldSetId = c.FieldSetId }]);
        Shell.Toast(what, "ok");
        return true;
    }

    // ---- arrange and remove the catalog's own pieces ------------------------------------------------------------

    public static async Task<bool> ArrangeAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var own = c.OwnFieldDefs;
        if (own.Count == 0)
        {
            await Dialogs.Info("No pieces of its own", "This catalog shows only its set's pieces. Add one of its own with + on the About card; arrange a set's pieces in About sets.");
            return false;
        }
        var rows = new PieceRows(own, allowAdd: false);
        var panel = new StackPanel();
        panel.Children.Add(Dialogs.Para("Rename, change the kind, reorder or remove this catalog's own pieces. A removed piece takes its value with it."));
        panel.Children.Add(new Border { Height = 12 });
        panel.Children.Add(rows.Panel);
        if (!await Dialogs.Show("This catalog's own pieces", panel, "Save", width: 720)) return false;
        var defs = rows.Result(c.OwnFieldDefs.Select(d => d.Key).Concat(Lib.FieldSets.Effective(c).Defs.Select(d => d.Key)));
        var values = c.FieldValues;
        foreach (var gone in own.Where(o => defs.All(d => d.Key != o.Key))) values.Remove(gone.Key);
        Lib.Catalogs.SetAbout([new AboutState { Id = id, Description = c.Description, Fields = Json.Write(values), OwnFields = Json.Write(defs), FieldSetId = c.FieldSetId }]);
        return true;
    }

    /// <summary>
    /// The piece menu's Remove: a piece of the catalog's own (or a value kept from another set) goes with its value;
    /// a set's piece only loses its value here (the set keeps it). Can be undone.
    /// </summary>
    public static Task<bool> RemovePieceAsync(long id, string key)
    {
        if (Lib.Catalogs.AboutOf([id]).FirstOrDefault() is not { } before) return Task.FromResult(false);
        var values = Json.ReadStringMap(before.Fields);
        var own = Json.Read<List<FieldDef>>(before.OwnFields) ?? [];
        values.Remove(key);
        own.RemoveAll(d => d.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        Lib.Catalogs.SetAbout([before with { Fields = Json.Write(values), OwnFields = Json.Write(own) }]);
        Shell.Toast("Removed", "ok", "Undo", async () =>
        {
            Lib.Catalogs.SetAbout([before]);
            if (Shell.Page is CatalogVM vm && vm.Id == id) await vm.ActivateAsync();
        });
        return Task.FromResult(true);
    }

    // ---- make a set -------------------------------------------------------------------------------------------

    /// <summary>A new set with this catalog's pieces (its set's and its own); the catalog can switch to it.</summary>
    public static async Task<bool> SaveAsSetAsync(long id)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null) return false;
        var pieces = Lib.FieldSets.Pieces(c);
        if (pieces.Count == 0)
        {
            await Dialogs.Info("No pieces yet", "Add pieces to this catalog first (+ on the About card), then save them as a set to use for other catalogs.");
            return false;
        }
        var sets = Lib.FieldSets.ForProfile(c.ProfileId);
        var f = new Form();
        f.Note($"{pieces.Count} pieces: {LinkActions.Short(string.Join(", ", pieces.Select(p => p.Def.Label)), 160)}.");
        var name = f.Text("Name", FreeName("New set", sets), "e.g. Person, Film, Course");
        var use = f.Check("Use it for this catalog (its own pieces move into the set)", true);
        var def = f.Check("Make it the default set (catalogs without a set show it)", sets.All(s => !s.IsDefault));
        if (!await Dialogs.Show("Save the pieces as a set", f.Panel, "Save", width: 520, validate: () => name().Trim().Length > 0)) return false;
        var setId = Lib.FieldSets.Create(c.ProfileId, FreeName(name().Trim(), sets), pieces.Select(p => FieldTemplates.Clone(p.Def)).ToList(), def());
        if (use())
            Lib.Catalogs.SetAbout([new AboutState { Id = id, Description = c.Description, Fields = c.Fields, OwnFields = "[]", FieldSetId = setId }]);
        Shell.Toast($"Set “{Lib.FieldSets.Get(setId)?.Name}” saved", "ok");
        return true;
    }

    /// <summary><paramref name="name"/>, or "name 2", "name 3"… if a set of the profile has it.</summary>
    internal static string FreeName(string name, IReadOnlyList<FieldSet> sets)
    {
        var n = name;
        for (var i = 2; sets.Any(s => s.Name.Equals(n, StringComparison.OrdinalIgnoreCase)); i++) n = $"{name} {i}";
        return n;
    }

    // ---- make pieces of a description ---------------------------------------------------------------------------

    /// <summary>
    /// Moves the chosen pieces of a description into the catalog's pieces: a name of a piece of <paramref name="setDefs"/>
    /// (or of the catalog's own) fills it, a new name becomes a piece of its own. A piece already holding another
    /// value is left alone, its line too. Several lines of one name are joined.
    /// </summary>
    private static (AboutState State, int Moved, int Kept) Move(AboutState s, IReadOnlyList<FieldDef> setDefs, SplitResult r, Func<SplitPiece, bool> take, bool takeOut)
    {
        var values = Json.ReadStringMap(s.Fields);
        var own = Json.Read<List<FieldDef>>(s.OwnFields) ?? [];
        var taken = new List<SplitPiece>();
        int moved = 0, kept = 0;
        foreach (var g in r.Pieces.Where(take).GroupBy(p => Norm(p.Label)))
        {
            var first = g.First();
            var value = string.Join("\n", g.Select(p => p.Value)).Trim();
            var n = Norm(first.Label);
            var def = setDefs.FirstOrDefault(d => Norm(d.Label) == n || Norm(d.Key) == n) ?? own.FirstOrDefault(d => Norm(d.Label) == n || Norm(d.Key) == n);
            var key = def?.Key ?? FieldTemplates.NewKey(first.Label, setDefs.Select(d => d.Key).Concat(own.Select(d => d.Key)).Concat(values.Keys));
            if (values.TryGetValue(key, out var cur) && cur.Trim().Length > 0 && cur.Trim() != value) { kept += g.Count(); continue; }
            if (def is null)
            {
                var type = FieldTemplates.GuessType(first.Label, value, first.IsBlock);
                own.Add(new FieldDef { Key = key, Label = first.Label, Type = type, Wide = type == "longtext" });
            }
            values[key] = value;
            taken.AddRange(g);
            moved += g.Count();
        }
        var desc = takeOut && taken.Count > 0 ? r.Rest(taken) : s.Description;
        if (desc is not null && desc.Trim().Length == 0) desc = null;
        return (s with { Description = desc, Fields = Json.Write(values), OwnFields = Json.Write(own) }, moved, kept);
    }

    /// <summary>Make pieces of this catalog's description: its "Label: value" lines and "Heading:" sections, chosen one by one.</summary>
    public static async Task<bool> SplitAsync(long id, Func<Task> reload)
    {
        var c = Lib.Catalogs.Get(id);
        if (c is null || Lib.Catalogs.AboutOf([id]).FirstOrDefault() is not { } before) return false;
        var r = AboutSplitter.Parse(c.Description);
        if (r.Pieces.Count == 0)
        {
            await Dialogs.Info("Nothing to make pieces of", "The description has no “Label: value” lines (such as “Born: 12 April 1985”) and no “Heading:” lines with text under them.");
            return false;
        }
        var eff = Lib.FieldSets.Effective(c);
        var defs = eff.Defs;
        var own = c.OwnFieldDefs;
        var values = c.FieldValues;
        var panel = new StackPanel();
        panel.Children.Add(Dialogs.Para(eff.Set is { } set
            ? $"Tick what to make pieces of. A name the set “{set.Name}” has fills that piece; any other becomes a piece of this catalog."
            : "Tick what to make pieces of. Each becomes a piece of this catalog; save them as a set later to use for others."));
        var list = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var checks = new List<(CheckBox Box, SplitPiece Piece)>();
        foreach (var p in r.Pieces)
        {
            var n = Norm(p.Label);
            var target = defs.FirstOrDefault(d => Norm(d.Label) == n || Norm(d.Key) == n) ?? own.FirstOrDefault(d => Norm(d.Label) == n || Norm(d.Key) == n);
            var filled = target is not null && values.GetValueOrDefault(target.Key) is { Length: > 0 } cur && cur.Trim() != p.Value.Trim();
            var where = filled ? $"“{target!.Label}” already has another value: left as it is"
                : target is not null ? $"fills “{target.Label}”" : p.IsBlock ? "a new block" : "a new piece";
            var box = new CheckBox { IsChecked = !filled, IsEnabled = !filled, Margin = new Thickness(0, 0, 0, 8), Content = PieceLine(p, where) };
            checks.Add((box, p));
            list.Children.Add(box);
        }
        panel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 380, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var takeOut = new CheckBox { Content = "Take those lines out of the description", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
        panel.Children.Add(takeOut);
        if (!await Dialogs.Show("Make pieces of the description", panel, "Make pieces", width: 680,
                validate: () => checks.Any(x => x.Box.IsChecked == true))) return false;

        var chosen = checks.Where(x => x.Box.IsChecked == true).Select(x => x.Piece).ToHashSet();
        var (after, moved, _) = Move(before, defs, r, chosen.Contains, takeOut.IsChecked == true);
        if (moved == 0) return false;
        Lib.Catalogs.SetAbout([after]);
        Shell.Toast(moved == 1 ? "Made 1 piece" : $"Made {moved} pieces", "ok", "Undo", async () =>
        {
            Lib.Catalogs.SetAbout([before]);
            await reload();
        });
        return true;
    }

    /// <summary>A check box's text: the name, the value's start, and where it goes.</summary>
    private static UIElement PieceLine(SplitPiece p, string where)
    {
        var sp = new StackPanel();
        var head = new TextBlock { TextWrapping = TextWrapping.Wrap };
        head.Inlines.Add(new System.Windows.Documents.Run(p.Label) { FontWeight = FontWeights.SemiBold });
        var first = p.Value.Split('\n')[0];
        var more = p.IsBlock ? $"  ({LinkActions.Count(p.Value.Split('\n').Count(l => l.Trim().Length > 0), "line", "lines")})" : "";
        head.Inlines.Add(new System.Windows.Documents.Run("  " + LinkActions.Short(first, 90) + more));
        head.SetResourceReference(TextBlock.ForegroundProperty, "B.Text");
        var note = new TextBlock { Text = where, FontSize = 11, Margin = new Thickness(0, 1, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "B.TextMute");
        sp.Children.Add(head);
        sp.Children.Add(note);
        return sp;
    }

    /// <summary>
    /// Every catalog of a profile at once: the names found across the descriptions, ticked or not, become pieces —
    /// those of a new set if wanted, used by the catalogs they came from. A backup comes first; Undo puts all back.
    /// </summary>
    public static async Task<bool> SplitAllAsync(long profileId)
    {
        var cards = Lib.Catalogs.Cards(profileId);
        var states = Lib.Catalogs.AboutOf(cards.Select(k => k.Id).ToList());
        var found = states.Select(s => (State: s, Split: AboutSplitter.Parse(s.Description))).Where(x => x.Split.Pieces.Count > 0).ToList();
        if (found.Count == 0)
        {
            await Dialogs.Info("Nothing to make pieces of", "No catalog of this profile has “Label: value” lines (such as “Born: 12 April 1985”) or “Heading:” sections in its description.");
            return false;
        }
        // each name: how many catalogs have it, where it usually sits, whether it is mostly a block, the kind its values suggest
        var names = found.SelectMany(x => x.Split.Pieces.Select(p => (x.State.Id, Piece: p, Pos: (double)p.Line / Math.Max(1, x.Split.Lines.Length))))
            .GroupBy(t => Norm(t.Piece.Label))
            .Select(g => new
            {
                Norm = g.Key,
                Label = g.GroupBy(t => t.Piece.Label).OrderByDescending(x => x.Count()).First().Key,
                Catalogs = g.Select(t => t.Id).Distinct().Count(),
                Pos = g.Average(t => t.Pos),
                Block = g.Count(t => t.Piece.IsBlock) * 2 > g.Count(),
                Type = g.Select(t => FieldTemplates.GuessType(t.Piece.Label, t.Piece.Value, t.Piece.IsBlock)).GroupBy(x => x).OrderByDescending(x => x.Count()).First().Key,
            })
            .OrderByDescending(x => x.Catalogs).ThenBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase).ToList();
        var facts = found.Sum(x => x.Split.Pieces.Count(p => !p.IsBlock));
        var blocks = found.Sum(x => x.Split.Pieces.Count(p => p.IsBlock));
        var sets = Lib.FieldSets.ForProfile(profileId);

        var panel = new StackPanel();
        panel.Children.Add(Dialogs.Para($"{found.Count:N0} of {cards.Count:N0} catalogs have pieces in their description: {LinkActions.Count(facts, "“Label: value” line", "“Label: value” lines")}"
                                        + (blocks > 0 ? $" and {LinkActions.Count(blocks, "“Heading:” section", "“Heading:” sections")}" : "")
                                        + $", under {LinkActions.Count(names.Count, "name", "names")}. Tick the names to make pieces of; a name only one catalog has starts unticked."));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 6) };
        var wrap = new WrapPanel();
        var checks = new List<(CheckBox Box, string Norm)>();
        foreach (var n in names)
        {
            var box = new CheckBox
            {
                Width = 300, Margin = new Thickness(0, 0, 8, 6), IsChecked = n.Catalogs >= 2 || found.Count == 1,
                Content = $"{n.Label}{(n.Block ? " (section)" : "")}  ·  {LinkActions.Count(n.Catalogs, "catalog", "catalogs")}",
                ToolTip = n.Label,
            };
            checks.Add((box, n.Norm));
            wrap.Children.Add(box);
        }
        tools.Children.Add(SmallButton("Tick all", () => checks.ForEach(x => x.Box.IsChecked = true)));
        tools.Children.Add(SmallButton("Untick all", () => checks.ForEach(x => x.Box.IsChecked = false)));
        panel.Children.Add(tools);
        panel.Children.Add(new ScrollViewer { Content = wrap, MaxHeight = 300, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        var person = names.Any(n => n.Type == "birthdate");
        var makeSet = new CheckBox { Content = "Make a set of the ticked names, called:", IsChecked = true, Margin = new Thickness(0, 14, 0, 6) };
        var setName = new TextBox { Text = FreeName(person ? "Person" : "From descriptions", sets), Margin = new Thickness(24, 0, 0, 6) };
        var useIt = new CheckBox { Content = "Use it for the catalogs the pieces come from (those without a set of their own)", IsChecked = true, Margin = new Thickness(24, 0, 0, 4) };
        var asDefault = new CheckBox { Content = "Make it the default set: new catalogs show its pieces", IsChecked = sets.All(s => !s.IsDefault), Margin = new Thickness(24, 0, 0, 4) };
        makeSet.Checked += (_, _) => { setName.IsEnabled = useIt.IsEnabled = asDefault.IsEnabled = true; };
        makeSet.Unchecked += (_, _) => { setName.IsEnabled = useIt.IsEnabled = asDefault.IsEnabled = false; };
        var takeOut = new CheckBox { Content = "Take the lines made into pieces out of the descriptions", IsChecked = true, Margin = new Thickness(0, 10, 0, 0) };
        foreach (var el in new UIElement[] { makeSet, setName, useIt, asDefault, takeOut }) panel.Children.Add(el);
        var note = Dialogs.Para("A backup of the library is made first, and Undo on the message afterwards puts every catalog back. A piece that already has another value is left alone, with its line.");
        note.Margin = new Thickness(0, 12, 0, 0);
        panel.Children.Add(note);
        if (!await Dialogs.Show("Make pieces of the descriptions", panel, $"Make pieces", width: 720,
                validate: () => checks.Any(x => x.Box.IsChecked == true) && (makeSet.IsChecked != true || setName.Text.Trim().Length > 0))) return false;

        var ticked = checks.Where(x => x.Box.IsChecked == true).Select(x => x.Norm).ToHashSet();
        // the dialog's choices, read on the UI thread before the work starts
        bool makeSetValue = makeSet.IsChecked == true, useItValue = useIt.IsChecked == true, asDefaultValue = asDefault.IsChecked == true,
            takeOutValue = takeOut.IsChecked == true;
        var setNameValue = setName.Text.Trim();
        try
        {
            var result = await Task.Run(() =>
            {
                Lib.FileRefs.Backup("before-making-pieces", keep: 5);
                var oldDefault = Lib.FieldSets.Default(profileId)?.Id;
                long? setId = null;
                List<FieldDef> setDefs = [];
                if (makeSetValue)
                {
                    var keys = new List<string>();
                    foreach (var n in names.Where(n => ticked.Contains(n.Norm)).OrderBy(n => n.Pos))
                    {
                        var key = FieldTemplates.NewKey(n.Label, keys);
                        keys.Add(key);
                        var type = n.Block ? "longtext" : n.Type;
                        setDefs.Add(new FieldDef { Key = key, Label = n.Label, Type = type, Wide = type == "longtext" });
                    }
                    setId = Lib.FieldSets.Create(profileId, FreeName(setNameValue, sets), setDefs, asDefaultValue);
                }
                var after = new List<AboutState>();
                var before = new List<AboutState>();
                int moved = 0, kept = 0;
                foreach (var (s, split) in found)
                {
                    var useNew = setId is not null && useItValue && s.FieldSetId is null;
                    var k = Lib.Catalogs.Get(s.Id);
                    if (k is null) continue;
                    var defs = useNew ? setDefs : Lib.FieldSets.Effective(k).Defs;
                    var (st, m, kk) = Move(s, defs, split, p => ticked.Contains(Norm(p.Label)), takeOutValue);
                    kept += kk;
                    if (m == 0 && !useNew) continue;
                    after.Add(useNew ? st with { FieldSetId = setId } : st);
                    before.Add(s);
                    moved += m;
                }
                Lib.Catalogs.SetAbout(after);
                return (before, after.Count, moved, kept, setId, oldDefault);
            });
            var (olds, count, movedN, keptN, newSet, prevDefault) = result;
            var msg = $"Made {LinkActions.Count(movedN, "piece", "pieces")} in {LinkActions.Count(count, "catalog", "catalogs")}"
                      + (newSet is not null ? $", with the set “{Lib.FieldSets.Get(newSet.Value)?.Name}”" : "")
                      + (keptN > 0 ? $"; {keptN:N0} lines left as they were (their piece had another value)" : "");
            Shell.Toast(msg, "ok", "Undo", async () =>
            {
                await Task.Run(() =>
                {
                    Lib.Catalogs.SetAbout(olds);
                    if (newSet is long sid)
                    {
                        Lib.FieldSets.Delete(sid);
                        Lib.FieldSets.SetDefault(profileId, prevDefault);
                    }
                });
                if (Shell.Page is CatalogVM vm) await vm.ActivateAsync();
                Shell.Toast("Put back as it was", "ok");
            });
            return true;
        }
        catch (Exception e)
        {
            App.Log(e);
            Shell.Toast($"Could not make the pieces: {e.Message}", "error");
            return false;
        }
    }

    private static Button SmallButton(string text, Action click)
    {
        var b = new Button { Content = text, Margin = new Thickness(0, 0, 8, 0), Padding = new Thickness(10, 4, 10, 4) };
        b.SetResourceReference(FrameworkElement.StyleProperty, "BtnGhost");
        b.Click += (_, _) => click();
        return b;
    }

    private static UIElement Labelled(string label, UIElement el)
    {
        var box = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        var l = new TextBlock { Text = label, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 5) };
        l.SetResourceReference(TextBlock.ForegroundProperty, "B.TextDim");
        box.Children.Add(l);
        box.Children.Add(el);
        return box;
    }
}

/// <summary>
/// Rows to edit a list of pieces: name, kind, choices, block, move and remove. Used for a set's pieces and for a
/// catalog's own. Keys stay with their rows, so values typed in catalogs follow a renamed piece.
/// </summary>
internal sealed class PieceRows
{
    private sealed class Row
    {
        public string? Key;
        public required TextBox Label;
        public required ComboBox Type;
        public required TextBox Options;
        public required CheckBox Block;
        public required Grid Grid;
        public FieldDef? From;
    }

    private readonly List<Row> _rows = [];
    private readonly StackPanel _host = new();
    public StackPanel Panel { get; } = new();

    public PieceRows(IEnumerable<FieldDef> defs, bool allowAdd = true, int blankRows = 0)
    {
        Panel.Children.Add(new ScrollViewer { Content = _host, MaxHeight = 420, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        if (allowAdd)
        {
            var add = new Button { Content = "Add a piece", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            Ui.SetIcon(add, Glyph.Add);
            add.Click += (_, _) => { Add(null); Layout(); _rows[^1].Label.Focus(); };
            Panel.Children.Add(add);
        }
        Load(defs, blankRows);
    }

    /// <summary>True while no row has a name (a template can replace them without losing anything typed).</summary>
    public bool IsBlank => _rows.All(r => r.Label.Text.Trim().Length == 0);

    /// <summary>Whether the rows are still exactly <paramref name="defs"/> (nothing edited since they were loaded).</summary>
    public bool Matches(IReadOnlyList<FieldDef> defs) =>
        _rows.Count == defs.Count && _rows.Zip(defs).All(x => x.First.Label.Text == x.Second.Label && (x.First.Type.SelectedItem as ComboBoxItem)?.Tag as string == x.Second.Type);

    public void Load(IEnumerable<FieldDef> defs, int blankRows = 0)
    {
        _rows.Clear();
        foreach (var d in defs) Add(d);
        for (var i = 0; i < blankRows; i++) Add(null);
        Layout();
    }

    private void Layout()
    {
        _host.Children.Clear();
        foreach (var r in _rows) _host.Children.Add(r.Grid);
    }

    private void Add(FieldDef? d)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        foreach (var w in new[] { 1.0, 0, 0, 0, 0, 0 })
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = w > 0 ? new GridLength(w, GridUnitType.Star) : GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var label = new TextBox { Text = d?.Label ?? "", Margin = new Thickness(0, 0, 6, 0) };
        Ui.SetPlaceholder(label, "Piece name");
        var type = new ComboBox { Width = 160, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var (id, l) in FieldDef.Types)
        {
            var item = new ComboBoxItem { Content = l, Tag = id };
            type.Items.Add(item);
            if (id == (d?.Type ?? "text")) type.SelectedItem = item;
        }
        if (type.SelectedIndex < 0) type.SelectedIndex = 0;
        var options = new TextBox { Text = string.Join(", ", d?.Options ?? []), Margin = new Thickness(0, 4, 10, 2) };
        Ui.SetPlaceholder(options, "The choices, with commas: a, b, c");
        var block = new CheckBox
        {
            Content = "Block", IsChecked = d?.IsBlock ?? false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0),
            ToolTip = "A heading with the text under it, across the About card (else a short fact in its grid)",
        };
        void Sync()
        {
            var t = (type.SelectedItem as ComboBoxItem)?.Tag as string;
            options.Visibility = t == "choice" ? Visibility.Visible : Visibility.Collapsed;
            if (t == "longtext") block.IsChecked = true;
        }
        type.SelectionChanged += (_, _) => Sync();
        Sync();
        var e = new Row { Key = d?.Key, Label = label, Type = type, Options = options, Block = block, Grid = row, From = d };
        var up = IconBtn(Glyph.Up, "Move up", () => { var i = _rows.IndexOf(e); if (i > 0) { (_rows[i], _rows[i - 1]) = (_rows[i - 1], _rows[i]); Layout(); } });
        var down = IconBtn(Glyph.Down, "Move down", () => { var i = _rows.IndexOf(e); if (i < _rows.Count - 1) { (_rows[i], _rows[i + 1]) = (_rows[i + 1], _rows[i]); Layout(); } });
        var del = IconBtn(Glyph.Delete, "Remove the piece", () => { _rows.Remove(e); Layout(); });
        var items = new UIElement[] { label, type, block, up, down, del };
        for (var i = 0; i < items.Length; i++) { Grid.SetColumn(items[i], i); row.Children.Add(items[i]); }
        Grid.SetRow(options, 1);
        Grid.SetColumnSpan(options, 2);
        row.Children.Add(options);
        _rows.Add(e);
    }

    /// <summary>The pieces as edited (rows without a name dropped). A new piece gets a key none of <paramref name="taken"/> has.</summary>
    public List<FieldDef> Result(IEnumerable<string>? taken = null)
    {
        var used = new List<string>(taken ?? []);
        var defs = new List<FieldDef>();
        foreach (var r in _rows)
        {
            var label = r.Label.Text.Trim();
            if (label.Length == 0) continue;
            var key = r.Key is { Length: > 0 } k && defs.All(x => x.Key != k) ? k : FieldTemplates.NewKey(label, used.Concat(defs.Select(x => x.Key)));
            var type = (r.Type.SelectedItem as ComboBoxItem)?.Tag as string ?? "text";
            defs.Add(new FieldDef
            {
                Key = key, Label = label, Type = type, Wide = r.Block.IsChecked == true,
                Options = type == "choice" ? r.Options.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : null,
                HideEmpty = r.From?.HideEmpty ?? true, Placeholder = r.From?.Placeholder,
            });
        }
        return defs;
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
