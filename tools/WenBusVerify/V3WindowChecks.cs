using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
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
        yield return ChannelSaysWhetherItIsCarried();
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

    /// <summary>
    /// The strip has to say whether the plugin chain is in the path at all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why this exists.</b> The product can be running, the plugin can be loaded, the rack can
    /// show its controls, and the sound can still be untouched — because the application was never
    /// taken over and Windows is still playing it straight to the device. From the outside that is
    /// indistinguishable from a broken plugin, and it is the report this check answers: "I inserted
    /// it and nothing happened".
    /// </para>
    /// <para>
    /// <b>What it does instead.</b> It expands the compact channel template, finds the element whose
    /// visibility is bound to <c>CaptureActive</c>, and reads it three ways: silent when nothing is
    /// carried, visible when something is, and carrying the sentence that explains the difference.
    /// A mark that is always visible would be worse than none - it would claim processing that is
    /// not happening.
    /// </para>
    /// </remarks>
    private static TestCase ChannelSaysWhetherItIsCarried() => new(
        "V3-U-RUN-005",
        "A channel says whether WEN carries its audio, and says so when a chain is out of the path",
        CaseKind.Runtime,
        "The theme dictionaries are loaded and the channel template can be expanded.",
        "Expand the channel template, find the elements bound to CaptureActive and to ChainInactive, "
        + "and read each one's visibility with its own flag off and then on, plus its tooltip.",
        "The carried mark is Collapsed until the application is carried and Visible once it is, with "
        + "the sentence about the chain on it. The not-carried mark is Collapsed when there is nothing "
        + "to explain and Visible when a loaded chain is out of the path, carrying the reason. Without "
        + "the second one a chain that is not in the path is indistinguishable from a broken plugin.",
        ctx =>
        {
            try
            {
                return MeasureCarriedMark(ctx);
            }
            catch (Exception ex)
            {
                return CaseVerdict.Fail($"{ex.GetType().Name}: {ex.Message}");
            }
        });

    private static CaseVerdict MeasureCarriedMark(VerifyContext ctx)
    {
        ProductTheme.Ensure();

        DataTemplate? channel = null;

        foreach (var dictionary in ProductTheme.Dictionaries)
        {
            if (dictionary["MixerChannelTemplate"] is DataTemplate found)
            {
                channel = found;
                break;
            }
        }

        if (channel is null)
        {
            return CaseVerdict.Fail("MixerChannelTemplate is not in either theme dictionary");
        }

        // The row goes on the template's root, the way the list does it: a strip inherits the
        // application it shows, and bindings attach on the pass that follows.
        var root = channel.LoadContent() as FrameworkElement;
        if (root is null)
        {
            return CaseVerdict.Fail("the channel template's content is not an element");
        }

        var carriedMark = FindBoundTo(root, "CaptureActive");
        var dormantMark = FindBoundTo(root, "ChainInactive");

        if (carriedMark is null || dormantMark is null)
        {
            return CaseVerdict.Fail(
                "the channel template is missing a mark: "
                + $"capture={(carriedMark is null ? "absent" : "present")}, "
                + $"chain={(dormantMark is null ? "absent" : "present")}");
        }

        var row = new ChainRowStub();
        root.DataContext = row;
        Pump();

        var problems = new List<string>();
        var evidence = new List<string>();

        // Nothing carried, nothing to explain: neither light is on.
        var quietCarried = carriedMark.Visibility;
        var quietChain = dormantMark.Visibility;

        // Carried: the green light, with the sentence about the chain.
        row.CaptureActive = true;
        Pump();
        var carried = carriedMark.Visibility;

        // A chain loaded and out of the path: the amber light carries the reason instead.
        row.CaptureActive = false;
        const string reason = "the session volume is not writable";
        row.ChainNote = reason;
        Pump();
        var refused = dormantMark.Visibility;
        var reasonTip = dormantMark.ToolTip as string ?? string.Empty;

        var carriedTip = carriedMark.ToolTip as string ?? string.Empty;
        var expectedTip = WenAudioBus.Core.Localization.Strings.Current["Tip.Processing"];

        evidence.Add($"idle: capture {quietCarried}, chain {quietChain}");
        evidence.Add($"carried: {carried}, tooltip {carriedTip.Length} chars");
        evidence.Add($"out of the path: {refused}, tooltip \"{reasonTip}\"");

        if (quietCarried != Visibility.Collapsed)
        {
            problems.Add($"with nothing carried the light is {quietCarried}, not Collapsed");
        }

        if (quietChain != Visibility.Collapsed)
        {
            problems.Add($"with nothing loaded the amber light is {quietChain}, not Collapsed");
        }

        if (carried != Visibility.Visible)
        {
            problems.Add($"with the channel carried the light is {carried}, not Visible");
        }

        if (!string.Equals(carriedTip, expectedTip, StringComparison.Ordinal))
        {
            problems.Add("the carried light's tooltip is not the processing sentence");
        }

        if (refused != Visibility.Visible)
        {
            problems.Add($"with a chain out of the path the amber light is {refused}, not Visible");
        }

        if (!string.Equals(reasonTip, reason, StringComparison.Ordinal))
        {
            problems.Add("the amber light does not carry the reason as its tooltip");
        }

        // The full mixer draws its own strip rather than using the theme's template, so its marks
        // cannot be reached by expanding the dictionary; the source is checked for them instead.
        //
        // A strip is a hundred and twelve pixels wide, so it says both states the way a console
        // does: a lamp on the icon's corner, green while WEN carries the application and amber when
        // a loaded chain is out of the path, each with the sentence on its tooltip. What the check
        // insists on is that both states are drawn and both sentences are attached - not that they
        // are drawn as the worded pills the row layout used, which no longer fits a column.
        var mixer = Path.Combine(ctx.ProductProjectDirectory, "Views", "MixerWindow.xaml");
        var mixerSource = File.Exists(mixer) ? File.ReadAllText(mixer) : string.Empty;
        var mixerSaysBoth = mixerSource.Contains("CaptureActive", StringComparison.Ordinal)
                            && mixerSource.Contains("ChainInactive", StringComparison.Ordinal)
                            && mixerSource.Contains("Tip.Processing", StringComparison.Ordinal)
                            && mixerSource.Contains("ChainNote", StringComparison.Ordinal);

        evidence.Add($"full mixer names both: {mixerSaysBoth}");

        if (!mixerSaysBoth)
        {
            problems.Add("the full mixer's own strip does not carry both marks");
        }

        var text = string.Join(" || ", evidence);
        ctx.WriteEvidence("v3-u-run-005-carried-mark.txt", text);

        return problems.Count == 0
            ? CaseVerdict.Pass("each light follows its own state and carries its own sentence", text)
            : CaseVerdict.Fail(string.Join("; ", problems), text);
    }

    /// <summary>Lets the binding engine finish the work it queued for the data pass.</summary>
    private static void Pump()
        => System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(
            static () => { },
            System.Windows.Threading.DispatcherPriority.DataBind);

    /// <summary>Finds the first element whose visibility is bound to the named path.</summary>
    private static FrameworkElement? FindBoundTo(DependencyObject? node, string path)
    {
        if (node is null)
        {
            return null;
        }

        if (node is FrameworkElement element
            && BindingOperations.GetBinding(element, UIElement.VisibilityProperty) is { } binding
            && string.Equals(binding.Path?.Path, path, StringComparison.Ordinal))
        {
            return element;
        }

        foreach (var child in LogicalTreeHelper.GetChildren(node))
        {
            if (child is DependencyObject childNode
                && FindBoundTo(childNode, path) is { } hit)
            {
                return hit;
            }
        }

        return null;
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

/// <summary>
/// A row that only has to be carryable, so the binding that watches it can be read.
/// </summary>
/// <remarks>
/// Public on purpose: WPF's binding engine reflects over the property's declaring type, and a
/// property on a non-public type silently falls back to the default value - which here would be
/// "visible", i.e. a false pass for the one thing this check exists to refuse.
/// </remarks>
public sealed class ChainRowStub : System.ComponentModel.INotifyPropertyChanged
{
    private bool _captureActive;
    private string _chainNote = string.Empty;

    public bool CaptureActive
    {
        get => _captureActive;
        set
        {
            if (_captureActive == value)
            {
                return;
            }

            _captureActive = value;
            Raise(nameof(CaptureActive));
        }
    }

    public string ChainNote
    {
        get => _chainNote;
        set
        {
            if (_chainNote == value)
            {
                return;
            }

            _chainNote = value;
            Raise(nameof(ChainNote));
            Raise(nameof(ChainInactive));
        }
    }

    public bool ChainInactive => _chainNote.Length > 0;

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    private void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
}
}
