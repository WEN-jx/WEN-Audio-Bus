# V2-11 Plan — Warm-Standby Source Switching & Sample Alignment

- **Stage**: V2-11 (first stage after the migration gate passed: `MIGRATION COMPLETE — READY FOR V2-11`)
- **Baseline**: repo `E:\Visualstudio\WENAudioBus`, `main` @ `0ca596678913fbb686563674f20f12d08a43e6f6`
- **Builds on**: `tools/WenBusRouter` (V2-10 prototype, 1,384 lines, zero third-party deps)
- **Date**: 2026-10-19

---

## 1. Problem statement (from V2-10, carried in verbatim)

V2-10 established, with real audio:

| Fact | Value | Source |
|---|---|---|
| Warm standby switch (pointer swap) | **0 ms, 0 dropouts** | `docs/V2/V2-10-SourceSwitch-Measurement.md` |
| Cold reopen switch | **≈50 ms dead silence** (not fixable by buffering) | same |
| Seam sample step | **real and unpredictable**, 0.0083–0.0560 (≤1.8× tone amplitude) | same |
| Offset between the two taps | **measured, never compensated** | `SwitchTest.CompareTaps` |
| Cross-fade | linear gain on the *active* stream only, default off | `SwitchTest.cs:203-225` |
| Heartbeat / failover / double-failure safe state | **do not exist** | — |

**V2-11's job**: turn the one-shot "hard pointer swap" experiment into a **resident router** that keeps two sources warm, aligns them on a **shared timeline**, switches with a **validated cross-fade**, follows a **policy** (failure/recovery/continuous switching), and **never emits untrusted audio on double failure**.

---

## 2. Design

### 2.1 Layers (all new code stays inside `tools/WenBusRouter`, no new dependency)

```
WASAPI capture A ─┐
                  ├─► WarmRouterEngine ─► output frame stream ─► WASAPI render
WASAPI capture B ─┘        ▲
                           │ offset estimate (cross-correlation)
```

| Component | File | Responsibility |
|---|---|---|
| `DelayLine` | `WarmRouter.cs` | per-source interleaved delay buffer; aligned read at `delay` frames before newest |
| `MonoHistory` | `WarmRouter.cs` | rolling mono history with absolute frame indexing (for correlation) |
| `OffsetEstimator` | `WarmRouter.cs` | normalized cross-correlation lag search → frames of misalignment |
| `WarmRouterEngine` | `WarmRouter.cs` | the resident core: compensation, cross-fade, policy state machine, safe state, metrics |
| `WarmSelftest` | `WarmSelftest.cs` | deterministic in-process harness with a **known injected offset** and scripted failures |
| CLI `warm-selftest` | `Program.cs` | runs the harness and prints exact numbers |
| CLI `warm-router` | `WarmRouterMode.cs` | wires two real capture endpoints + one render endpoint to the engine |

### 2.2 Unified output timeline & dynamic delay compensation

For output instant `T`, source A is read at `T - dA` and source B at `T - dB`. If the estimator finds lag `ℓ` with `A[i] ≈ B[i+ℓ]` (B trails A by `ℓ` frames), then the alignment requires `dA - dB = ℓ`. We choose `dA = max(ℓ,0)`, `dB = max(-ℓ,0)` — i.e. **the leading stream is delayed to meet the lagging one**. `ℓ` is recomputed on a rolling window; `DelayLine` covers the full search range so compensation is a pure read offset (no reallocation, no glitch).

### 2.3 Cross-fade (validated, not assumed)

Both aligned streams are available simultaneously, so the switch is a **true overlap** with an equal-power envelope:
`out = A·cos(p·π/2) + B·sin(p·π/2)`, `p ∈ [0,1]` over `CrossfadeFrames` (default 50 ms). Because both sources are sample-aligned first, the equal-power sum is constant-amplitude; without alignment it would sum two phase-shifted copies (the V2-10 seam).

### 2.4 Policy state machine

```
Primary ──(A unhealthy, B healthy)──► FadeToBackup ──► Backup
   ▲                                                      │
   └──(A healthy ≥ dwell)── FadeToPrimary ◄──────────────┘
        any ──(both unhealthy)──► FadeToSafe ──► Safe
        Safe ──(any healthy ≥ dwell)──► FadeFromSafe ──► Primary|Backup
```

- **Dwell** (`DwellFrames`, default 500 ms) prevents flapping under intermittent failures.
- **Health** = caller heartbeat **and** "frames arrived within `FreshTimeoutFrames`" (so a stalled tap counts as dead).
- **Continuous switching** = every transition is re-entrant; there is no one-shot `switched` bool.

### 2.5 Double-failure safe state (untrusted audio)

When both sources are unhealthy, the engine **ramps its output to exact silence** over `SafeRampFrames` (default 25 ms), sets `InSafeState = true`, and keeps emitting zeros. It never forwards a stale or partially-filled buffer. Recovery is a fade **from silence**, so no step is introduced on re-entry.

---

## 3. Acceptance criteria (and what this machine can actually prove)

| # | Criterion | How verified | reachable now? |
|---|---|---|---|
| V11-1 | Offset estimator recovers a known lag to ≤ 1 frame | `warm-selftest` with injected lag | **YES (algorithm)** |
| V11-2 | With compensation on, the switch seam step is ≥ 20 dB smaller than with it off (same signal) | `warm-selftest` A/B | **YES (algorithm)** |
| V11-3 | Warm switch produces **0 silent frames** | `warm-selftest` | **YES (algorithm)** |
| V11-4 | Double failure ramps to exact silence and flags safe state; no stale audio | `warm-selftest` | **YES (algorithm)** |
| V11-5 | Recovery fades from silence with no step | `warm-selftest` | **YES (algorithm)** |
| V11-6 | End-to-end through **real WASAPI endpoints** | `warm-router` CLI | **BLOCKED** — needs the user's audio routing; VB-CABLE still absent (V2-10 B-1) |
| V11-7 | Long-run (>1 h) clock drift | long soak | **NOT TESTED** here (carried from V2-10) |

> **Honesty rule (unchanged)**: V2-11 proves the **algorithm** with real numbers from a deterministic harness. It does **not** claim a hardware end-to-end result. `BLOCKED`/`NOT TESTED` are never written as `PASS`.

---

## 4. Out of scope / forbidden (unchanged from the task boundary)

No change to default playback/recording devices, MOTU / Pro Tools / DiGiGrid / SoundGrid config, no driver install/uninstall, no system-routing change, no force-kill. The `warm-router` mode is additive and must be invoked explicitly.

---

## 5. Deliverables

1. `tools/WenBusRouter/WarmRouter.cs` — DSP + engine + policy
2. `tools/WenBusRouter/WarmRouterMode.cs` — real-endpoint adapter — **DEFERRED** (needs VB-CABLE + explicit authorisation to play audio; see the V2-11 report §6)
3. `WarmSelftest` inside those files + CLI hooks
4. `docs/V2/V2-11-WarmStandby-Alignment.md` — results report (honest)
5. Build proof (0 errors) under `E:\WEN Audio Bus Releases\MIGRATION\build-verify-v211`
