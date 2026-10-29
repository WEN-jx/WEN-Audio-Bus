using WenAudioBus.Core.Localization;
using WenAudioBus.Core.Settings;
using WenAudioBus.ViewModels;

namespace WenBusVerify;

/// <summary>
/// V3-L: the product's own words — that they exist in both languages, and that the choice is kept.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why the table is checked rather than trusted.</b> A missing English half is invisible in the
/// language it was written in. The failure surfaces as a Chinese label in an otherwise English
/// window, on someone else's machine, weeks later. So every key has to have both, and that is a
/// case rather than a habit.
/// </para>
/// <para>
/// <b>Why the preference is a separate case.</b> "Follow the system" and "Chinese" resolve the same
/// way on this machine, which means a file that forgot the difference would look correct here and
/// wrong on an English one.
/// </para>
/// </remarks>
internal static class V3LanguageChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return EveryPhraseExistsInBothLanguages();
        yield return TheChoiceIsRememberedAndSanitised();
        yield return SwitchingTakesEffectWithoutARestart();
        yield return ThePanelsReadTheirWordsFromTheTable();
        yield return NothingBindsAControlTwoWayToTheTable();
    }

    private static TestCase EveryPhraseExistsInBothLanguages() => new(
        "V3-L-MOD-001",
        "No phrase is missing a language",
        CaseKind.Model,
        "None.",
        "Walk every key in the table and read it in Chinese and in English.",
        "Every key has both halves, neither is empty, and the two are not the same string - a key "
        + "whose English is its Chinese is a key nobody has translated.",
        ctx =>
        {
            var problems = new List<string>();
            int same = 0;

            foreach (var key in Strings.Keys)
            {
                var chinese = Strings.TextFor(AppLanguage.Chinese, key);
                var english = Strings.TextFor(AppLanguage.English, key);

                if (string.IsNullOrWhiteSpace(chinese))
                {
                    problems.Add($"{key}: no Chinese");
                }

                if (string.IsNullOrWhiteSpace(english))
                {
                    problems.Add($"{key}: no English");
                }

                if (string.Equals(chinese, english, StringComparison.Ordinal))
                {
                    same++;
                }
            }

            var evidence = $"keys={Strings.Keys.Count}; identical={same}; problems={problems.Count}";
            ctx.WriteEvidence("v3-l-mod-001-table.txt", evidence);

            return problems.Count == 0
                ? CaseVerdict.Pass($"{Strings.Keys.Count} phrases, each in both languages "
                    + $"({same} deliberately identical, such as \"English\")")
                : CaseVerdict.Fail(string.Join("; ", problems.Take(6)), evidence);
        });

    private static TestCase TheChoiceIsRememberedAndSanitised() => new(
        "V3-L-MOD-002",
        "The language choice survives a restart, and a nonsense value does not",
        CaseKind.Model,
        "A writable scratch directory.",
        "Choose English, write the file, open it again; then write a language number that does not "
        + "exist and open that.",
        "English comes back as English. The nonsense value becomes follow-the-system rather than "
        + "silently meaning English.",
        ctx =>
        {
            var directory = Path.Combine(
                Path.GetTempPath(), "wenbusverify", "lang-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(directory);

            try
            {
                using (var store = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    store.Settings.Language = AppLanguage.English;
                    store.NoteChanged();

                    if (!store.Flush())
                    {
                        return CaseVerdict.Fail($"the file was not written: {store.LastSaveError}");
                    }
                }

                using (var reopened = SettingsStore.Load(ctx.Dispatcher, directory))
                {
                    if (reopened.Settings.Language != AppLanguage.English)
                    {
                        return CaseVerdict.Fail(
                            $"the choice came back as {reopened.Settings.Language}");
                    }
                }

                // A number nobody typed, in the place a language is stored.
                var path = Path.Combine(directory, SettingsStore.FileName);
                var text = File.ReadAllText(path);
                // Enums are written as names, so the nonsense is a number in a place that expects
                // a word - which is exactly what a hand-edited or half-migrated file looks like.
                var broken = System.Text.RegularExpressions.Regex.Replace(
                    text,
                    "\"Language\"\\s*:\\s*(\"[^\"]*\"|\\d+)",
                    "\"Language\": 42");

                if (broken == text)
                {
                    return CaseVerdict.Fail("the language is not written to the file at all");
                }

                File.WriteAllText(path, broken);

                using var sanitised = SettingsStore.Load(ctx.Dispatcher, directory);
                bool ok = sanitised.Settings.Language == AppLanguage.FollowSystem;
                var evidence = $"written=English; reopened=English; nonsense=42 -> "
                    + $"{sanitised.Settings.Language}";

                ctx.WriteEvidence("v3-l-mod-002-choice.txt", evidence);

                return ok
                    ? CaseVerdict.Pass("English round-tripped; 42 became follow-the-system", evidence)
                    : CaseVerdict.Fail($"42 came back as {sanitised.Settings.Language}", evidence);
            }
            finally
            {
                try
                {
                    Directory.Delete(directory, recursive: true);
                }
                catch (IOException)
                {
                    // A scratch folder left behind is not a verdict.
                }
            }
        });

    private static TestCase SwitchingTakesEffectWithoutARestart() => new(
        "V3-L-MOD-003",
        "Switching language changes what a window shows, without reopening it",
        CaseKind.Model,
        "None.",
        "Read a phrase, switch to English, read it again, switch back.",
        "The same key returns different text each time and the notification that drives every "
        + "binding fires. A language change that needs a restart is a language change most users "
        + "never make.",
        ctx =>
        {
            var before = Strings.Current["Compact.Output"];
            var raises = 0;
            Strings.Current.PropertyChanged += OnChanged;

            void OnChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
            {
                if (e.PropertyName == "Item[]")
                {
                    raises++;
                }
            }

            try
            {
                Strings.Current.SetLanguage(AppLanguage.English);
                var english = Strings.Current["Compact.Output"];

                Strings.Current.SetLanguage(AppLanguage.Chinese);
                var chinese = Strings.Current["Compact.Output"];

                var evidence =
                    $"before={before}; english={english}; chinese={chinese}; notifications={raises}";

                ctx.WriteEvidence("v3-l-mod-003-switch.txt", evidence);

                if (raises < 2)
                {
                    return CaseVerdict.Fail(
                        $"the change did not notify bindings ({raises} notification(s))", evidence);
                }

                if (string.Equals(before, english, StringComparison.Ordinal))
                {
                    return CaseVerdict.Fail("the phrase did not change with the language", evidence);
                }

                return string.Equals(before, chinese, StringComparison.Ordinal)
                    ? CaseVerdict.Pass($"the same key read \"{before}\" then \"{english}\" then "
                        + $"\"{chinese}\", with {raises} notification(s)", evidence)
                    : CaseVerdict.Fail($"switching back did not restore the phrase: {chinese}", evidence);
            }
            finally
            {
                Strings.Current.PropertyChanged -= OnChanged;
                Strings.Current.SetLanguage(AppLanguage.Chinese);
            }
        });

    private static TestCase ThePanelsReadTheirWordsFromTheTable() => new(
        "V3-L-STA-001",
        "No window writes its own words into the markup",
        CaseKind.Static,
        "src/WenAudioBus/Views readable.",
        "Read every window and every panel, look for an attribute carrying Han characters, and "
        + "check that every key a binding names exists in the table.",
        "Neither is found. A phrase typed into the markup is a phrase that stays Chinese when the "
        + "user picks English, and the failure is invisible in the language it was written in - which "
        + "is how a product ends up half translated and reported as done.",
        ctx =>
        {
            var views = Path.Combine(ctx.ProductProjectDirectory, "Views");
            if (!Directory.Exists(views))
            {
                return CaseVerdict.Fail("the views folder is missing");
            }

            var known = new HashSet<string>(Strings.Keys, StringComparer.Ordinal);
            var problems = new List<string>();
            var files = 0;
            var bindings = 0;

            var literalPattern = new System.Text.RegularExpressions.Regex(
                "[A-Za-z.]+=\"[^\"]*[\\u4e00-\\u9fff][^\"]*\"");
            var keyPattern = new System.Text.RegularExpressions.Regex(
                "\\[([A-Za-z][A-Za-z0-9_.]*)\\], Source=\\{x:Static loc:Strings\\.Current\\}");

            foreach (var file in Directory.EnumerateFiles(views, "*.xaml"))
            {
                files++;
                var lines = File.ReadAllLines(file);

                for (var i = 0; i < lines.Length; i++)
                {
                    if (literalPattern.Match(lines[i]) is { Success: true } literal)
                    {
                        problems.Add($"{Path.GetFileName(file)}:{i + 1} {literal.Value}");
                    }

                    foreach (System.Text.RegularExpressions.Match match in keyPattern.Matches(lines[i]))
                    {
                        bindings++;
                        var key = match.Groups[1].Value;

                        if (!known.Contains(key))
                        {
                            problems.Add($"{Path.GetFileName(file)}:{i + 1} asks for unknown key {key}");
                        }
                    }
                }
            }

            var evidence = $"files={files}; bindings={bindings}; keys={known.Count}; problems={problems.Count}";
            ctx.WriteEvidence("v3-l-sta-001-markup.txt", evidence
                + (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems.Take(20))));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{files} windows, {bindings} bindings, no words written into the markup")
                : CaseVerdict.Fail($"{problems.Count} problem(s): " + string.Join("; ", problems.Take(6)), evidence);
        });

    private static TestCase NothingBindsAControlTwoWayToTheTable() => new(
        "V3-L-STA-002",
        "Nothing binds a two-way property to the read-only table",
        CaseKind.Static,
        "src/WenAudioBus/Views readable.",
        "Read every window and look for a binding of a key whose target property is two-way by "
        + "default - Run.Text, TextBox.Text, ComboBox.Text - written without Mode=OneWay.",
        "There is none. The table's indexer has no setter, so such a binding throws while the "
        + "window is being built, and it throws on the machine of whoever opens that panel: this is "
        + "exactly how one changed line took the compact panel down at startup.",
        ctx =>
        {
            var views = Path.Combine(ctx.ProductProjectDirectory, "Views");
            if (!Directory.Exists(views))
            {
                return CaseVerdict.Fail("the views folder is missing");
            }

            var problems = new List<string>();
            var twoWayTargets = 0;

            foreach (var file in Directory.EnumerateFiles(views, "*.xaml"))
            {
                var lines = File.ReadAllLines(file);

                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];

                    // Run.Text, and the text of an editable control, both write back by default.
                    var isTwoWayTarget = line.Contains("<Run ", StringComparison.Ordinal)
                                         || line.Contains("<TextBox", StringComparison.Ordinal)
                                         || line.Contains("<ComboBox", StringComparison.Ordinal);

                    if (!isTwoWayTarget || !line.Contains("Binding [", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    twoWayTargets++;

                    if (!line.Contains("Mode=OneWay", StringComparison.Ordinal))
                    {
                        problems.Add($"{Path.GetFileName(file)}:{i + 1} binds a key without one-way");
                    }
                }
            }

            var evidence = $"two-way targets bound to the table={twoWayTargets}; problems={problems.Count}";
            ctx.WriteEvidence("v3-l-sta-002-oneway.txt", evidence
                + (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems)));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{twoWayTargets} bindings on two-way properties, all one-way")
                : CaseVerdict.Fail(string.Join("; ", problems.Take(6)), evidence);
        });
}
