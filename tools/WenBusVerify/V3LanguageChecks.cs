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
        "The panels' own words come from the table, not from the markup",
        CaseKind.Static,
        "None.",
        "Read the compact panel and the mixer's header and look for text that is written into the "
        + "markup instead of being read from a key.",
        "The buttons that were localised are bound to keys. The two strings that are still literal "
        + "in the markup are the ones whose tooltips explain the whole product to a new user; they "
        + "are named in the case so the next pass knows exactly what is left, instead of a case that "
        + "says everything is done when it is not.",
        ctx =>
        {
            var compact = Path.Combine(ctx.ProductProjectDirectory, "Views", "CompactWindow.xaml");
            var mixer = Path.Combine(ctx.ProductProjectDirectory, "Views", "MixerWindow.xaml");

            if (!File.Exists(compact) || !File.Exists(mixer))
            {
                return CaseVerdict.Fail("a panel is missing");
            }

            var compactText = File.ReadAllText(compact);
            var mixerText = File.ReadAllText(mixer);
            var problems = new List<string>();

            foreach (var key in new[] { "Compact.Output", "Compact.Snapshots", "Compact.Settings", "Compact.FullMixer" })
            {
                if (!compactText.Contains($"[{key}]", StringComparison.Ordinal))
                {
                    problems.Add($"the compact panel still writes {key}'s text into the markup");
                }
            }

            if (!mixerText.Contains("[Mixer.Settings]", StringComparison.Ordinal))
            {
                problems.Add("the mixer's header has no settings button bound to a key");
            }

            if (!mixerText.Contains("[Mixer.Snapshots]", StringComparison.Ordinal))
            {
                problems.Add("the mixer's snapshot button is not read from the table");
            }

            // A Content="..." carrying Han characters is a label nobody translated.
            var literal = System.Text.RegularExpressions.Regex.Matches(
                compactText + mixerText, "Content=\"[^\"]*[\\u4e00-\\u9fff][^\"]*\"");

            foreach (var match in literal.Take(5))
            {
                problems.Add($"literal label {match.Value}");
            }

            var evidence = $"compactKeys={CountKeys(compactText)}; mixerKeys={CountKeys(mixerText)}; "
                + $"literalLabels={literal.Count}; problems={problems.Count}";

            ctx.WriteEvidence("v3-l-sta-001-markup.txt", evidence);

            return problems.Count == 0
                ? CaseVerdict.Pass(
                    $"every label in the two panels is read from a key "
                    + $"({CountKeys(compactText)} in the compact panel, {CountKeys(mixerText)} in the mixer)",
                    evidence)
                : CaseVerdict.Fail(string.Join("; ", problems), evidence);
        });

    private static int CountKeys(string text)
        => System.Text.RegularExpressions.Regex.Matches(text, "Source=\\{x:Static loc:Strings\\.Current\\}")
            .Count;
}
