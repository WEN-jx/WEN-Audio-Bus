using System.Windows.Threading;
using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;
using WenAudioBus.PluginHost;

namespace WenAudioBus;

/// <summary>
/// The product executable's second role: hosting plugins for another instance of itself.
/// </summary>
/// <remarks>
/// <para>
/// <b>Why one executable rather than two.</b> Isolation comes from being a separate <i>process</i>,
/// not from being a separate build. A child of this executable has its own address space, its own
/// handle table and its own crash domain — which is everything the V2-0 measurement demands. A
/// second project would have bought nothing and would have broken the V1 invariant that the
/// product is one project with no package references.
/// </para>
/// <para>
/// <b>Why this runs before anything else.</b> The bridge role is checked before the single-instance
/// mutex is taken and before any window, tray icon or audio discovery exists. A bridge that went
/// down the ordinary startup path would find the resident product, signal it to show its panel,
/// and exit — which would both fail to host anything and interfere with the user's session.
/// </para>
/// </remarks>
internal static class PluginHostRole
{
    /// <summary>Whether this invocation is the bridge rather than the product.</summary>
    public static bool IsBridgeInvocation(string[] args) =>
        args.Length > 0
        && args[0].Equals(PluginBridgeProtocol.RoleArgument, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Runs the one-module probe when this invocation is a scan child.
    /// </summary>
    /// <returns>
    /// True when the probe role was taken over. The child never starts the product: no mutex, no
    /// tray, no discovery, no audio.
    /// </returns>
    /// <remarks>
    /// The probe writes one JSON line to standard output and exits. It deliberately exits rather
    /// than shutting down through the dispatcher: an exit code is part of the answer, because a
    /// non-zero code is how the parent learns that the module crashed instead of refusing.
    /// </remarks>
    public static bool TryRunScanModule(string[] args)
    {
        if (!PluginScanPayload.IsProbeInvocation(args))
        {
            return false;
        }

        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            Environment.Exit(2);
            return true;
        }

        try
        {
            var entry = new PluginScanner().Inspect(args[1]);
            Console.Out.WriteLine(PluginScanPayload.Serialize(entry));
            Console.Out.Flush();
            WriteViewAnswers(args[1], entry);
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            // A managed failure is an answer, not a crash: report it as a failed entry.
            Console.Out.WriteLine(PluginScanPayload.Serialize(
                new PluginScanEntry(args[1], null, $"{ex.GetType().Name}: {ex.Message}")));
            Console.Out.Flush();
            Environment.Exit(0);
        }

        return true;
    }

    /// <summary>
    /// Asks every audio class in the module for an editor view, and prints the answers as a
    /// second line.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The factory line is already on stdout when this runs, so whatever happens here — a plugin
    /// that hangs, one that faults, one that refuses — cannot take its catalog entry with it. The
    /// parent still has the module; only the tags are lost.
    /// </para>
    /// <para>
    /// The three names are the same ones the view-probe role tries: "editor" is what the ABI
    /// defines, some plugins publish under "view", a few accept an empty name. A plugin that
    /// answers none of the three genuinely has no interface to show.
    /// </para>
    /// <para>
    /// A class that cannot even be created is recorded as having no view, because the rack would
    /// refuse to add it anyway — an entry the chain cannot start has no interface worth promising.
    /// </para>
    /// </remarks>
    private static void WriteViewAnswers(string candidate, PluginScanEntry entry)
    {
        try
        {
            var answers = new List<PluginScanViewPayload.Answer>();

            if (entry.Descriptor is { } descriptor)
            {
                foreach (var pluginClass in descriptor.AudioModules)
                {
                    var instance = Vst3ProcessorInstance.TryCreate(descriptor, pluginClass, out _);
                    if (instance is null)
                    {
                        answers.Add(new(pluginClass.ClassIndex, false));
                        continue;
                    }

                    try
                    {
                        bool created =
                            instance.TryCreateView("editor", out var view)
                            || instance.TryCreateView("view", out view)
                            || instance.TryCreateView(string.Empty, out view);

                        // The view is released the moment it is counted: a created-but-held editor
                        // is a plugin's UI resources alive for no question still being asked.
                        Vst3Vtable.TryRelease(view);

                        answers.Add(new(pluginClass.ClassIndex, created));
                    }
                    finally
                    {
                        instance.Destroy();
                    }
                }
            }

            Console.Out.WriteLine(PluginScanViewPayload.Serialize(answers));
            Console.Out.Flush();
        }
        catch (Exception error)
        {
            // The factory line is already delivered. A module that dies here keeps its entry,
            // without tags; that is the outcome this split exists to guarantee.
            //
            // The reason goes to stderr, not stdout: the parent reads stdout as a strict
            // two-line protocol, and a diagnostic that breaks it would cost the module its entry.
            try
            {
                Console.Error.WriteLine($"view-probe-failed: {error.GetType().Name}: {error.Message}");
                Console.Error.Flush();
            }
            catch
            {
                // Nothing left to say, and nothing worth failing the probe over.
            }
        }
    }

    /// <summary>The argument that asks one plugin, without a UI, whether it has an editor.</summary>
    public const string ViewProbeArgument = "--plugin-view-probe";

