using System.Text;

namespace WenBusRouter;

// ============================================================================
//  V2-11 — warm-standby source switching with runtime sample alignment.
//
//  Everything in this file is pure DSP: no WASAPI, no device state. It can be
//  exercised deterministically (see WarmSelftest) which is how the algorithm is
//  verified on a machine where the target topology (VB-CABLE) is still absent.
// ============================================================================

/// <summary>
/// Interleaved float delay line addressed by <b>absolute</b> frame index. A source
/// writes at its own cursor; the engine reads a range <c>[absStart, absStart+frames)</c>.
/// Samples the source never produced (it stopped, or has not produced them yet) read
/// as zero — so a dead tap fades to silence instead of replaying stale audio.
/// </summary>
internal sealed class DelayLine
{
    private readonly float[] _buf;
    private readonly int _ch;
    private readonly int _cap;
    private long _written;      // frames ever pushed (== next absolute index)
    private long _oldestAbs;    // oldest absolute index still held

    public DelayLine(int capacityFrames, int channels)
    {
        if (capacityFrames < 2) throw new ArgumentOutOfRangeException(nameof(capacityFrames));
        _cap = capacityFrames;
        _ch = channels;
        _buf = new float[capacityFrames * channels];
    }

    public long Written => _written;
    public int Capacity => _cap;

    public void Push(float[] src, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            long abs = _written + i;
            int pos = (int)(abs % _cap) * _ch;
            int s = i * _ch;
            for (int c = 0; c < _ch; c++) _buf[pos + c] = src[s + c];
        }
        _written += frames;
        if (_written - _cap > _oldestAbs) _oldestAbs = _written - _cap;
    }

    /// <summary>Advances the cursor with <paramref name="frames"/> of silence (a tap that was absent).</summary>
    public void AdvanceZeros(int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            long abs = _written + i;
            int pos = (int)(abs % _cap) * _ch;
            for (int c = 0; c < _ch; c++) _buf[pos + c] = 0f;
        }
        _written += frames;
        if (_written - _cap > _oldestAbs) _oldestAbs = _written - _cap;
    }

    /// <summary>
    /// Reads <paramref name="frames"/> frames starting at absolute index
    /// <paramref name="absStart"/>. Anything outside what the source produced is zero.
    /// </summary>
    public int Read(float[] dst, int frames, long absStart, out int missing)
    {
        missing = 0;
        for (int i = 0; i < frames; i++)
        {
            long abs = absStart + i;
            int d = i * _ch;
            if (abs < _oldestAbs || abs >= _written)
            {
                for (int c = 0; c < _ch; c++) dst[d + c] = 0f;
                missing++;
            }
            else
            {
                int pos = (int)(abs % _cap) * _ch;
                for (int c = 0; c < _ch; c++) dst[d + c] = _buf[pos + c];
            }
        }
        return frames - missing;
    }

    /// <summary>
    /// Reads <paramref name="frames"/> frames starting at a fractional absolute index
    /// <paramref name="absStart"/>, linearly interpolating between neighbouring samples.
    /// Used to hold sub-sample alignment and to chase slow clock drift smoothly.
    /// </summary>
    public int ReadInterp(float[] dst, int frames, double absStart, out int missing)
    {
        int i0 = (int)Math.Floor(absStart);
        double frac = absStart - i0;
        missing = 0;
        for (int i = 0; i < frames; i++)
        {
            long a0 = i0 + i;
            int d = i * _ch;
            bool have0 = a0 >= _oldestAbs && a0 < _written;
            bool have1 = a0 + 1 >= _oldestAbs && a0 + 1 < _written;
            if (!have0) missing++;
            int p0 = have0 ? (int)(a0 % _cap) * _ch : -1;
            int p1 = have1 ? (int)((a0 + 1) % _cap) * _ch : -1;
            for (int c = 0; c < _ch; c++)
            {
                float v0 = p0 >= 0 ? _buf[p0 + c] : 0f;
                float v1 = p1 >= 0 ? _buf[p1 + c] : 0f;
                dst[d + c] = (float)(v0 * (1 - frac) + v1 * frac);
            }
        }
        return frames - missing;
    }

    public void Clear()
    {
        Array.Clear(_buf, 0, _buf.Length);
        _written = 0; _oldestAbs = 0;
    }
}

