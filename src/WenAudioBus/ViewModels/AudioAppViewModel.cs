using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using WenAudioBus.Core.Apps;
using WenAudioBus.Core.Dsp.Stages;
using WenAudioBus.Platform;

using WenAudioBus.Core.Theming;

namespace WenAudioBus.ViewModels;

/// <summary>
/// Observable presentation row for one observed application — one mixer channel.
/// </summary>
/// <remarks>
/// <para>
/// Mutable on purpose: the row instance is kept alive across model updates so
/// that a Slider the user is currently dragging is never replaced underneath
/// the pointer.
/// </para>
/// <para>
/// Contains no audio API surface. Volume/mute writes are delegated upward, so
/// the View and ViewModel never touch Core Audio directly.
/// </para>
/// <para>
/// The same instance backs both the compact panel and the full mixer, which is
/// what keeps the two in lockstep.
/// </para>
/// </remarks>
internal sealed class AudioAppViewModel : INotifyPropertyChanged, IMixerDragSink
{
    private static SolidColorBrush PlayingBrush => PaletteBrushes.For("AccentBrush");
    private static SolidColorBrush InactiveBrush => PaletteBrushes.For("WarningBrush");
    private static SolidColorBrush IdleBrush => PaletteBrushes.For("MutedTextBrush");
    private static SolidColorBrush ExitedBrush => PaletteBrushes.For("FaintTextBrush");
    private static SolidColorBrush EnabledBrush => PaletteBrushes.For("TextBrush");
    private static SolidColorBrush DisabledBrush => PaletteBrushes.For("FaintTextBrush");
    private static SolidColorBrush ChainOnBrush => PaletteBrushes.For("AccentBrush");
    private static SolidColorBrush ChainOffBrush => PaletteBrushes.For("MutedTextBrush");

    private readonly Action<string?, float> _setVolume;
    private readonly Action<string?, bool> _setMute;
    private readonly Action<bool>? _dragStateChanged;
    private readonly Action<string, float>? _setGain;
    private readonly Action? _audioChanged;

    /// <summary>Writes the whole application — every one of its sessions. V3-1.</summary>
    private readonly Action<string, float>? _setVolumeAll;
    private readonly Action<string, bool>? _setMuteAll;

    /// <summary>Writes this track's stereo balance through to the graph. V3-2.</summary>
    private readonly Action<string, float>? _setBalance;

    /// <summary>Writes this track's solo through to the graph. V3-2.</summary>
    private readonly Action<string, bool>? _setSolo;

    private readonly ObservableCollection<AudioSessionRowViewModel> _sessionRows = [];

    /// <summary>True while the model is being pushed into this row (prevents write-back).</summary>
    private bool _applyingModel;

    /// <summary>True while the user holds this channel's slider (see ClickSlider).</summary>
    private bool _userDraggingVolume;

    private string _displayName = "Unknown";
    private string _stateText = "Idle";
    private string _glyph = "\u25CB";
    private Brush _stateBrush = IdleBrush;
    private string _diagnosticText = string.Empty;
    private bool _isPlaying;
    private bool _volumeAvailable;
    private bool _isMixerEligible;
    private string _controlNote = string.Empty;
    private string _chainNote = string.Empty;
    private string _controlBadge = string.Empty;
    private float _volume = 1f;

    /// <summary>
    /// The last value the user chose for this row, held until the model reports
    /// it back.
    /// </summary>
    /// <remarks>
    /// The write to Windows is asynchronous (a coalesced write, then a Core Audio
    /// echo that updates the model), so for a short window after a gesture the
    /// model still carries the <i>previous</i> value. Without this the row would
    /// snap back to the old position the moment the user lets go and jump forward
    /// again when the echo lands — the "repeat" the fader used to show. The hold
    /// is released as soon as the model agrees, and expires on its own so a write
    /// that never reaches Windows cannot freeze the row on a phantom value.
    /// </remarks>
    private float _localVolume = float.NaN;
    private long _localVolumeTick;

    private const long LocalVolumeHoldMilliseconds = 2000;
    private bool _mute;
    private ImageSource? _icon;
    private bool _hasIcon;

    private float _gain = 1f;
    private bool _gainAvailable;
    private bool _hasInserts;
    private bool _captureActive;
    private float _balance;
    private bool _solo;
    private uint _processId;
    private string _insertText = "无插件";

    public AudioAppViewModel(
        AudioAppSnapshot snapshot,
        Action<string?, float> setVolume,
        Action<string?, bool> setMute,
        Action<bool>? dragStateChanged = null,
        Action<string, float>? setGain = null,
        Action? audioChanged = null,
        Action<string, float>? setVolumeAll = null,
        Action<string, bool>? setMuteAll = null,
        Action<string, float>? setBalance = null,
        Action<string, bool>? setSolo = null)
    {
        Key = snapshot.Key;
        _setVolume = setVolume;
        _setMute = setMute;
        _dragStateChanged = dragStateChanged;
        _setGain = setGain;
        _audioChanged = audioChanged;
        _setVolumeAll = setVolumeAll;
        _setMuteAll = setMuteAll;
        _setBalance = setBalance;
        _setSolo = setSolo;

        Apply(snapshot);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }

