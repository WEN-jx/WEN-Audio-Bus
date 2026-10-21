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