/// <summary>Rolling mono history addressed by absolute frame index.</summary>
internal sealed class MonoHistory
{
    private readonly List<float> _d = new();
    private long _base;                 // absolute frame index of _d[0]

    public long Start => _base;
    public long End => _base + _d.Count;     // exclusive

    public void Append(float v) => _d.Add(v);
    public float At(long abs) => _d[(int)(abs - _base)];

    /// <summary>Drops everything strictly older than <paramref name="keepFromAbs"/>.</summary>
    public void Trim(long keepFromAbs)
    {
        if (keepFromAbs <= _base) return;
        int drop = (int)Math.Min(keepFromAbs - _base, _d.Count);
        if (drop <= 0) return;
        _d.RemoveRange(0, drop);
        _base += drop;
    }
}

/// <summary>
/// Normalized cross-correlation lag search over the common absolute-frame overlap.
/// Finds <c>lag</c> such that <c>A[i] ≈ B[i+lag]</c>; positive lag means A leads B
/// (A must be delayed to line up with B). Returns <c>Ok=false</c> when there is not
/// enough usable overlap, so the caller can keep the previous alignment.
/// </summary>
internal static class OffsetEstimator
{
    public static (double Lag, double Peak, bool Ok) Estimate(MonoHistory a, MonoHistory b, int window, int maxLag)
    {
        long lo = Math.Max(a.Start, b.Start) + maxLag;   // room for -maxLag
        long hi = Math.Min(a.End, b.End) - maxLag;       // room for +maxLag
        long start = Math.Max(lo, hi - window);
        int w = (int)(hi - start);
        if (w < Math.Min(window, 1024)) return (0, 0.0, false);

        double best = double.NegativeInfinity;
        int bestLag = 0;
        for (int lag = -maxLag; lag <= maxLag; lag++)
        {
            double c = Corr(a, b, start, w, lag);
            if (c > best) { best = c; bestLag = lag; }
        }

        // Parabolic sub-sample refinement around the peak.
        double lagF = bestLag;
        if (bestLag > -maxLag && bestLag < maxLag)
        {
            double ym = Corr(a, b, start, w, bestLag - 1);
            double yp = Corr(a, b, start, w, bestLag + 1);
            double denom = ym - 2 * best + yp;
            if (Math.Abs(denom) > 1e-12)
            {
                double delta = 0.5 * (ym - yp) / denom;
                if (Math.Abs(delta) < 1.0) lagF = bestLag + delta;
            }
        }
        return (lagF, best, true);
    }

    private static double Corr(MonoHistory a, MonoHistory b, long start, int n, int lag)
    {
        double ma = 0, mb = 0;
        for (int i = 0; i < n; i++) { ma += a.At(start + i); mb += b.At(start + i + lag); }
        ma /= n; mb /= n;

        double sab = 0, saa = 0, sbb = 0;
        for (int i = 0; i < n; i++)
        {
            double x = a.At(start + i) - ma;
            double y = b.At(start + i + lag) - mb;
            sab += x * y; saa += x * x; sbb += y * y;
        }
        return (saa > 1e-12 && sbb > 1e-12) ? sab / Math.Sqrt(saa * sbb) : 0.0;
    }
}

internal sealed class WarmConfig
{
    public int Channels = 2;
    public int Rate = 48000;
    public int MaxLagFrames = 600;          // ±12.5 ms alignment search range
    public int EstimateWindow = 4096;
    public int EstimateInterval = 24000;    // re-estimate every 500 ms
    public int HistoryKeep = 32768;
    public int BaseDelayFrames = 1200;      // 25 ms common latency: gives every tap a fade-out tail
    public int CrossfadeFrames = 2400;      // 50 ms (used when both sources are alive)
    public int FailoverFadeFrames = 480;    // 10 ms (used when leaving a source that just died)
    public int SafeRampFrames = 1200;       // 25 ms ramp to silence on double failure
    public int DwellFrames = 24000;         // 500 ms before switching back to a recovered source
    public int FreshTimeoutFrames = 24000;  // 500 ms of no data marks a tap unhealthy
    public bool EnableAlignment = true;     // false == V2-10 "read both at the same offset" (A/B proof)
    public double PeakThreshold = 0.5;      // below this correlation peak the estimate is rejected (hold last)
    public double SlewPerBlock = 4.0;       // max samples of alignment change per output block

