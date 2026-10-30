namespace WenAudioBus.Core.Audio;

/// <summary>Which virtual cable a pair of endpoints belongs to.</summary>
/// <remarks>
/// <para>
/// <b>Why this is an enum rather than a bool.</b> "A virtual cable is installed" is not the useful
/// fact; <i>which</i> one is, because each vendor names its endpoints differently and a product that
/// guessed wrong would record from the wrong side of the cable — which sounds exactly like silence,
/// and silence is the failure this whole feature exists to avoid.
/// </para>
/// <para>
/// <b>No member of this type is a security boundary.</b> See <see cref="VirtualCableProbe"/> for why
/// detection is a convenience, not a guarantee.
/// </para>
/// </remarks>
internal enum VirtualCableKind
{
    /// <summary>Nothing was found, or what was found cannot be used as a cable.</summary>
    None = 0,

    /// <summary>VB-Audio VB-CABLE. Free, signed, and the only one whose licence allows bundling.</summary>
    VbCable,

    /// <summary>VB-Audio VoiceMeeter. The virtual endpoints exist even when the mixer is closed.</summary>
    VoiceMeeter,

    /// <summary>Muzychenko Virtual Audio Cable. Commercial, trial inserts a spoken reminder.</summary>
    VirtualAudioCable,

    /// <summary>Scream. Deliberately not bridgeable — it has no capture side at all.</summary>
    Scream,
}

/// <summary>
/// A virtual cable that is present on this machine, described in the terms the bridge needs.
/// </summary>
/// <param name="Kind">Which product it is.</param>
/// <param name="PlaybackName">
/// The endpoint another application selects as its <i>output</i> to send audio into the cable.
/// This is the name the user has to be told, so it is carried here rather than looked up again.
/// </param>
/// <param name="CaptureId">
/// The endpoint this product records from, or null when the cable cannot be recorded. A cable is a
/// pair: audio written into the playback side comes out of the capture side. Recording the playback
/// side instead yields nothing, because it is where audio goes in.
/// </param>
/// <param name="CaptureName">The capture endpoint's friendly name, for the same reason as above.</param>
/// <param name="DownloadUrl">
/// The vendor's own page. The product links to it and never mirrors the installer: fetching and
/// running someone else's driver package is redistribution, which is the one thing the free
/// arrangements do not permit.
/// </param>
internal sealed record VirtualCable(
    VirtualCableKind Kind,
    string PlaybackName,
    string? CaptureId,
    string? CaptureName,
    string DownloadUrl)
{
    /// <summary>True when this cable can actually be recorded from.</summary>
    public bool IsBridgeable => !string.IsNullOrEmpty(CaptureId);

    /// <summary>
    /// The device key an input track would carry, so a bridged cable behaves like any other input.
    /// </summary>
    /// <remarks>
    /// Reusing <see cref="InputDevice.KeyFor"/> rather than inventing a <c>cable:</c> namespace is
    /// deliberate: once the bridge is running, the cable <i>is</i> an input, and giving it a second
    /// identity would mean two code paths that can disagree about which device is open.
    /// </remarks>
    public string? InputKey => CaptureId is null ? null : InputDevice.KeyFor(CaptureId);
}

/// <summary>
/// Finds a virtual cable on this machine, if there is one.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is name matching, and that is a considered choice.</b> Windows exposes an endpoint's
/// friendly name cheaply, but not the driver that backs it: the endpoint id is a GUID wrapper around
/// the audio engine's own object, and reaching the underlying kernel filter means activating an
/// <c>IDeviceTopology</c> and walking its connectors — a lot of COM for a question whose wrong answer
/// costs one sentence of UI text. A user who renames "CABLE Output" to something else loses detection
/// and falls back to picking the device by hand, which is where the product was before this existed.
/// </para>
/// <para>
/// <b>Nothing here grants permission or takes a decision.</b> A virtual cable is just a device. The
/// product does not install one, does not carry one, and does not hide the fact that it is someone
/// else's — if a cable is found, the user is told whose it is and where it came from, which is
/// exactly what the donationware terms ask for and also what an honest UI would say anyway.
/// </para>
/// <para>
/// <b>Scream is listed but never bridgeable.</b> It presents a playback endpoint and sends what plays
/// into it over the network; there is no capture endpoint on the sending machine, so there is nothing
/// to record. Including it means the product can say "this one won't work, here's why" instead of
/// silently finding nothing.
/// </para>
/// </remarks>
internal static class VirtualCableProbe
{
    /// <summary>
    /// The endpoint names each product installs. Matched case-insensitively as a substring, because
    /// vendors append their own suffixes and occasionally localise the prefix.
    /// </summary>
    /// <remarks>
    /// Scream's entry has an empty capture pattern on purpose; see the class remarks.
    /// </remarks>
    private static readonly KnownCable[] Known =
    [
        new(VirtualCableKind.VbCable, "CABLE Input", "CABLE Output", "https://vb-cable.com"),
        new(VirtualCableKind.VoiceMeeter, "VoiceMeeter Input", "VoiceMeeter Output", "https://vb-audio.com/Voicemeeter/"),
        new(VirtualCableKind.VirtualAudioCable, "Line 1", "Line 1", "https://vac.muzychenko.net"),
        new(VirtualCableKind.Scream, "Scream", string.Empty, "https://github.com/duncanthrax/scream"),
    ];

    /// <summary>
    /// Looks for a cable among the devices already enumerated, preferring bridges that work.
    /// </summary>
    /// <remarks>
    /// The lists are passed in rather than read here so that this stays a pure function: the caller
    /// already enumerates for its own panel, and a second enumeration would be a second chance for the
    /// two lists to disagree about what is plugged in.
    /// </remarks>
    public static VirtualCable? Find(
        IEnumerable<OutputDevice> playback,
        IEnumerable<InputDevice> capture)
    {
        var captures = capture.ToList();
        VirtualCable? unusable = null;

        foreach (var known in Known)
        {
            var render = playback.FirstOrDefault(device =>
                device.IsPresent && device.Name.Contains(known.Playback, StringComparison.OrdinalIgnoreCase));

            if (render is null)
            {
                continue;
            }

            var sink = known.Capture.Length == 0
                ? null
                : captures.FirstOrDefault(device =>
                    device.IsPresent && device.Name.Contains(known.Capture, StringComparison.OrdinalIgnoreCase));

            var cable = new VirtualCable(
                known.Kind,
                render.Name,
                sink?.Id,
                sink?.Name,
                known.Url);

            if (cable.IsBridgeable)
            {
                return cable;
            }

            // A playback side with no capture side is a real installation that this product cannot
            // use. Held rather than discarded so the UI can explain the difference between "not
            // installed" and "installed but not a cable".
            unusable ??= cable;
        }

        return unusable;
    }

    /// <summary>
    /// The order virtual cables should be preferred in, when more than one is installed.
    /// </summary>
    /// <remarks>
    /// VB-CABLE first because it is the only one whose licence permits redistribution — if the product
    /// ever grows a bundled mode, the cable it bundles should be the one it is already using. VAC last
    /// because its unlicensed build inserts spoken reminders into the stream, which would be recorded.
    /// </remarks>
    public static int Preference(VirtualCableKind kind) => kind switch
    {
        VirtualCableKind.VbCable => 0,
        VirtualCableKind.VoiceMeeter => 1,
        VirtualCableKind.VirtualAudioCable => 2,
        _ => 3,
    };

    private sealed record KnownCable(
        VirtualCableKind Kind,
        string Playback,
        string Capture,
        string Url);
}
