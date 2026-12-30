using System.IO;
using WenAudioBus.Core.Settings;
using WenAudioBus.Core.Theming;

namespace WenBusVerify;

/// <summary>
/// V3-T: the look — that both palettes are complete, that the choice is kept, and that switching
/// reaches what is already on screen.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why a second theme is a check and not a colour swap.</b> Before this, the windows held 56
/// literal colour values and nothing tied a shade to what it meant, so "make it light" had no place
/// to happen. The palette is only real if every window asks for a role, which is what
/// <c>V3-T-STA-001</c> reads the markup for: one forgotten literal is a black rectangle in the light
/// theme, and it would be found by a user rather than by us.
/// </para>
/// <para>
/// <b>Why "reaches what is already on screen" is separate.</b> XAML re-resolves a named role by
/// itself, but a view model holds a brush object, and an object keeps its colour. The colour of a
/// playing application's row is exactly such a brush, so the interesting half of a theme switch is
/// the half that code paints.
/// </para>
/// </remarks>
internal static class V3ThemeChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return BothPalettesNameTheSameRoles();
        yield return TheChoiceIsRememberedAndSanitised();
        yield return AColourAlreadyHandedOutChangesWithThePalette();
        yield return NoWindowPaintsItselfWithALiteralColour();
        yield return EveryRoleTheMarkupAsksForExists();
    }

    private static TestCase BothPalettesNameTheSameRoles() => new(
        "V3-T-MOD-001",
        "All palettes share the same roles, Dark and Light differ on every role, and WarmSlate/Midnight differ on surfaces",
        CaseKind.Model,
        "None.",
        "Walk Dark, Light, WarmSlate, and Midnight palettes, compare their role lists, and verify surface/semantic differentiation.",
        "All four name the same roles in the same order; every role differs between Dark and Light; and WarmSlate/Midnight differ from Dark and Light on neutral surfaces.",
        ctx =>
        {
            var dark = ThemePalette.Dark.Keys;
            var problems = new List<string>();

            foreach (var palette in ThemePalette.All.Skip(1))
            {
                if (!dark.SequenceEqual(palette.Keys, StringComparer.Ordinal))
                {
                    var missing = dark.Except(palette.Keys, StringComparer.Ordinal).ToList();
                    var extra = palette.Keys.Except(dark, StringComparer.Ordinal).ToList();
                    problems.Add($"roles differ for {palette.Name}: missing={string.Join(",", missing)}; "
                        + $"extra={string.Join(",", extra)}");
                }
            }

            var unchanged = new List<string>();
            foreach (var key in dark)
            {
                if (string.Equals(ThemePalette.Dark[key], ThemePalette.Light[key], StringComparison.OrdinalIgnoreCase))
                {
                    unchanged.Add(key);
                }
            }

            if (unchanged.Count > 0)
            {
                problems.Add($"identical in Dark and Light: {string.Join(",", unchanged)}");
            }

            foreach (var variant in new[] { ThemePalette.WarmSlate, ThemePalette.Midnight })
            {
                foreach (var surface in new[] { "ChromeBrush", "SurfaceBrush", "RecessBrush", "TextBrush" })
                {
                    if (string.Equals(variant[surface], ThemePalette.Dark[surface], StringComparison.OrdinalIgnoreCase)
                        || string.Equals(variant[surface], ThemePalette.Light[surface], StringComparison.OrdinalIgnoreCase))
                    {
                        problems.Add($"{variant.Name} does not distinguish {surface} ({variant[surface]})");
                    }
                }
            }

            var evidence = $"palettes={ThemePalette.All.Count}; roles={dark.Count}; darkLightUnchanged={unchanged.Count}";
            ctx.WriteEvidence("v3-t-mod-001-palettes.txt", evidence
                + Environment.NewLine
                + string.Join(Environment.NewLine, dark.Select(k =>
                    $"{k}: Dark={ThemePalette.Dark[k]} Light={ThemePalette.Light[k]} WarmSlate={ThemePalette.WarmSlate[k]} Midnight={ThemePalette.Midnight[k]}")));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{ThemePalette.All.Count} palettes × {dark.Count} roles, all consistent and distinct")
                : CaseVerdict.Fail(string.Join("; ", problems), evidence);
        });

    private static TestCase TheChoiceIsRememberedAndSanitised() => new(
        "V3-T-MOD-002",
        "The look the user chose comes back after a restart, and a nonsense value does not",
        CaseKind.Model,
        "A writable scratch directory.",
        "Choose the light palette, write the file, reopen it, then write an undefined value and "
        + "reopen that.",
        "The choice survives. An undefined value falls back to following Windows rather than leaving "
        + "the product with no palette, and following Windows resolves to one of the two that exist.",
        ctx =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(), "wenbusverify", "theme-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);

            try
            {
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    store.Settings.Theme = AppTheme.Light;
                    store.NoteChanged();

                    if (!store.Flush())
                    {
                        return CaseVerdict.Fail($"the file was not written: {store.LastSaveError}");
                    }
                }

                var problems = new List<string>();

                using (var reopened = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    if (reopened.Settings.Theme != AppTheme.Light)
                    {
                        problems.Add($"the choice came back as {reopened.Settings.Theme}");
                    }
                }

                // Each explicit theme must persist and resolve to its matching palette.
                foreach (var choice in new[] { AppTheme.WarmSlate, AppTheme.Midnight, AppTheme.Light })
                {
                    using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                    {
                        store.Settings.Theme = choice;
                        store.NoteChanged();
                        if (!store.Flush())
                        {
                            return CaseVerdict.Fail($"the file was not written for {choice}: {store.LastSaveError}");
                        }
                    }

                    using (var reopened = SettingsStore.Load(ctx.Dispatcher, directory))
                    {
                        if (reopened.Settings.Theme != choice)
                        {
                            problems.Add($"the choice {choice} came back as {reopened.Settings.Theme}");
                        }
                    }
                }

                // An undefined value, as a hand-edited file or a newer version could leave behind.
                var path = Path.Combine(directory, "settings.json");
                var text = File.ReadAllText(path);
                var rewritten = System.Text.RegularExpressions.Regex.Replace(
                    text, "(\"Theme\"\\s*:\\s*)(\"[^\"]*\"|\\d+)", "$1 99");
                File.WriteAllText(path, rewritten);

                using (var sanitised = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    if (sanitised.Settings.Theme != AppTheme.FollowSystem)
                    {
                        problems.Add($"an undefined value became {sanitised.Settings.Theme}");
                    }
                }

                // Following Windows has to land on a palette that exists, on any machine.
                var followed = AppThemeChoice.Resolve(AppTheme.FollowSystem);
                if (!ReferenceEquals(followed, ThemePalette.Dark) && !ReferenceEquals(followed, ThemePalette.Light))
                {
                    problems.Add("following Windows resolved to no palette");
                }

                var evidence = $"remembered={AppTheme.Light}; undefined=FollowSystem; system={followed.Name}";
                ctx.WriteEvidence("v3-t-mod-002-choice.txt", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass("the look is remembered, and an undefined one becomes follow-Windows")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (IOException)
                {
                    // A scratch directory that outlives the case costs nothing.
                }
            }
        });

    private static TestCase AColourAlreadyHandedOutChangesWithThePalette() => new(
        "V3-T-MOD-003",
        "A colour already given to a row repaints when the palette changes",
        CaseKind.Model,
        "None.",
        "Take the accent brush while the dark palette is in force, switch to the light one, and read "
        + "the same brush object again.",
        "It is the same object and a different colour, without any window being rebuilt or any binding "
        + "re-evaluated - which is how a row that is painting on an audio frame follows the theme.",
        ctx =>
        {
            ThemeManager.Apply(AppTheme.Dark, force: true);

            var brush = PaletteBrushes.For("AccentBrush");
            var before = brush.Color;
            var raised = 0;
            void OnApplied(object? sender, EventArgs e) => raised++;
            ThemeManager.Applied += OnApplied;

            try
            {
                ThemeManager.Apply(AppTheme.Light);

                var sameObject = ReferenceEquals(brush, PaletteBrushes.For("AccentBrush"));
                var after = brush.Color;
                var expected = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                    .ConvertFromString(ThemePalette.Light["AccentBrush"]);

                var problems = new List<string>();
                if (!sameObject)
                {
                    problems.Add("the brush was replaced instead of repainted");
                }

                if (before == after)
                {
                    problems.Add($"the colour did not change ({before})");
                }

                if (after != expected)
                {
                    problems.Add($"the colour is {after}, not the light palette's {expected}");
                }

                if (raised != 1)
                {
                    problems.Add($"the change was announced {raised} time(s)");
                }

                if (!ReferenceEquals(ThemeManager.Current, ThemePalette.Light))
                {
                    problems.Add($"the manager reports {ThemeManager.Current.Name}");
                }

                // What XAML would receive: one frozen brush per role, at the light palette's values.
                var published = ThemeManager.BuildDictionary(ThemePalette.Light);
                if (published.Count != ThemePalette.Light.Keys.Count)
                {
                    problems.Add($"the published dictionary holds {published.Count} of "
                        + $"{ThemePalette.Light.Keys.Count} roles");
                }
                else if (published["ChromeBrush"] is not System.Windows.Media.SolidColorBrush chrome
                         || chrome.Color != (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                             .ConvertFromString(ThemePalette.Light["ChromeBrush"]))
                {
                    problems.Add("the published window colour is not the light palette's");
                }

                // Verify WarmSlate and Midnight also repaint the same brush instances and build full dictionaries.
                foreach (var (choice, palette) in new[]
                         {
                             (AppTheme.WarmSlate, ThemePalette.WarmSlate),
                             (AppTheme.Midnight, ThemePalette.Midnight),
                         })
                {
                    ThemeManager.Apply(choice);
                    var dict = ThemeManager.BuildDictionary(palette);
                    var chromeBrush = PaletteBrushes.For("ChromeBrush");
                    var expectedChrome = (System.Windows.Media.Color)System.Windows.Media.ColorConverter
                        .ConvertFromString(palette["ChromeBrush"]);
                    if (!ReferenceEquals(ThemeManager.Current, palette)
                        || chromeBrush.Color != expectedChrome
                        || dict.Count != palette.Keys.Count)
                    {
                        problems.Add($"{choice} did not apply cleanly (current={ThemeManager.Current.Name}, chrome={chromeBrush.Color}, expected={expectedChrome}, count={dict.Count})");
                    }
                }

                var evidence = $"brush={before} -> {after}; announced={raised}";
                ctx.WriteEvidence("v3-t-mod-003-repaint.txt", evidence);

                return problems.Count == 0
                    ? CaseVerdict.Pass($"one instance, {before} became {after}, announced once")
                    : CaseVerdict.Fail(string.Join("; ", problems), evidence);
            }
            finally
            {
                ThemeManager.Applied -= OnApplied;
                ThemeManager.Apply(AppTheme.FollowSystem, force: true);
            }
        });

    private static TestCase NoWindowPaintsItselfWithALiteralColour() => new(
        "V3-T-STA-001",
        "No window or style paints itself with a literal colour",
        CaseKind.Static,
        "src/WenAudioBus readable.",
        "Read every window and every theme dictionary and look for a #RRGGBB / #AARRGGBB value.",
        "There is none. A literal is a colour that cannot be told to change, so it is either a black "
        + "rectangle in the light theme or a light one in the dark theme - and whichever it is, the "
        + "user finds it rather than us.",
        ctx =>
        {
            var views = Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "Views");
            var themes = Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "Themes");

            var problems = new List<string>();
            var scanned = 0;

            foreach (var file in Directory.EnumerateFiles(views, "*.xaml")
                         .Concat(Directory.EnumerateFiles(themes, "*.xaml")))
            {
                scanned++;
                var lines = File.ReadAllLines(file);

                for (var i = 0; i < lines.Length; i++)
                {
                    var match = System.Text.RegularExpressions.Regex.Match(
                        lines[i], "\"#[0-9A-Fa-f]{6,8}\"");

                    if (match.Success)
                    {
                        problems.Add($"{Path.GetFileName(file)}:{i + 1} {match.Value}");
                    }
                }
            }

            var evidence = $"files={scanned}; literals={problems.Count}";
            ctx.WriteEvidence("v3-t-sta-001-literals.txt", evidence
                + (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems.Take(20))));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{scanned} files, no colour written as a value")
                : CaseVerdict.Fail($"{problems.Count} literal colour(s): "
                    + string.Join(", ", problems.Take(6)), evidence);
        });

    private static TestCase EveryRoleTheMarkupAsksForExists() => new(
        "V3-T-STA-002",
        "Every role the markup asks for is a role the palette defines, and the theme is applied "
        + "before the first window",
        CaseKind.Static,
        "src/WenAudioBus readable.",
        "Collect every DynamicResource name ending in Brush from the windows and theme dictionaries, "
        + "and check it against the dark palette. Then read where the application applies the theme.",
        "Every name exists, so no element is left unpainted; and the theme is applied while the "
        + "application is starting, before any window is shown, so nothing is ever drawn in the wrong "
        + "one and then corrected.",
        ctx =>
        {
            var views = Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "Views");
            var themes = Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "Themes");

            var problems = new List<string>();
            var asked = new HashSet<string>(StringComparer.Ordinal);

            foreach (var file in Directory.EnumerateFiles(views, "*.xaml")
                         .Concat(Directory.EnumerateFiles(themes, "*.xaml")))
            {
                foreach (System.Text.RegularExpressions.Match match in System.Text.RegularExpressions.Regex.Matches(
                             File.ReadAllText(file), "\\{DynamicResource ([A-Za-z]+Brush)\\}"))
                {
                    asked.Add(match.Groups[1].Value);
                }
            }

            var known = new HashSet<string>(ThemePalette.Dark.Keys, StringComparer.Ordinal);
            foreach (var name in asked.Where(n => !known.Contains(n)).OrderBy(n => n, StringComparer.Ordinal))
            {
                problems.Add($"{name} is asked for but not defined");
            }

            // The order matters: a palette applied after the first window is a visible flash of the
            // other theme, and on a slow machine a repaint the user sees.
            var app = File.ReadAllText(Path.Combine(ctx.RepoRoot, "src", "WenAudioBus", "App.xaml.cs"));
            var applied = app.IndexOf("ThemeManager.Apply", StringComparison.Ordinal);
            var firstWindow = app.IndexOf("mixer.Show", StringComparison.Ordinal);

            if (applied < 0)
            {
                problems.Add("the application never applies a theme");
            }
            else if (firstWindow >= 0 && applied > firstWindow)
            {
                problems.Add("the theme is applied after the first window is shown");
            }

            var evidence = $"roles asked for={asked.Count}; defined={known.Count}; "
                + $"theme applied before the first window={applied >= 0 && (firstWindow < 0 || applied < firstWindow)}";
            ctx.WriteEvidence("v3-t-sta-002-roles.txt", evidence
                + Environment.NewLine + string.Join(Environment.NewLine, asked.OrderBy(n => n, StringComparer.Ordinal)));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{asked.Count} roles asked for, all defined, applied before the first window")
                : CaseVerdict.Fail(string.Join("; ", problems.Take(6)), evidence);
        });
}