    public int DelayCapacity => BaseDelayFrames + MaxLagFrames + EstimateWindow + 8192;
}

internal enum RouterState
{
    Primary, FadeToBackup, Backup, FadeToPrimary, FadeToSafe, Safe, FadeFromSafe
}

internal sealed class WarmStats
{
    public long OutputFrames;
    public long MissingFrames;        // zero-filled frames (underrun / dead tap)
    public long MissingA;
    public long MissingB;
    public int Crossfades;            // switches started (fade to backup / to primary / from safe)
    public int SafeEntries;
    public long FramesInSafe;
    public long FramesOutputWhileBothDead;
    public int Estimates;
    public double LastLag;
    public double LastPeak;
    public int RejectedEstimates;
    public string StateName = "Primary";
}

/// <summary>The resident warm-standby core (see docs/V2/V2-11-Plan.md §2).</summary>
internal sealed class WarmRouterEngine
{
    public const int SrcA = 0;
    public const int SrcB = 1;

    private readonly WarmConfig _cfg;
    private readonly int _ch;
    private readonly DelayLine[] _line;
    private readonly MonoHistory[] _hist;
    private readonly bool[] _extFailed = new bool[2];
    private readonly long[] _lastPushClock = new long[2] { -1, -1 };
    private readonly long[] _healthySince = new long[2] { -1, -1 };
    private readonly int[] _alignDelay = new int[2];   // from the estimator (integer view)
    private readonly double[] _alignFrac = new double[2];    // target alignment (fractional samples)
    private readonly double[] _appliedAlign = new double[2]; // slewed, actually applied
    private readonly int _base;                        // common latency

    private long _tout;                                // absolute output frame
    private int _sinceEstimate;
    private RouterState _state = RouterState.Primary;
    private int _fadeLen;
    private int _fadePos;
    private double _fromA, _fromB;                     // gain vector entering a safe fade
    private int _toSource = SrcA;                      // target of a fade-from-safe

    private readonly float[] _bufA;
    private readonly float[] _bufB;

    public WarmStats Stats { get; } = new();

    public WarmRouterEngine(WarmConfig cfg)
    {
        _cfg = cfg;
        _ch = cfg.Channels;
        _base = cfg.BaseDelayFrames;
        _line = new[] { new DelayLine(cfg.DelayCapacity, _ch), new DelayLine(cfg.DelayCapacity, _ch) };
        _hist = new[] { new MonoHistory(), new MonoHistory() };
        const int maxBlock = 16384;
        _bufA = new float[maxBlock * _ch];
        _bufB = new float[maxBlock * _ch];
        if (_cfg.CrossfadeFrames > maxBlock || _cfg.SafeRampFrames > maxBlock || _cfg.FailoverFadeFrames > maxBlock)
            throw new ArgumentOutOfRangeException(nameof(cfg), "fade length exceeds max block");
    }

    public bool InSafeState => _state == RouterState.Safe || _state == RouterState.FadeToSafe;
    public int AlignDelayA => _alignDelay[SrcA];
    public int AlignDelayB => _alignDelay[SrcB];
    public double AppliedAlignA => _appliedAlign[SrcA];
    public double AppliedAlignB => _appliedAlign[SrcB];
    public long WrittenA => _line[SrcA].Written;
    public long WrittenB => _line[SrcB].Written;
    public long Tout => _tout;
    public RouterState State => _state;

    /// <summary>Feeds newly captured frames (already mapped to the output format) for a source.</summary>
    public void Push(int src, float[] interleaved, int frames)
    {
        var line = _line[src];
        var h = _hist[src];

        // Re-anchor a tap that was absent: the new data belongs to "now", so fill the
        // gap with silence instead of letting its cursor fall permanently behind. The
        // correlation history must be padded by the SAME amount so that both the delay
        // line and the history are indexed on one common timeline.
        if (line.Written < _tout)
        {
            int gap = (int)(_tout - line.Written);
            line.AdvanceZeros(gap);
            for (int i = 0; i < gap; i++) h.Append(0f);
        }

        line.Push(interleaved, frames);
        for (int i = 0; i < frames; i++)
        {
            float sum = 0;
            for (int c = 0; c < _ch; c++) sum += interleaved[i * _ch + c];
            h.Append(sum / _ch);
        }
        h.Trim(h.End - _cfg.HistoryKeep);
        _lastPushClock[src] = _tout;
    }

