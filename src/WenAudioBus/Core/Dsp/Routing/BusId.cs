namespace WenAudioBus.Core.Dsp.Routing;

/// <summary>
/// A bus, addressed by number.
/// </summary>
/// <remarks>
/// <para>
/// <b>Buses are numbered, not named.</b> SuperCollider's convention, and the reason it has there is
/// the reason it has here: a bus is a place audio is written to and read from, and a number is the
/// only name that survives being renamed, reordered, or handed to something outside this process. A
/// string path — <c>Master/Reverb</c> — can be typed wrong, can go stale when a user renames
/// something, and cannot be put in a protocol header without first agreeing on an encoding.
/// </para>
/// <para>
/// <b>Bus 0 is the master.</b> Not by convention but because "the master" is a claim about the
/// product: it is the sum that reaches the device, and it is the one signal offered to OBS. A number
/// that could move would turn every external reference to it into a guess, which is why the master
/// is fixed and every other bus is numbered from 1.
/// </para>
/// <para>
/// The vocabulary is Ardour's — a bus is a summing point, a track's <i>output</i> is the bus it
/// feeds, and a <i>send</i> is an extra copy to another bus — rather than a set of terms invented
/// for this product. An engineer who has used any DAW already knows what a send does; an invented
/// name for it is a thing they would have to learn before they could use it.
/// </para>
/// </remarks>
internal readonly record struct BusId(int Number)
{
    /// <summary>The master bus. The sum that reaches the device.</summary>
    public const int MasterNumber = 0;

    /// <summary>The highest bus number the space holds: <see cref="BusSpace.MaxBuses"/> - 1.</summary>
    public const int MaxNumber = BusSpace.MaxBuses - 1;

    /// <summary>The master bus, the one every track feeds unless it is routed elsewhere.</summary>
    public static BusId Master => new(MasterNumber);

    /// <summary>Whether this is the master bus.</summary>
    public bool IsMaster => Number == MasterNumber;

    /// <summary>Whether the number is one the bus space can hold.</summary>
    public bool IsValid => Number >= 0 && Number <= MaxNumber;

    /// <summary>How a bus names itself: <c>bus 0</c>, and <c>bus 0 (master)</c> for the master.</summary>
    public override string ToString() => IsMaster ? "bus 0 (master)" : $"bus {Number}";
}
