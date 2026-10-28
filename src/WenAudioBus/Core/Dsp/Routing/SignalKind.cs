namespace WenAudioBus.Core.Dsp.Routing;

/// <summary>
/// Where a signal in the graph comes from.
/// </summary>
/// <remarks>
/// <para>
/// The product has to keep three of these apart, and the reason is not tidiness: they answer
/// different questions and they cost different things.
/// </para>
/// <list type="bullet">
/// <item><description><see cref="ProcessLoopback"/> is one application's own render. This is what a
/// mixer track carries, and it is the only kind WEN can put a plugin on without that plugin also
/// affecting everything else on the machine.</description></item>
/// <item><description><see cref="EndpointLoopback"/> is a whole device's render. It carries every
/// application on that device, including WEN itself, so putting it back into the mix is a feedback
/// loop with one block of delay in it.</description></item>
/// <item><description><see cref="Master"/> is the sum, on its way to the device. It is ours — it
/// did not come from anywhere — and it is the one signal worth offering to something outside this
/// process.</description></item>
/// </list>
/// <para>
/// <see cref="HardwareInput"/> is a capture endpoint (V3-8) and <see cref="InternalBus"/> is a bus
/// fed from inside the mix. Both are listed so the set is closed: a signal that is not one of these
/// five is a signal the graph cannot place, and an unplaceable signal should be a compile-time
/// impossibility rather than a null check.
/// </para>
/// </remarks>
internal enum SignalKind
{
    /// <summary>One application's own render, taken by process loopback.</summary>
    ProcessLoopback = 0,

    /// <summary>A whole device's render, taken at the endpoint. Carries everything on it.</summary>
    EndpointLoopback = 1,

    /// <summary>A capture endpoint: a microphone or an interface input.</summary>
    HardwareInput = 2,

    /// <summary>A bus fed from inside the mix: a send's destination, or a sum of buses.</summary>
    InternalBus = 3,

    /// <summary>The master: the sum, on its way to the device. The signal offered to OBS.</summary>
    Master = 4,
}

/// <summary>
/// The naming and grouping rules that hang off <see cref="SignalKind"/>.
/// </summary>
/// <remarks>
/// The prefixes exist because a key is the only identity a track has, and two signals of different
/// kinds must never be able to land on the same key. Hardware inputs were specified as
/// <c>input:</c> and never to be confused with an application; the others follow the same shape so
/// the rule is one rule rather than a special case somebody has to remember.
/// </remarks>
internal static class SignalKinds
{
    /// <summary>The prefix a key of this kind carries.</summary>
    public static string Prefix(this SignalKind kind) => kind switch
    {
        SignalKind.ProcessLoopback => "app:",
        SignalKind.EndpointLoopback => "dev:",
        SignalKind.HardwareInput => "input:",
        SignalKind.InternalBus => "bus:",
        SignalKind.Master => "out:",
        _ => "?:",
    };

    /// <summary>Whether this kind arrives from outside the process: something had to be captured.</summary>
    public static bool IsCaptured(this SignalKind kind) => kind switch
    {
        SignalKind.ProcessLoopback => true,
        SignalKind.EndpointLoopback => true,
        SignalKind.HardwareInput => true,
        _ => false,
    };

    /// <summary>Whether this kind carries every application on a device rather than one of them.</summary>
    /// <remarks>
    /// The one distinction a user can hear: an endpoint loopback of the default device includes
    /// WEN's own output, so routing it back into the mix is a loop, and the product should be able
    /// to say so before the user hears it.
    /// </remarks>
    public static bool CarriesEverythingOnTheDevice(this SignalKind kind)
        => kind == SignalKind.EndpointLoopback;

    /// <summary>The kind a key belongs to, or null when the key carries no known prefix.</summary>
    public static SignalKind? KindOf(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        foreach (var kind in All)
        {
            if (key.StartsWith(kind.Prefix(), StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>Every kind, in the order they are numbered.</summary>
    public static IReadOnlyList<SignalKind> All { get; } =
    [
        SignalKind.ProcessLoopback,
        SignalKind.EndpointLoopback,
        SignalKind.HardwareInput,
        SignalKind.InternalBus,
        SignalKind.Master,
    ];
}