    /// <summary>Caller heartbeat: force a source healthy/unhealthy (e.g. "WEN is gone").</summary>
    public void SetFailed(int src, bool failed) => _extFailed[src] = failed;

    /// <summary>Produces <paramref name="frames"/> interleaved output frames into <paramref name="dst"/>.</summary>
    public void Process(float[] dst, int frames)
    {
        if (frames > _bufA.Length / _ch) throw new ArgumentOutOfRangeException(nameof(frames));

        AdvanceFades();
        MaybeEstimate();
        Decide();

        // Chase the target alignment smoothly (sub-sample) so drift correction never steps.
        for (int s = 0; s < 2; s++)
        {
            double d = _alignFrac[s] - _appliedAlign[s];
            if (Math.Abs(d) > _cfg.SlewPerBlock) d = Math.Sign(d) * _cfg.SlewPerBlock;
            _appliedAlign[s] += d;
        }

        _line[SrcA].ReadInterp(_bufA, frames, _tout - (_base + _appliedAlign[SrcA]), out int missingA);
        _line[SrcB].ReadInterp(_bufB, frames, _tout - (_base + _appliedAlign[SrcB]), out int missingB);
        Stats.MissingFrames += missingA + missingB;
        Stats.MissingA += missingA;
        Stats.MissingB += missingB;

        for (int i = 0; i < frames; i++)
        {
            double p = _fadeLen == 0 ? 1.0 : Math.Min(1.0, (_fadePos + i + 1) / (double)_fadeLen);
            GainAt(_state, p, _fromA, _fromB, _toSource, out double gA, out double gB);
            int o = i * _ch;
            for (int c = 0; c < _ch; c++)
                dst[o + c] = (float)(_bufA[o + c] * gA + _bufB[o + c] * gB);
        }

        if (_state == RouterState.Safe || _state == RouterState.FadeToSafe)
        {
            Stats.FramesInSafe += frames;
            if (!Healthy(SrcA) && !Healthy(SrcB)) Stats.FramesOutputWhileBothDead += frames;
        }

        _fadePos += frames;
        _tout += frames;
        _sinceEstimate += frames;
        Stats.OutputFrames += frames;
        Stats.StateName = _state.ToString();
    }

    // ------------------------------------------------------------------ internals

    private bool Healthy(int src) =>
        !_extFailed[src] && _lastPushClock[src] >= 0 && (_tout - _lastPushClock[src]) <= _cfg.FreshTimeoutFrames;

    private void MaybeEstimate()
    {
        int need = _cfg.EstimateWindow + 2 * _cfg.MaxLagFrames;
        if (_hist[SrcA].End - _hist[SrcA].Start < need) return;
        if (_hist[SrcB].End - _hist[SrcB].Start < need) return;
        if (Stats.Estimates > 0 && _sinceEstimate < _cfg.EstimateInterval) return;

        _sinceEstimate = 0;
        var (lag, peak, ok) = OffsetEstimator.Estimate(_hist[SrcA], _hist[SrcB], _cfg.EstimateWindow, _cfg.MaxLagFrames);
        Stats.Estimates++;
        if (!ok || peak < _cfg.PeakThreshold) { Stats.RejectedEstimates++; return; }  // hold last good alignment
        Stats.LastLag = lag;
        Stats.LastPeak = peak;

        if (_cfg.EnableAlignment)
        {
            _alignFrac[SrcA] = Math.Max(lag, 0);
            _alignFrac[SrcB] = Math.Max(-lag, 0);
        }
        else { _alignFrac[SrcA] = 0; _alignFrac[SrcB] = 0; }
        _alignDelay[SrcA] = (int)Math.Round(_alignFrac[SrcA]);
        _alignDelay[SrcB] = (int)Math.Round(_alignFrac[SrcB]);
    }