    /// <summary>Instance id of the session this row writes when it has only one, or null.</summary>
    public string? SessionInstanceId { get; private set; }

    /// <summary>
    /// The sessions under this track, one row each. Empty for an application whose
    /// sessions have all gone; more than one is the case M3 refused to control.
    /// </summary>
    public ObservableCollection<AudioSessionRowViewModel> SessionRows => _sessionRows;

    /// <summary>
    /// True when the track has several sessions worth drawing as separate rows.
    /// </summary>
    /// <remarks>
    /// Windows keeps one session per output endpoint for the sound the machine itself makes, so
    /// "System Sounds" arrives as three or four sessions with the same name and the same level —
    /// one for the speakers, one for the headphones, one for the HDMI out. Drawing them was three
    /// identical rows under one track, which reads as a bug because it is one: they are the same
    /// thing to the user, and the track's own fader already writes all of them. Those rows are
    /// therefore not drawn, and the track stands for the set.
    /// </remarks>
    public bool HasSessionRows => _sessionRows.Count > 1 && !IsSystemSounds;

    /// <summary>True when every session under this track belongs to the system-sounds group.</summary>
    private bool IsSystemSounds =>
        _sessionRows.Count > 0 && _sessionRows.All(row => row.ProcessId == 0);

    /// <summary>
    /// True when the track writes all of its sessions rather than one.
    /// </summary>
    /// <remarks>
    /// Deliberately not <see cref="HasSessionRows"/>: whether the rows are drawn and whether the
    /// fader writes the whole set are two different questions, and System Sounds is the case where
    /// the answers differ. Tying the write to the drawing is how a fader ends up moving one of the
    /// machine's sessions and leaving the others where they were.
    /// </remarks>
    private bool WritesAllSessions => _sessionRows.Count > 1;

    /// <summary>The process this identity is currently producing sound from, or zero.</summary>
    /// <remarks>
    /// Not part of identity — an application that restarts keeps its chain and its settings — but
    /// it is what a capture stream needs, so the row carries it for the audio path to read.
    /// </remarks>
    public uint ProcessId
    {
        get => _processId;
        private set
        {
            if (_processId == value)
            {
                return;
            }

            _processId = value;

            // Whether WEN can carry this application is decided entirely by this number, and two
            // controls are gated on it, so they are announced here rather than on every refresh.
            Raise(nameof(CanBeCarried));
            Raise(nameof(BalanceAvailable));
            Raise(nameof(BalanceBrush));
            Raise(nameof(SoloAvailable));
        }
    }

    /// <summary>
    /// True while WEN carries this application's audio through its own output.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When this is true the Windows session volume is no longer the user's fader: WEN holds the
    /// session near zero so the untouched original cannot be heard, restores the level inside its
    /// own graph, and the fader becomes WEN's gain. So the fader reads and writes the gain, the
    /// session volume is left alone, and the model's session value is not allowed to overwrite the
    /// row — it is WEN's pin, not the user's number.
    /// </para>
    /// <para>
    /// It also makes the fader available for a multi-session application: one capture covers the
    /// whole process tree, so the "several sessions, not controllable" rule stops applying the
    /// moment the application is carried.
    /// </para>
    /// </remarks>
    public bool CaptureActive
    {
        get => _captureActive;
        internal set
        {
            if (_captureActive == value)
            {
                return;
            }

            _captureActive = value;

            Raise(nameof(CaptureActive));
            Raise(nameof(FaderAvailable));
            RaiseFader();
        }
    }

    /// <summary>
    /// Takes the session's level over as WEN's gain when a capture starts.
    /// </summary>
    /// <remarks>
    /// Called by the mixer at the moment the sessions are lowered, with the level they had a moment
    /// earlier. Without it the handle would jump to 100% (or, worse, to the pinned near-zero level)
    /// the instant a plugin is added, and the level the user chose would be lost.
    /// </remarks>
    internal void SeedGainForCapture(float sessionVolume)
    {
        // A fader already past unity is WEN's own number, not the session's.
        if (_gain > 1.0005f)
        {
            return;
        }

        var seed = Math.Clamp(sessionVolume, 0f, 1f);
        if (Math.Abs(seed - _gain) < 1e-4f)
        {
            return;
        }

        _gain = seed;
        Raise(nameof(Gain));
        Raise(nameof(GainText));
        RaiseFader();
        _setGain?.Invoke(Key, _gain);
    }

