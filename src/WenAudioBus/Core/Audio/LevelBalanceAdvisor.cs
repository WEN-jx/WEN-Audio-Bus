namespace WenAudioBus.Core.Audio;

/// <summary>One application's current peak level, as the session meter last reported it.</summary>
/// <param name="Name">A display name for the application.</param>
/// <param name="Peak">Peak amplitude in [0, 1].</param>
internal readonly record struct SessionPeak(string Name, float Peak);

/// <summary>
/// What the advisor concluded, in terms the UI can show without re-deriving anything.
/// </summary>
/// <param name="Suggest">True when the user should be offered the output compressor.</param>
/// <param name="Reason">A sentence explaining the conclusion, whether or not it suggests anything.</param>
/// <param name="LoudestName">The loudest application's display name, when there is one.</param>
/// <param name="LoudestPeak">The loudest application's peak, in [0, 1].</param>
/// <param name="ReferencePeak">The level the loudest is being compared against, in [0, 1].</param>
/// <param name="SpreadDb">The gap between the two, in dB.</param>
internal readonly record struct LevelBalanceAdvice(
    bool Suggest,
    string Reason,
    string? LoudestName,
    float LoudestPeak,
    float ReferencePeak,
    float SpreadDb);

/// <summary>
/// Answers one question: are the applications playing right now so different in loudness that the
/// user should be offered the output compressor?
/// </summary>
/// <remarks>
/// <para>
/// This is a <b>hint</b>, and its whole design is about not crying wolf. A suggestion that appeared
/// every time two applications played would be noise, so the thresholds are set where ordinary
/// material — a browser and a media player at similar levels — stays quiet and only a genuine
/// mismatch is raised.
/// </para>
/// <para>
/// It is also deliberately careful about what counts as playing. An application whose peak sits at
/// the noise floor is not "a quiet application"; it is an application that is not playing, and
/// counting it would make almost every mix look wildly uneven.
/// </para>
/// </remarks>
internal static class LevelBalanceAdvisor
{
    /// <summary>Peak at or above which an application counts as playing (about −46 dBFS).</summary>
    public const float PlayingFloor = 0.005f;

    /// <summary>The gap, in dB, at which the mix is called uneven.</summary>
    public const float SpreadThresholdDb = 6f;

    /// <summary>The loudest application must also be genuinely loud (about −14 dBFS) to be worth balancing.</summary>
    public const float LoudPeak = 0.2f;

    public static LevelBalanceAdvice Assess(IReadOnlyList<SessionPeak> peaks)
    {
        var playing = new List<SessionPeak>();
        foreach (var peak in peaks)
        {
            if (peak.Peak >= PlayingFloor)
            {
                playing.Add(peak);
            }
        }

        if (playing.Count < 2)
        {
            return new LevelBalanceAdvice(
                false,
                "正在出声的软件不足两个，暂时不用平衡音量。",
                null,
                0f,
                0f,
                0f);
        }

        playing.Sort((a, b) => a.Peak.CompareTo(b.Peak));
        var loudest = playing[^1];

        // The lower median, not the quietest and not the mean: one barely-audible application should
        // not by itself make the mix look uneven, and taking the lower of the two middle values means
        // that with exactly two applications the quieter one is the reference — which is the whole
        // comparison the hint is about.
        var reference = playing[(playing.Count - 1) / 2];

        float spreadDb = ToDb(loudest.Peak) - ToDb(reference.Peak);
        bool suggest = spreadDb >= SpreadThresholdDb && loudest.Peak >= LoudPeak;

        string reason = suggest
            ? $"'{loudest.Name}' 明显更响（比中间水平高 {spreadDb:0.0} dB）。"
            : $"各软件音量比较接近（相差 {spreadDb:0.0} dB），按默认即可。";

        return new LevelBalanceAdvice(
            suggest,
            reason,
            loudest.Name,
            loudest.Peak,
            reference.Peak,
            spreadDb);
    }

    /// <summary>Peak amplitude as dBFS, with a floor so a silent session is not negative infinity.</summary>
    private static float ToDb(float peak) => peak > 0f ? 20f * MathF.Log10(peak) : -120f;
}
