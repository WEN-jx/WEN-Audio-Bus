using System.Text.RegularExpressions;
using System.Windows;
using WenAudioBus.Core.Theming;

namespace WenBusVerify;

/// <summary>
/// V3-U windows: the templates the product draws with can actually be expanded.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why this exists.</b> A startup check that waits for the process and reports it alive says
/// nothing about the interface: the product starts resident and hidden, so a template that cannot
/// be expanded is not reached until someone clicks the tray icon - and then the product dies with a
/// <see cref="System.Windows.Markup.XamlParseException"/> the user cannot act on. That is exactly
/// what happened: every build in the previous round was "verified" by starting it and finding the
/// process alive, with no window ever shown.
/// </para>
/// <para>
/// <b>What it does instead.</b> It loads the two theme dictionaries the way the product does, then
/// asks every <see cref="DataTemplate"/> in them for its content. Expanding a template is the step
/// that resolves the resources named inside it, so a reference that cannot be resolved fails here
/// rather than on the user's desktop.
/// </para>
/// </remarks>
internal static class V3WindowChecks
{
    public static IEnumerable<TestCase> All()
    {
        yield return EveryTemplateCanBeExpanded();
        yield return EveryWindowCanBeShown();
        yield return NoTemplateLooksForwardToItsOwnFile();
    }

    private static TestCase EveryTemplateCanBeExpanded() => new(
        "V3-U-RUN-002",
        "Every template in the theme dictionaries can be expanded",
        CaseKind.Runtime,
        "The product assembly is built and its theme dictionaries are readable.",
        "Load MixerTheme and PluginRackTheme into an application's resources, apply a palette, then "
        + "ask every DataTemplate in them for its content.",
        "Every template expands without throwing. A template that throws here is a window that "
        + "crashes the product the moment it is shown, which no startup check would catch.",
        ctx =>
        {
            try
            {
                return ExpandAll();
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
            }
        });