    /// <summary>
    /// Mirrors a fader the graph already holds, without writing anything.
    /// </summary>
    /// <remarks>
    /// A restored chain carries its track's fader, and the restore writes that number straight into
    /// the mix. The row is the other copy of the same control: if it kept its own figure the handle
    /// would show a level the audio does not have, and the next touch would write the wrong number
    /// back over the saved one. So the row takes the graph's value when the graph is what changed.
    /// </remarks>
    internal void AdoptGain(float gain)
    {
        if (!float.IsFinite(gain))
        {
            return;
        }

        float clamped = GainStage.Sanitize(gain);
        if (Math.Abs(_gain - clamped) < 0.0005f)
        {
            return;
        }

        _gain = clamped;
        Raise(nameof(Gain));
        Raise(nameof(GainText));
        RaiseFader();
    }

    /// <summary>
    /// Takes the level that was just written back, without writing it to the session again.
    /// </summary>
    /// <remarks>
    /// Called when a capture ends. Until now the row's session value was WEN's pin, and that number
    /// must not survive the release: it is not the user's level, and a row left holding it would
    /// remember the pin as the application's volume (and as the chain's fader) on the next save.
    /// A fader past unity is WEN's own number and is kept, because that choice is the user's.
    /// </remarks>
    internal void AfterRelease(float sessionVolume)
    {
        _captureActive = false;
        _volume = Clamp(sessionVolume);

        if (_gain <= 1.0005f)
        {
            _gain = 1f;
        }

        Raise(nameof(CaptureActive));
        Raise(nameof(Gain));
        Raise(nameof(GainText));
        Raise(nameof(Volume));
        Raise(nameof(VolumeText));
        Raise(nameof(FaderAvailable));
        RaiseFader();
    }

    public string DisplayName
    {
        get => _displayName;
        private set => Set(ref _displayName, value);
    }

    public string StateText
    {
        get => _stateText;
        private set => Set(ref _stateText, value);
    }

    public string Glyph
    {
        get => _glyph;
        private set => Set(ref _glyph, value);
    }

    public Brush StateBrush
    {
        get => _stateBrush;
        private set => Set(ref _stateBrush, value);
    }

    public string DiagnosticText
    {
        get => _diagnosticText;
        private set => Set(ref _diagnosticText, value);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set => Set(ref _isPlaying, value);
    }

    /// <summary>
    /// True when the mixer may draw this application as a channel. Computed by
    /// the model (see AudioAppRegistry.MixerDisplayWindow); the row only shows it.
    /// </summary>
    public bool IsMixerEligible
    {
        get => _isMixerEligible;
        private set => Set(ref _isMixerEligible, value);
    }

    /// <summary>Application icon, or null when it could not be resolved.</summary>
    public ImageSource? Icon
    {
        get => _icon;
        private set => Set(ref _icon, value);
    }

    public bool HasIcon
    {
        get => _hasIcon;
        private set => Set(ref _hasIcon, value);
    }

    /// <summary>
    /// Stand-in shown when no icon could be resolved, so a channel always has a
    /// visual anchor. Segoe MDL2 Assets E767 (speaker).
    /// </summary>
    public string IconGlyph => "\uE767";

    public bool VolumeAvailable
    {
        get => _volumeAvailable;
        private set
        {
            if (Set(ref _volumeAvailable, value))
            {
                Raise(nameof(VolumeBrush));
                Raise(nameof(VolumeText));
                RaiseFader();
            }
        }
    }

    public string ControlNote
    {
        get => _controlNote;
        private set
        {
            if (Set(ref _controlNote, value))
            {
                Raise(nameof(HasControlNote));
            }
        }
    }

    public bool HasControlNote => _controlNote.Length > 0;

    /// <summary>
    /// Why this application's chain is not in the audio path, when it has one and is not.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A chain that is loaded but not carried is the failure the user reports as "the plugin does
    /// nothing": the rack opens, the controls move, and the sound is untouched because Windows is
    /// still playing the application straight to the device. There is no way to tell that from a
    /// broken plugin by listening, so the reason has to be on the strip.
    /// </para>
    /// <para>
    /// Empty when there is nothing to explain: no chain, or a chain that is being carried. Set by
    /// the mixer after each pass, because that is the only place that knows which applications it
    /// asked for and which ones it got.
    /// </para>
    /// </remarks>
    public string ChainNote
    {
        get => _chainNote;
        internal set
        {
            if (Set(ref _chainNote, value))
            {
                Raise(nameof(ChainInactive));
            }
        }
    }

    /// <summary>True when a loaded chain is not in the path.</summary>
    public bool ChainInactive => _chainNote.Length > 0;

    public Brush VolumeBrush => _volumeAvailable ? EnabledBrush : DisabledBrush;

