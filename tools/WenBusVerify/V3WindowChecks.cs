using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using WenAudioBus.Controls;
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
        yield return FaderStandsAndLiesDown();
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

    private static TestCase FaderStandsAndLiesDown() => new(
        "V3-U-RUN-004",
        "A fader stands when the strip has height for it and lies down when it does not",
        CaseKind.Runtime,
        "The theme dictionaries are loaded and the channel template can be expanded.",
        "Expand the channel template, find the fader by its automation id, and read its orientation "
        + "and its template with the layout flag off and then on.",
        "Off gives a vertical fader with the upright template; on gives a horizontal one with the "
        + "template laid on its side, and the height changes with it. A flag that moves nothing is a "
        + "switch wired to nothing, and the strip it is meant to rescue stays cramped.",
        ctx =>
        {
            try
            {
                return MeasureFaderForms(ctx);
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
            }
        });

    private static CaseVerdict MeasureFaderForms(VerifyContext ctx)
    {
        ProductTheme.Ensure();

        DataTemplate? channel = null;
        ResourceDictionary? home = null;

        foreach (var dictionary in ProductTheme.Dictionaries)
        {
            if (dictionary["MixerChannelTemplate"] is DataTemplate found)
            {
                channel = found;
                home = dictionary;
                break;
            }
        }

        if (channel is null || home is null)
        {
            return CaseVerdict.Fail("MixerChannelTemplate is not in either theme dictionary");
        }

        if (home["HorizontalFaderTemplate"] is not ControlTemplate laidDown)
        {
            return CaseVerdict.Fail("HorizontalFaderTemplate is missing from the theme");
        }

        var root = channel.LoadContent();
        var fader = FindByAutomationId(root, "WenChannelFader") as ClickSlider;

        if (fader is null)
        {
            return CaseVerdict.Fail("the channel template has no fader with that automation id");
        }

        // Force the template to be applied, so what is read is what would be drawn.
        fader.ApplyTemplate();
        fader.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        FaderLayout.SetHorizontal(fader, false);
        var standing = fader.Orientation;
        var standingHeight = fader.Height;

        FaderLayout.SetHorizontal(fader, true);
        fader.ApplyTemplate();
        var lying = fader.Orientation;
        var lyingHeight = fader.Height;
        var usingLaidTemplate = ReferenceEquals(fader.Template, laidDown);

        var evidence = $"flag off: {standing}, height {standingHeight:0.#} || "
                       + $"flag on: {lying}, height {lyingHeight:0.#}, "
                       + $"horizontal template applied: {usingLaidTemplate}";

        var problems = new List<string>();
        if (standing != Orientation.Vertical)
        {
            problems.Add($"with the flag off the fader is {standing}, not Vertical");
        }

        if (lying != Orientation.Horizontal)
        {
            problems.Add($"with the flag on the fader is {lying}, not Horizontal");
        }

        if (!usingLaidTemplate)
        {
            problems.Add("with the flag on the fader still carries the upright template");
        }

        if (!(lyingHeight < standingHeight))
        {
            problems.Add($"the lying fader is not shorter ({lyingHeight:0.#} vs {standingHeight:0.#})");
        }

        ctx.WriteEvidence("v3-u-run-004-fader-forms.txt", evidence);
        return problems.Count == 0
            ? CaseVerdict.Pass(
                $"upright: {standing} at {standingHeight:0.#}px; laid down: {lying} at "
                + $"{lyingHeight:0.#}px with its own template",
                evidence)
            : CaseVerdict.Fail(string.Join("; ", problems), evidence);
    }

    /// <summary>Finds a named element inside a template's expanded content.</summary>
    private static DependencyObject? FindByAutomationId(DependencyObject? node, string id)
    {
        if (node is null)
        {
            return null;
        }

        if (AutomationProperties.GetAutomationId(node) == id)
        {
            return node;
        }

        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject element)
            {
                if (FindByAutomationId(element, id) is { } hit)
                {
                    return hit;
                }
            }
        }

        return null;
    }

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