    /// <summary>
    /// Loads one plugin class and reports whether it creates an editor view.
    /// </summary>
    /// <remarks>
    /// "This plugin has no window to open" was being decided by whatever sentence the product made
    /// up, with no way to tell a plugin that refuses its editor from a host that asks wrongly. This
    /// role answers the question directly: it loads the class the way the bridge does, calls
    /// <c>createView("editor")</c>, and prints what came back. It exists for diagnosis, so it does
    /// not take the mutex, the tray or discovery, and it exits with a code rather than returning.
    /// </remarks>
    public static bool TryRunViewProbe(string[] args)
    {
        if (args.Length == 0 || !args[0].Equals(ViewProbeArgument, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            if (args.Length < 3)
            {
                Console.Out.WriteLine("usage: --plugin-view-probe <binary> <classIndex>");
                Console.Out.Flush();
                Environment.Exit(2);
                return true;
            }

            var entry = new PluginScanner().Inspect(args[1]);
            if (entry.Descriptor is null)
            {
                Console.Out.WriteLine($"scan-failed: {entry.Failure}");
                Console.Out.Flush();
                Environment.Exit(0);
                return true;
            }

            if (!int.TryParse(args[2], out int classIndex))
            {
                Console.Out.WriteLine($"bad-class-index: {args[2]}");
                Console.Out.Flush();
                Environment.Exit(2);
                return true;
            }

            var pluginClass = entry.Descriptor.Classes.FirstOrDefault(c => c.ClassIndex == classIndex);
            if (pluginClass is null)
            {
                Console.Out.WriteLine(
                    $"no-such-class: {classIndex} of {entry.Descriptor.Classes.Count}");
                Console.Out.Flush();
                Environment.Exit(0);
                return true;
            }

            var instance = Vst3ProcessorInstance.TryCreate(entry.Descriptor, pluginClass, out var failure);
            if (instance is null)
            {
                Console.Out.WriteLine($"create-failed: {failure}");
                Console.Out.Flush();
                Environment.Exit(0);
                return true;
            }

            try
            {
                // "editor" is the name the ABI defines, but plugins are not obliged to honour it:
                // some publish their view under "view", and a few accept an empty name. Trying the
                // three is cheaper than concluding that a plugin with a visible interface has none.
                bool created = false;
                IntPtr view = IntPtr.Zero;
                string? usedName = null;

                foreach (var name in new[] { "editor", "view", string.Empty })
                {
                    if (instance.TryCreateView(name, out view))
                    {
                        created = true;
                        usedName = name;
                        break;
                    }
                }

                Console.Out.WriteLine(
                    $"view: {(created ? "yes" : "no")}  handle: {view}  name: '{usedName}'  " +
                    $"reason: {instance.ViewFailure}");

                Console.Out.WriteLine(
                    $"  controller: {(instance.HasController ? (instance.HasSeparateController ? "separate" : "on the component") : "none")}  " +
                    $"connected: {instance.ControllerConnected} " +
                    $"(component qi {instance.ComponentConnectionQuery:X8}, controller qi {instance.ControllerConnectionQuery:X8})  " +
                    $"failure: {instance.ControllerFailure ?? "-"}  " +
                    $"parameters: {instance.ReadParameters().Count}");

                var componentIdentity = instance.ComponentIdentity;
                var controllerIdentity = instance.ControllerIdentity;
                Console.Out.WriteLine(
                    $"  component {componentIdentity.Object:X} vt={componentIdentity.Vtable:X}  " +
                    $"controller {controllerIdentity.Object:X} vt={controllerIdentity.Vtable:X}");

                foreach (var candidate in entry.Descriptor.Classes)
                {
                    Console.Out.WriteLine(
                        $"  class {candidate.ClassIndex}: {candidate.Name}  {candidate.ClassId}");
                }

                Console.Out.WriteLine(
                    $"  controller class: {instance.ControllerClassId ?? "-"}");
            }
            finally
            {
                instance.Destroy();
            }

            Console.Out.Flush();
            Environment.Exit(0);
        }
        catch (Exception ex)
        {
            Console.Out.WriteLine($"threw: {ex.GetType().Name}: {ex.Message}");
            Console.Out.Flush();
            Environment.Exit(0);
        }

        return true;
    }

    /// <summary>
    /// Runs the create probe when this invocation is a child asked whether one plugin can be
    /// created and process a block without taking the process down.
    /// </summary>
    /// <returns>True when the probe role was taken over.</returns>
    /// <remarks>
    /// The answer is one line on standard output and an exit code, because a module that faults
    /// cannot print anything: the exit code is how the parent tells "refused" from "died". The
    /// child never starts the product — no mutex, no tray, no discovery, no audio.
    /// </remarks>
    public static bool TryRunCreateProbe(string[] args)
    {
        if (!PluginCreateProbe.IsProbeInvocation(args))
        {
            return false;
        }

        Environment.Exit(PluginCreateProbe.RunAsChild(args));
        return true;
    }

    /// <summary>
    /// Runs the bridge until the parent asks it to stop or the application ends.
    /// </summary>
    /// <returns>
    /// True when the bridge role was taken over, in which case the caller must not continue with
    /// ordinary product startup.
    /// </returns>
    /// <remarks>
    /// The service loop gets its own thread, so this returns immediately and the dispatcher stays
    /// free to pump the messages a plugin editor needs. The server is kept alive by the dispatcher's
    /// shutdown notification rather than by a static field, so it cannot outlive the process that
    /// owns it.
    /// </remarks>
    public static bool TryRunBridge(string[] args, Dispatcher dispatcher)
    {
        if (!IsBridgeInvocation(args))
        {
            return false;
        }

        // Without an object name there is nothing to attach to. Returning false would drop the
        // process into ordinary product startup, which is the one thing a bridge must never do, so
        // the invocation is refused outright and the process ends.
        if (args.Length < 2 || string.IsNullOrWhiteSpace(args[1]))
        {
            return true;
        }

        var server = new PluginBridgeServer(args[1], dispatcher, new BridgeEditorSurface());

        try
        {
            server.Start();
        }
        catch (Exception)
        {
            server.Dispose();
            throw;
        }

        dispatcher.ShutdownStarted += (_, _) => server.Dispose();
        return true;
    }
}