    /// <summary>Session volume in [0, 1]. Two-way bound to the slider.</summary>
    /// <remarks>
    /// A non-finite value is rejected outright rather than clamped: a slider can
    /// hand back one when its geometry cannot be measured, and treating "no
    /// reading" as 0 would silently mute the application in Windows.
    /// </remarks>
    public float Volume
    {
        get => _volume;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            var clamped = Clamp(value);
            if (Math.Abs(_volume - clamped) < 0.0005f)
            {
                return;
            }

            _volume = clamped;
            Raise(nameof(Volume));
            Raise(nameof(VolumeText));
            RaiseFader();

            if (!_applyingModel)
            {
                _localVolume = clamped;
                _localVolumeTick = Environment.TickCount64;

                // One session: write it. Several: the track is the whole set, so
                // every session moves together. The sub-rows keep their own writes.
                if (WritesAllSessions && _setVolumeAll is not null)
                {
                    _setVolumeAll(Key, clamped);
                }
                else
                {
                    _setVolume(SessionInstanceId, clamped);
                }
            }
        }
    }

    /// <summary>
    /// Percentage label for the row. When the application has no controllable
    /// session there is no volume to report — showing the slider's default
    /// position as a real percentage would be inventing a value, so the row
    /// reads "--" instead.
    /// </summary>
    public string VolumeText => VolumeAvailable ? $"{Math.Round(_volume * 100)}%" : "--";

    /// <summary>Session mute state. Two-way bound to the mute toggle.</summary>
    public bool Mute
    {
        get => _mute;
        set
        {
            if (_mute == value)
            {
                return;
            }

            _mute = value;
            Raise(nameof(Mute));
            Raise(nameof(MuteGlyph));

            if (!_applyingModel)
            {
                if (_captureActive)
                {
                    // The session stays unmuted while it is carried; the mute belongs to WEN's own
                    // block, so the engine is told instead of Windows.
                    _audioChanged?.Invoke();
                }
                else if (WritesAllSessions && _setMuteAll is not null)
                {
                    _setMuteAll(Key, value);
                }
                else
                {
                    _setMute(SessionInstanceId, value);
                }
            }
        }
    }

    /// <summary>
    /// Mute / unmute glyph from the Segoe MDL2 Assets icon font (E767 volume,
    /// E74F mute). Deliberately not an emoji: the colour-emoji glyphs have no
    /// coverage in the default UI font and render as a placeholder box.
    /// </summary>
    public string MuteGlyph => _mute ? "\uE74F" : "\uE767";

    /// <summary>
    /// This channel's WEN gain, 0–200%, default 100%.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A second, separate volume.</b> <see cref="Volume"/> is the Windows session volume, which
    /// the operating system hard-caps at 0–100%. This one is WEN's own gain inside the mix graph,
    /// which is the only way past 100% — and it only affects audio that is actually flowing through
    /// WEN.
    /// </para>
    /// <para>
    /// The value belongs to the chain row, not to this row: the row shows it and forwards a change,
    /// exactly as it already does for volume and mute. Reading it back is the mixer's job, on the
    /// tick it already runs, so neither the row nor the panel grows a clock.
    /// </para>
    /// </remarks>
    public float Gain
    {
        get => _gain;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = GainStage.Sanitize(value);
            if (Math.Abs(_gain - clamped) < 0.0005f)
            {
                return;
            }

            _gain = clamped;
            Raise(nameof(Gain));
            Raise(nameof(GainText));
            RaiseFader();

            if (!_applyingModel)
            {
                _setGain?.Invoke(Key, clamped);
            }
        }
    }

    /// <summary>Gain as a percentage, the way a fader is read.</summary>
    public string GainText => $"{Math.Round(_gain * 100)}%";

    /// <summary>
    /// False when this identity has no track in the graph, so neither its balance nor its solo
    /// would do anything.
    /// </summary>
    /// <remarks>
    /// Both live in WEN's mix and not in Windows, so a channel that is not carried has neither.
    /// They become available the moment it is — which is what makes clicking them the act that
    /// carries the application, rather than a control that silently does nothing.
    /// </remarks>
    /// <remarks>
    /// Deliberately <b>not</b> gated on the track already existing. A balance and a solo are WEN's
    /// own operations and not Windows', so asking for either is a reason to carry the application —
    /// and a control that is disabled until something else happens first is a control the user has
    /// to know the internals to use. What it is gated on is whether the application can be carried
    /// at all: no process tree means there is nothing to capture, and that is System Sounds.
    /// </remarks>
    public bool BalanceAvailable => CanBeCarried;

    public Brush BalanceBrush => BalanceAvailable ? EnabledBrush : DisabledBrush;

    /// <summary>See <see cref="BalanceAvailable"/>.</summary>
    public bool SoloAvailable => CanBeCarried;

    /// <summary>
    /// Whether WEN could take this application's audio through its own graph.
    /// </summary>
    public bool CanBeCarried => _processId != 0 && _processId != (uint)Environment.ProcessId;

    /// <summary>False when this identity has no chain row, so its gain cannot be changed.</summary>
    public bool GainAvailable
    {
        get => _gainAvailable;
        private set
        {
            if (Set(ref _gainAvailable, value))
            {
                Raise(nameof(GainBrush));
                RaiseFader();
            }
        }
    }

    public Brush GainBrush => _gainAvailable ? EnabledBrush : DisabledBrush;

    /// <summary>
    /// Stereo balance, -1 (hard left) through 0 (untouched) to 1 (hard right).
    /// </summary>
    /// <remarks>
    /// <para>
    /// Balance and not pan: what WEN has is an application's finished stereo output, so the honest
    /// operation is attenuating one side. Panning would mean summing to mono and placing it, which
    /// discards an image the user never asked to lose.
    /// </para>
    /// <para>
    /// Like the gain, this only exists inside WEN's graph — there is no per-application stereo
    /// control in Windows to forward it to — so a change here is also a reason for the application
    /// to be carried. That is what <see cref="WantsWen"/> is for.
    /// </para>
    /// </remarks>
    public float Balance
    {
        get => _balance;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = value < -1f ? -1f : value > 1f ? 1f : value;
            if (Math.Abs(_balance - clamped) < 0.0005f)
            {
                return;
            }

            _balance = clamped;
            Raise(nameof(Balance));
            Raise(nameof(BalanceText));
            Raise(nameof(WantsWen));

            _setBalance?.Invoke(Key, clamped);
        }
    }

    /// <summary>The balance as it is read: <c>C</c>, <c>L37</c>, <c>R80</c>.</summary>
    public string BalanceText => Math.Abs(_balance) < BalanceClaimBand
        ? "C"
        : (_balance < 0f ? "L" : "R") + Math.Round(Math.Abs(_balance) * 100);

    /// <summary>
    /// Whether this channel is one of the soloed ones.
    /// </summary>
    /// <remarks>
    /// Solo lives in the sum, not in Windows, so it can only apply to the channels WEN carries —
    /// asking for it is itself a reason to carry this application. It is a property of the whole
    /// mix and not of one track: the mix decides, once per block, from every track's answer.
    /// </remarks>
    public bool Solo
    {
        get => _solo;
        set
        {
            if (_solo == value)
            {
                return;
            }

            _solo = value;
            Raise(nameof(Solo));
            Raise(nameof(WantsWen));

            _setSolo?.Invoke(Key, value);
        }
    }

    /// <summary>
    /// Whether this application needs to go through WEN's own graph.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Three reasons, and they are the only three: it has a plugin, its fader is past what Windows
    /// allows, or the user has asked for a balance or a solo that only exists inside the mix. The
    /// audio path carries exactly these and leaves everything else untouched, which is the product's
    /// whole boundary — so this one predicate is also the definition of that boundary.
    /// </para>
    /// <para>
    /// <b>Both thresholds are the ones the strip already draws.</b> The fader's reading is rounded to
    /// whole percent, so anything inside half a percent of unity reads "100%"; the balance reads
    /// "C" until it is off centre by <see cref="BalanceClaimBand"/>. Asking for a stricter test than
    /// the one the user can see is how a channel gets carried for a number that looks like nothing
    /// happened: a balance left at −0.2% by a click on the pan handle, or a fader at 100.3%, would
    /// claim the application forever — and claiming it means its Windows slider is held at the
    /// bottom, out of sight of the surface that says why.
    /// </para>
    /// </remarks>
    public bool WantsWen =>
        HasInserts || _gain > GainClaimBand || _solo || Math.Abs(_balance) >= BalanceClaimBand;

    /// <summary>
    /// How far past unity a fader has to be before it is a reason to carry the application.
    /// </summary>
    /// <remarks>
    /// Half a percent: the resolution of the fader's own reading, which rounds to whole percent.
    /// Below it the strip says 100% and nothing audible was asked for.
    /// </remarks>
    internal const float GainClaimBand = 1.005f;

    /// <summary>
    /// How far off centre a balance has to be before it is a reason to carry the application.
    /// </summary>
    /// <remarks>
    /// The same band <see cref="BalanceText"/> uses to decide between "C" and "L"/"R". A pan the
    /// strip reports as centred is not a pan, so it cannot be the reason a channel was taken over.
    /// </remarks>
    internal const float BalanceClaimBand = 0.005f;

    /// <summary>
    /// The channel's one fader, 0–200%. 100% is unity (0 dB).
    /// </summary>
    /// <remarks>
    /// <para>
    /// One control, two mechanisms, because there are two real ceilings: Windows caps an
    /// application's own volume at 100%, and WEN's gain is the only way past it. Up to 100% the
    /// fader is the Windows session volume — that is the part that works today, and it must keep
    /// working. Past 100% the session is left at full and the rest is WEN's gain inside the mix
    /// graph, which is the +6 dB of headroom the product allows (GainStage.MaxGain).
    /// </para>
    /// <para>
    /// The two parts are never both in play: whichever half the fader is in, the other is written
    /// back to its neutral value, so there is exactly one number a user is moving.
    /// </para>
    /// </remarks>
    public float Fader
    {
        get => _captureActive ? _gain : _gain > 1f ? _gain : _volume;
        set
        {
            if (!float.IsFinite(value))
            {
                return;
            }

            float clamped = GainStage.Sanitize(value);
            if (Math.Abs(Fader - clamped) < 0.0005f)
            {
                return;
            }

            if (_captureActive)
            {
                // WEN owns the signal: the whole 0–200% is its own gain, and the session volume is
                // the pin, so it must not be written from here.
                Gain = clamped;
            }
            else if (clamped > 1f)
            {
                Volume = 1f;
                Gain = clamped;
            }
            else
            {
                Gain = 1f;
                Volume = clamped;
            }

            RaiseFader();
            _audioChanged?.Invoke();
        }
    }

    /// <summary>
    /// The fader's reading. Below 100% it is the session volume and shows "--" when there is no
    /// session to read; above it the boost is WEN's own, so it is shown with its decibels.
    /// </summary>
    public string FaderText
    {
        get
        {
            float fader = Fader;

            if (fader > 1.0005f)
            {
                return $"{Math.Round(fader * 100)}%  +{20.0 * Math.Log10(fader):0.0} dB";
            }

            return _captureActive || VolumeAvailable ? $"{Math.Round(fader * 100)}%" : "--";
        }
    }

    /// <summary>
    /// Whether the fader has anything to move.
    /// </summary>
    /// <remarks>
    /// A session is what both halves act on: below unity the fader writes the session volume, above
    /// it, WEN's gain for the same session. A row with no session therefore has no fader — a
    /// control that can be dragged while nothing changes is worse than a dimmed one, which is the
    /// rule the V1 strip already followed.
    /// </remarks>
    public bool FaderAvailable => _captureActive || VolumeAvailable;

    /// <summary>What the strip's insert line says: how many plugins this channel's chain holds.</summary>
    public string InsertText
    {
        get => _insertText;
        private set => Set(ref _insertText, value);
    }

    /// <summary>True when the chain holds at least one plugin, so the insert line reads as active.</summary>
    public bool HasInserts
    {
        get => _hasInserts;
        private set
        {
            if (Set(ref _hasInserts, value))
            {
                Raise(nameof(InsertBrush));
            }
        }
    }

    public Brush InsertBrush => _hasInserts ? ChainOnBrush : ChainOffBrush;

    /// <summary>
    /// The most insert cells a strip will ever show.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The strip is not a chain editor: it shows the chain and one place to add to it. So the cells
    /// are the plugins in order plus exactly one empty cell at the end — one plugin means one cell
    /// and one empty one, two mean two and one, and so on — rather than a fixed rack of empty cells
    /// waiting for something that may never come.
    /// </para>
    /// <para>
    /// This is the ceiling that keeps a long chain from growing the compact panel. Past it the last
    /// cell counts what does not fit and opens the chain, so nothing is hidden silently; the full
    /// list stays in the rack.
    /// </para>
    /// </remarks>
    public const int InsertSlotCount = 4;

    /// <summary>The strip's insert cells, from the top: the plugins, then one empty cell.</summary>
    public ObservableCollection<InsertSlotViewModel> Inserts { get; } = new();

    /// <summary>
    /// Tells the row the user has taken hold of its slider. While this is set,
    /// model-driven volume updates are ignored so a background reconcile cannot
    /// pull the thumb away from the pointer.
    /// </summary>
    /// <remarks>
    /// The mixer is told as well: while any channel is being dragged, the
    /// channel collections stop being re-ordered, because moving a channel
    /// re-generates its container and would destroy the very slider under the
    /// pointer. One flag each, no state machine.
    /// </remarks>
    public void BeginUserDrag()
    {
        if (_userDraggingVolume)
        {
            return;
        }

        _userDraggingVolume = true;
        _dragStateChanged?.Invoke(true);
    }

    /// <summary>
    /// Releases the interaction lock. Model updates apply normally again, and the
    /// mixer is free to re-order the channels.
    /// </summary>
    public void EndUserDrag()
    {
        if (!_userDraggingVolume)
        {
            return;
        }

        _userDraggingVolume = false;
        _dragStateChanged?.Invoke(false);
    }

    /// <summary>Pushes a fresh model snapshot into this row without writing back to Windows.</summary>
    public void Apply(AudioAppSnapshot snapshot)
    {
        _applyingModel = true;
        try
        {
            DisplayName = snapshot.DisplayName;
            IsPlaying = snapshot.State == AppState.Playing;
            IsMixerEligible = snapshot.IsMixerEligible;

            StateText = snapshot.State switch
            {
                AppState.Playing => "Playing",
                AppState.Inactive => "Inactive",
                AppState.Idle => "Idle",
                AppState.Exited => "Exited",
                _ => snapshot.State.ToString(),
            };

            StateBrush = snapshot.State switch
            {
                AppState.Playing => PlayingBrush,
                AppState.Inactive => InactiveBrush,
                AppState.Idle => IdleBrush,
                _ => ExitedBrush,
            };

            // Filled dot for apps that are actually producing sound, hollow otherwise.
            Glyph = IsPlaying ? "\u25CF" : "\u25CB";

            // The application's own mark, not a speaker standing in for one. Two routes are tried
            // (see AppIconProvider): the image file, and the window the process is already drawing.
            // The second one can only answer once that window exists, so a strip that came up
            // without a mark asks again on a later refresh rather than keeping the stand-in for the
            // rest of the run - a game client's logo arrives when its launcher finishes loading.
            if (_icon is null)
            {
                var resolved = AppIconProvider.Get(snapshot.ExecutablePath, (int)snapshot.ProcessId);
                if (resolved is not null)
                {
                    Icon = resolved;
                    HasIcon = true;
                }
            }

            SessionInstanceId = snapshot.PrimarySessionInstanceId;
            ProcessId = snapshot.ProcessId;
            VolumeAvailable = snapshot.VolumeAvailable;
            ControlNote = DescribeUnavailability(snapshot);
            ControlBadge = DescribeBadge(snapshot);

            ApplySessionRows(snapshot);

            // System Sounds is one thing to the user whatever Windows splits it into, so it is not
            // labelled with a session count either: "多会话 3" over a track with no rows under it is
            // the same noise the rows were.
            if (IsSystemSounds)
            {
                ControlBadge = string.Empty;
            }

            // User interaction wins: while a drag is in flight the pointer owns
            // the value, not the model. Just after a drag the row's own value is
            // kept until the model's echo catches up, so the thumb does not snap
            // back to a stale reading and then jump forward again.
            if (!_userDraggingVolume && !_captureActive)
            {
                var volume = Clamp(snapshot.Volume);
                bool holdLocal = !float.IsNaN(_localVolume)
                    && Math.Abs(volume - _localVolume) >= 0.0005f
                    && Environment.TickCount64 - _localVolumeTick < LocalVolumeHoldMilliseconds;

                if (!holdLocal)
                {
                    _localVolume = float.NaN;
                    if (Math.Abs(_volume - volume) >= 0.0005f)
                    {
                        _volume = volume;
                        Raise(nameof(Volume));
                        Raise(nameof(VolumeText));
                        RaiseFader();
                    }
                }
            }

            if (!_captureActive && _mute != snapshot.Mute)
            {
                _mute = snapshot.Mute;
                Raise(nameof(Mute));
                Raise(nameof(MuteGlyph));
            }

            // Diagnostic only. Never part of identity, never persisted.
            DiagnosticText = snapshot.State == AppState.Exited
                ? $"PID {snapshot.ProcessId}  ·  sessions 0  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}"
                : $"PID {snapshot.ProcessId}  ·  sessions {snapshot.SessionCount}  ·  first {snapshot.FirstSeen:HH:mm:ss}  ·  last {snapshot.LastSeen:HH:mm:ss}";
        }
        finally
        {
            _applyingModel = false;
        }
    }

    /// <summary>Pushes the chain's gain into the row, without writing it back.</summary>
    internal void ApplyGain(bool available, float gain)
    {
        GainAvailable = available;

        float clamped = GainStage.Sanitize(gain);
        if (Math.Abs(_gain - clamped) >= 0.0005f)
        {
            _gain = clamped;
            Raise(nameof(Gain));
            Raise(nameof(GainText));
            RaiseFader();
        }
    }

    /// <summary>
    /// Takes the balance and the solo the graph already holds, without writing them back.
    /// </summary>
    internal void ApplyBalance(float balance, bool solo)
    {
        float clamped = float.IsFinite(balance) ? Math.Clamp(balance, -1f, 1f) : 0f;
        if (Math.Abs(_balance - clamped) >= 0.0005f)
        {
            _balance = clamped;
            Raise(nameof(Balance));
            Raise(nameof(BalanceText));
            Raise(nameof(WantsWen));
        }

        if (_solo != solo)
        {
            _solo = solo;
            Raise(nameof(Solo));
            Raise(nameof(WantsWen));
        }
    }

    /// <summary>Records how many plugins this channel's chain holds.</summary>
    internal void ApplyChain(int pluginCount)
    {
        HasInserts = pluginCount > 0;
        InsertText = pluginCount > 0 ? $"{pluginCount} 个插件" : "无插件";
    }

    /// <summary>
    /// Fills the strip's insert cells from the channel's chain.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The cells are the chain and one place to add to it: the plugins in order, then exactly one
    /// empty cell. One plugin reads as one cell plus an empty one, two as two plus an empty one, and
    /// a channel with nothing on it reads as a single empty cell — the strip is not a rack of empty
    /// slots waiting for something that may never come.
    /// </para>
    /// <para>
    /// Called on the refresh the mixer already runs, so an unchanged chain changes nothing: the same
    /// cell objects are kept while their count and contents match, and a cell is only created when
    /// the chain's length changes. A cell replaced on every refresh would take the user's click with
    /// it. Pass null when the channel has no chain row.
    /// </para>
    /// </remarks>
    internal void ApplyChain(IReadOnlyList<PluginSlotViewModel>? slots)
    {
        int count = slots?.Count ?? 0;

        // Past the ceiling the strip shows the plugins that fit plus a cell that counts the rest,
        // because a long chain must not silently lose its tail.
        bool overflow = count >= InsertSlotCount;
        int desired = overflow ? InsertSlotCount : count + 1;
        int shown = overflow ? InsertSlotCount - 1 : count;

        while (Inserts.Count > desired)
        {
            Inserts.RemoveAt(Inserts.Count - 1);
        }

        while (Inserts.Count < desired)
        {
            Inserts.Add(new InsertSlotViewModel(Inserts.Count, Key));
        }

        for (int i = 0; i < desired; i++)
        {
            if (overflow && i == InsertSlotCount - 1)
            {
                Inserts[i].FillOverflow(count - shown);
            }
            else if (slots is not null && i < shown)
            {
                Inserts[i].Fill(slots[i].InstanceKey, slots[i].Name);
            }
            else
            {
                Inserts[i].Clear();
            }
        }

        HasInserts = count > 0;
        InsertText = count > 0 ? $"{count} 个插件" : "无插件";
    }

    /// <summary>
    /// The same reason as <see cref="ControlNote"/>, short enough for a strip.
    /// </summary>
    /// <remarks>
    /// The strip is 112 px wide: the full sentence ("...本阶段不支持控制（待产品确认聚合规则）")
    /// wraps to four lines and pushes the fader up. The strip shows the badge, the tooltip and the
    /// rack's diagnostics carry the whole sentence. One fact, two lengths, one source.
    /// </remarks>
    public string ControlBadge
    {
        get => _controlBadge;
        private set
        {
            if (Set(ref _controlBadge, value))
            {
                Raise(nameof(HasControlBadge));
            }
        }
    }

    public bool HasControlBadge => _controlBadge.Length > 0;

    /// <summary>
    /// Keeps the sub-rows in step with the model: same instances, updated in place, so a
    /// slider the user is holding is never replaced mid-gesture.
    /// </summary>
    private void ApplySessionRows(AudioAppSnapshot snapshot)
    {
        var rows = snapshot.SessionRows;

        // Rows that no longer exist are dropped from the end, so the surviving ones
        // keep their identity and their in-flight gestures.
        for (var i = _sessionRows.Count - 1; i >= 0; i--)
        {
            if (!rows.Any(row => string.Equals(row.InstanceId, _sessionRows[i].InstanceId, StringComparison.Ordinal)))
            {
                _sessionRows.RemoveAt(i);
            }
        }

        foreach (var row in rows)
        {
            var existing = _sessionRows.FirstOrDefault(r =>
                string.Equals(r.InstanceId, row.InstanceId, StringComparison.Ordinal));

            if (existing is null)
            {
                _sessionRows.Add(new AudioSessionRowViewModel(row, _setVolume, _setMute));
            }
            else
            {
                existing.Apply(row);
            }
        }

        Raise(nameof(HasSessionRows));
    }

    private static string DescribeUnavailability(AudioAppSnapshot snapshot) => snapshot.VolumeAvailability switch
    {
        VolumeControlAvailability.Available => string.Empty,
        VolumeControlAvailability.MultipleSessions =>
            snapshot.SessionsDisagree
                ? $"多 Session（{snapshot.SessionCount}）· 各会话当前值不同，拖动轨道会统一写入全部"
                : $"多 Session（{snapshot.SessionCount}）· 拖动轨道统一写入全部",
        VolumeControlAvailability.SessionHasNoVolume => "该 Session 未提供音量控制",
        _ => "无活动 Session",
    };

    private static string DescribeBadge(AudioAppSnapshot snapshot) => snapshot.VolumeAvailability switch
    {
        VolumeControlAvailability.Available => string.Empty,
        VolumeControlAvailability.MultipleSessions =>
            snapshot.SessionsDisagree ? $"多会话 {snapshot.SessionCount} · 值不同" : $"多会话 {snapshot.SessionCount}",
        VolumeControlAvailability.SessionHasNoVolume => "无音量控制",
        _ => "无活动 Session",
    };

    /// <summary>Clamps to [0, 1]; defends against NaN / Infinity.</summary>
    private static float Clamp(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value))
        {
            return 0f;
        }

        if (value < 0f)
        {
            return 0f;
        }

        return value > 1f ? 1f : value;
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        Raise(name);
        return true;
    }

    private void Raise(string? propertyName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>
    /// Announces the one fader whenever either half of it moves — a model reading, a write of the
    /// user's, or the availability of one half changing.
    /// </summary>
    private void RaiseFader()
    {
        Raise(nameof(Fader));
        Raise(nameof(FaderText));
        Raise(nameof(FaderAvailable));
    }

}