    private static CaseVerdict ExpandAll()
    {
        ProductTheme.Ensure();

        var templates = 0;
        var problems = new List<string>();
        var names = new List<string>();

        foreach (var dictionary in ProductTheme.Dictionaries)
        {
            foreach (var key in dictionary.Keys)
            {
                if (dictionary[key] is not DataTemplate template)
                {
                    continue;
                }

                templates++;
                names.Add(key.ToString() ?? "?");

                try
                {
                    _ = template.LoadContent();
                }
                catch (Exception ex)
                {
                    problems.Add($"{key}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        var evidence = $"templates={templates}; [{string.Join(", ", names)}]; problems={problems.Count}";

        if (templates == 0)
        {
            return CaseVerdict.Fail("no template was found in either dictionary", evidence);
        }

        return problems.Count == 0
            ? CaseVerdict.Pass($"{templates} template(s) expanded without an exception", evidence)
            : CaseVerdict.Fail(
                $"{problems.Count} template(s) could not be expanded: " + string.Join(" | ", problems),
                evidence);
    }

    /// <summary>
    /// The cheaper, earlier version of the same guard: a template that names a resource its own file
    /// defines further down.
    /// </summary>
    /// <remarks>
    /// Static resource lookup inside an expanded template does not reliably reach a key defined
    /// later in the same dictionary. That is the shape of the defect this file was written for, and
    /// it costs nothing to refuse it outright: a definition can always be moved above its use, and
    /// <c>DynamicResource</c> is correct when it cannot.
    /// </remarks>
    private static TestCase NoTemplateLooksForwardToItsOwnFile() => new(
        "V3-U-STA-002",
        "No markup statically references a resource its own file defines further down",
        CaseKind.Static,
        "src/WenAudioBus/Themes and src/WenAudioBus/Views are readable.",
        "For every .xaml file, find each x:Key definition and each {StaticResource} use, and compare "
        + "their line numbers within that file.",
        "No use appears above the definition it names. A forward static reference is a window that "
        + "compiles, starts, and then throws when the template is first expanded.",
        ctx =>
        {
            var problems = new List<string>();
            var files = 0;
            var uses = 0;

            var keyPattern = new Regex("x:Key=\"([^\"]+)\"", RegexOptions.Compiled);
            var usePattern = new Regex(@"\{StaticResource ([^}]+)\}", RegexOptions.Compiled);

            foreach (var folder in new[] { "Themes", "Views" })
            {
                var path = Path.Combine(ctx.ProductProjectDirectory, folder);
                if (!Directory.Exists(path))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(path, "*.xaml"))
                {
                    files++;
                    var lines = File.ReadAllLines(file);

                    var defined = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < lines.Length; i++)
                    {
                        foreach (Match match in keyPattern.Matches(lines[i]))
                        {
                            defined.TryAdd(match.Groups[1].Value, i + 1);
                        }
                    }

                    for (var i = 0; i < lines.Length; i++)
                    {
                        foreach (Match match in usePattern.Matches(lines[i]))
                        {
                            uses++;
                            var name = match.Groups[1].Value.Trim();

                            if (defined.TryGetValue(name, out var at) && at > i + 1)
                            {
                                problems.Add(
                                    $"{Path.GetFileName(file)}:{i + 1} uses {name}, defined at {at}");
                            }
                        }
                    }
                }
            }

            var evidence = $"files={files}; static uses={uses}; problems={problems.Count}";
            ctx.WriteEvidence("v3-u-sta-002-forward.txt", evidence
                + (problems.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, problems)));

            return problems.Count == 0
                ? CaseVerdict.Pass($"{files} file(s), {uses} static use(s), none looking forward")
                : CaseVerdict.Fail(string.Join("; ", problems.Take(6)), evidence);
        });

    private static TestCase EveryWindowCanBeShown() => new(
        "V3-U-RUN-003",
        "Each window is created, shown and closed at least once",
        CaseKind.Runtime,
        "The product assembly is built.",
        "Load the theme dictionaries, create each window, show it off-screen, measure it and close it.",
        "Every window opens with a real size and closes without an exception. A window that throws "
        + "here is a crash the user meets the first time they open it - which is exactly what the "
        + "compact panel used to do.",
        _ => ShowEveryWindow());

    private static CaseVerdict ShowEveryWindow()
    {
        ProductTheme.Ensure();

        var windows = new (string Name, Func<Window> Create)[]
        {
            ("compact panel", () => new WenAudioBus.Views.CompactWindow()),
            ("full mixer", () => new WenAudioBus.Views.MixerWindow()),
            ("settings", () => new WenAudioBus.Views.SettingsWindow()),
        };

        var lines = new List<string>();
        var problems = new List<string>();

        foreach (var (name, create) in windows)
        {
            Window? window = null;

            try
            {
                window = create();
                window.ShowInTaskbar = false;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -32000;
                window.Top = -32000;

                window.Show();
                window.UpdateLayout();

                var width = window.ActualWidth;
                var height = window.ActualHeight;
                lines.Add($"{name}: {width:0}x{height:0}");

                if (width <= 0 || height <= 0)
                {
                    problems.Add($"{name} opened with no size");
                }

                // Hide before closing: the settings window cancels its own close to be reused,
                // and leaving it on screen would keep the loop alive behind the rest of the run.
                window.Hide();
                window.Close();
            }
            catch (Exception ex)
            {
                problems.Add($"{name}: {ex.GetType().Name}: {ex.Message}");

                try
                {
                    window?.Hide();
                }
                catch (Exception)
                {
                    // Nothing to do about a window that would not close.
                }
            }
        }

        var evidence = string.Join("; ", lines);

        return problems.Count == 0
            ? CaseVerdict.Pass($"{windows.Length} window(s) opened and closed: {evidence}", evidence)
            : CaseVerdict.Fail(string.Join(" | ", problems), evidence);
    }
}
