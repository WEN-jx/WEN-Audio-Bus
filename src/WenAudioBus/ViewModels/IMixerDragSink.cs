namespace WenAudioBus.ViewModels;

/// <summary>
/// A row that owns a slider gesture.
/// </summary>
/// <remarks>
/// <para>
/// While a gesture is in flight the value belongs to the pointer, not to the
/// model: a background update must never pull the thumb out from under the
/// user's hand.
/// </para>
/// <para>
/// Both an application channel (<see cref="AudioAppViewModel"/>) and the system
/// master volume row (<see cref="MasterVolumeViewModel"/>) implement this, which
/// is why the slider looks its drag sink up by interface rather than by concrete
/// type. One flag each, no state machine.
/// </para>
/// </remarks>
internal interface IMixerDragSink
{
    /// <summary>The user has taken hold of the slider.</summary>
    void BeginUserDrag();

    /// <summary>The user has let go; model updates apply normally again.</summary>
    void EndUserDrag();
}
