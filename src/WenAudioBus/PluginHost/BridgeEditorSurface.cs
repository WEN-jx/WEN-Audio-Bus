using WenAudioBus.Core.Plugins;
using WenAudioBus.Core.Plugins.Bridge;

namespace WenAudioBus.PluginHost;

/// <summary>
/// The bridge child's plugin editor, built on the same host the product uses.
/// </summary>
/// <remarks>
/// <para>
/// The editor lives in the bridge process, not in the product. That is not a convenience: a VST3
/// view is arbitrary native code that draws into a window, and the V2-0 measurement found that 18%
/// of qualified plugins take their host down. A GUI inside the product would put that risk back
/// where the bridge exists to remove it.
/// </para>
/// <para>
/// The surface is deliberately small — open, close, and whether one is open — so the bridge's core
/// never has to know what a window is.
/// </para>
/// </remarks>
internal sealed class BridgeEditorSurface : IPluginEditorSurface
{
    private PluginEditorHost? _host;

    /// <inheritdoc />
    public bool IsOpen => _host is { IsAttached: true };

    /// <inheritdoc />
    public bool Open(
        Vst3ProcessorInstance instance,
        IntPtr hostWindow,
        out IntPtr editorWindow,
        out string? failure)
    {
        failure = null;
        editorWindow = IntPtr.Zero;

        // A second open replaces the first rather than stacking windows: the user asked for this
        // plugin's editor, and two copies of it would be two places to edit one state.
        Close();

        var host = new PluginEditorHost();

        if (!host.TryOpen(instance, hostWindow))
        {
            failure = host.UnavailableReason ?? "the plugin did not create an editor";
            host.Dispose();
            return false;
        }

        // An embedded editor is already visible: it is a child of the product's surface, so the
        // product decides when the pane is shown. A top-level one has to be shown here.
        if (hostWindow == IntPtr.Zero)
        {
            host.SetVisible(true);
        }

        _host = host;
        editorWindow = host.WindowHandle;
        return true;
    }

    /// <inheritdoc />
    public void Close()
    {
        var host = _host;
        _host = null;

        // A view that throws on removal must not stop the window being destroyed, so the host's
        // own disposal already contains that; here it is only a matter of not leaking the host.
        try
        {
            host?.Dispose();
        }
        catch (Exception)
        {
            // Nothing useful can be done: the editor is being taken down either way.
        }
    }
}