    private void AdvanceFades()
    {
        if (_fadeLen == 0 || _fadePos < _fadeLen) return;
        switch (_state)
        {
            case RouterState.FadeToBackup: _state = RouterState.Backup; break;
            case RouterState.FadeToPrimary: _state = RouterState.Primary; break;
            case RouterState.FadeToSafe: _state = RouterState.Safe; break;
            case RouterState.FadeFromSafe: _state = _toSource == SrcA ? RouterState.Primary : RouterState.Backup; break;
        }
        _fadeLen = 0; _fadePos = 0;
    }

    private void Decide()
    {
        bool hA = Healthy(SrcA), hB = Healthy(SrcB);
        UpdateHealthySince(hA, hB);

        switch (_state)
        {
            case RouterState.Primary:
            case RouterState.FadeToPrimary:
                if (!hA && !hB) StartFadeSafe();
                else if (!hA && hB) StartFadeTo(RouterState.FadeToBackup, _cfg.FailoverFadeFrames);
                break;

            case RouterState.Backup:
            case RouterState.FadeToBackup:
                if (!hB && !hA) StartFadeSafe();
                else if (!hB && hA) StartFadeTo(RouterState.FadeToPrimary, _cfg.FailoverFadeFrames);
                else if (_state == RouterState.Backup && hA && Dwelled(SrcA))
                    StartFadeTo(RouterState.FadeToPrimary, _cfg.CrossfadeFrames);
                break;

            case RouterState.Safe:
                if (hA && Dwelled(SrcA)) StartFadeFromSafe(SrcA);
                else if (hB && Dwelled(SrcB)) StartFadeFromSafe(SrcB);
                break;
        }
    }

    private void UpdateHealthySince(bool hA, bool hB)
    {
        if (hA) { if (_healthySince[SrcA] < 0) _healthySince[SrcA] = _tout; }
        else _healthySince[SrcA] = -1;

        if (hB) { if (_healthySince[SrcB] < 0) _healthySince[SrcB] = _tout; }
        else _healthySince[SrcB] = -1;
    }

    private bool Dwelled(int src) => _healthySince[src] >= 0 && _tout - _healthySince[src] >= _cfg.DwellFrames;

    private void StartFadeTo(RouterState target, int len)
    {
        Stats.Crossfades++;
        _state = target; _fadeLen = Math.Max(1, len); _fadePos = 0;
    }

    private void StartFadeSafe()
    {
        Stats.SafeEntries++;
        double p = _fadeLen == 0 ? 1.0 : Math.Min(1.0, _fadePos / (double)_fadeLen);
        GainAt(_state, p, _fromA, _fromB, _toSource, out _fromA, out _fromB);
        _state = RouterState.FadeToSafe; _fadeLen = Math.Max(1, _cfg.SafeRampFrames); _fadePos = 0;
    }

    private void StartFadeFromSafe(int src)
    {
        Stats.Crossfades++;
        _toSource = src;
        _state = RouterState.FadeFromSafe; _fadeLen = Math.Max(1, _cfg.CrossfadeFrames); _fadePos = 0;
    }

    private static void GainAt(RouterState s, double p, double fromA, double fromB, int toSource,
                               out double gA, out double gB)
    {
        switch (s)
        {
            case RouterState.Primary: gA = 1; gB = 0; break;
            case RouterState.Backup: gA = 0; gB = 1; break;
            case RouterState.FadeToBackup: gA = 1 - p; gB = p; break;
            case RouterState.FadeToPrimary: gA = p; gB = 1 - p; break;
            case RouterState.FadeToSafe: gA = fromA * (1 - p); gB = fromB * (1 - p); break;
            case RouterState.Safe: gA = 0; gB = 0; break;
            case RouterState.FadeFromSafe: gA = toSource == SrcA ? p : 0; gB = toSource == SrcB ? p : 0; break;
            default: gA = 0; gB = 0; break;
        }
    }

    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append($"state={_state} alignA={_appliedAlign[SrcA]:0.00} alignB={_appliedAlign[SrcB]:0.00} ");
        sb.Append($"base={_base} crossfades={Stats.Crossfades} safeEntries={Stats.SafeEntries} ");
        sb.Append($"estimates={Stats.Estimates} rejected={Stats.RejectedEstimates} ");
        sb.Append($"lastLag={Stats.LastLag:0.000} peak={Stats.LastPeak:0.000}");
        return sb.ToString();
    }
}
