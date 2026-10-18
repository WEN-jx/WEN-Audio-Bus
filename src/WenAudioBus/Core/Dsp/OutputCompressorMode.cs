namespace WenAudioBus.Core.Dsp;

/// <summary>
/// Which compressor, if any, is looking after the output.
/// </summary>
/// <remarks>
/// <para>
/// A single choice rather than two independent switches, on purpose. The built-in compressor and a
/// compressor plugin on the master chain would otherwise be able to run at the same time, putting
/// two gain-reduction stages in series where each reacts to the other's output — a pumping artefact
/// nobody asked for. "One of these" makes that state unrepresentable rather than merely discouraged.
/// </para>
/// <para>
/// The recommended choice is <see cref="Native"/>: it is the low-overhead one (no plugin to install,
/// no isolated host process, no dependency on what happens to be in the user's plugin folder) and it
/// is what the one-button "balance the volumes" action turns on. <see cref="Plugin"/> exists for a
/// user who already owns a compressor they prefer.
/// </para>
/// </remarks>
internal enum OutputCompressorMode
{
    /// <summary>Nothing compresses the output.</summary>
    Off = 0,

    /// <summary>WEN's built-in compressor.</summary>
    Native = 1,

    /// <summary>A compressor plugin the user placed on the master chain.</summary>
    Plugin = 2,
}
