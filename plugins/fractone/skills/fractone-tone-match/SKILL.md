---
name: fractone-tone-match
description: Match an FM9 preset to a target recording: fit the Amp's input, shortlist factory cabs, A/B them by ear, then fully fit the Parametric EQ. Use when the user wants a preset to sound like a recording.
---

# FM9 tone matching

The match compares a **take**, the user playing the part through the preset and recorded from the FM9, with a
**target**, the recording to sound like. It fits the FM9's Parametric EQ to close the difference, writes the bands into
a spare EQ channel, and can add a scene that plays it, so the original scenes stay as they were.
Storing the result is at the user's own risk, as with any store (see the fractone-operations skill on backups).

## Work only on the scene you were asked about

Match, re-amp and level only the scene the user named. Don't record other scenes as references, balance against them
or change their settings unless the user asks. Other scenes can share what you change: a block channel, or the
Output block's master Level, which moves every scene. Before writing to a shared channel, check which scenes play it
(describe_preset lists them). If another scene plays it, write to a channel only the named scene plays, or ask.

## What you need

- A preset (`.syx`) with a `Parametric EQ 1` block. If it has none, add one into a shunt cell with `add_block`.
- **The target:** any common audio file (WAV, AIFF, FLAC, MP3, M4A, OGG or Opus) of the same part, ideally an isolated
  guitar track. Lossy files are fine: the fit trusts little above 4.5 kHz, where codecs cut first. Ask the user for a file, or capture one
  with `capture_playback` (below).
- **The take:** the same part played through the preset in one scene. Audition the preset with `audition`, ask
  the user to select that scene and get ready, then call `record` with source `"fm9"`. It waits for sound before
  it starts. 20-60 seconds of the part works well.
- **Or re-amp a DI** instead of a live take, when the user has a DI recording of the part: see below.

## Steps

1. Note which scene the take was played in.
2. Call `tone_match` with the preset, that scene, the take and the target. Ask for `newScene` (a free scene) so
   the fit gets its own scene, and `preview: true` for a WAV of the matched take.
   - The tool picks a Parametric EQ channel no scene plays, unless you name one.
   - Use `wetStart`, `targetStart` and `length` when the files don't start at the same point in the part.
3. Report the deviation before and after, and the fitted bands.
4. Offer the preview for listening, then `audition` of the new file so the user can compare the scenes.
5. **Refit after any amp or drive change.** A fit made before the player's edits is stale: record a new take of the
   edited scene and run `tone_match` again (Ride, 2026-10-23: the refit after his amp edits took the deviation from
   1.98 to 0.39 dB, and he clearly preferred it).

## Capturing a target from a web page

`capture_media` records a page's own video or audio between two times, in a headless browser: nothing plays aloud,
and nobody has to press play. It takes real time.

- Only capture media the user has the right to use; they are responsible for the site's terms.
- It stops, with a screenshot, at bot checks, CAPTCHAs, sign-in or age walls and DRM. Don't try to get round any of
  them: show the user the screenshot and offer `capture_playback` while they play it in their own browser.
- It waits ads out (never records them) and declines consent dialogs with the most private option.
- First use downloads a headless browser (about 100 MB) into the `browserFolder` setting: say so first.

## Capturing a target from playback

`capture_playback` records whatever the PC plays, so a video or track can become the target.

1. Find the part's start and end times. Isolated-guitar uploads make the best targets.
2. Open the video in the browser at the start (for example `&t=95` on a YouTube link), paused.
3. Call `capture_playback` with the part's length, and press play in the same turn (or ask the user to). It waits
   for sound, so the order doesn't matter.
4. Check the reply. A "full mix" hint means bass, kick or cymbals are in it; the match will chase them. Prefer an
   isolated track, or separate the guitar first (below).

Everything the PC plays is recorded: skip or wait out ads, and ask the user to silence notifications.

## Separating the guitar from a full mix

Matching runs on the CPU and needs no GPU. Separation is the one heavy step, and it's only needed when the target is
a full mix (the "full mix" hint). Skip it for isolated stems and isolated-guitar videos.

1. Pick the part: 45-60 s is plenty. `separate` works on that window only (`start`, `length`), never the whole song.
2. Call `separate` with `plan: true`. Tell the user the device (NVIDIA GPU, Apple silicon GPU or CPU) and the
   estimated time. On a CPU, say plainly that it's slower but works. On first use, also tell them what it installs
   (Python, PyTorch for their hardware and Demucs; the size and folder are in the plan) and get a yes.
3. Run it. Use the stem as the target, and pass its bleed notes on: bass or kick bleed makes the lows less
   trustworthy, cymbal bleed pushes the match brighter.

## Re-amping a DI

`reamp` plays a DI through the preset and records each scene in one sample-locked ASIO stream, so no one has to play.

- The preset must have **Input 4** (the USB input) in each scene's path. The tool refuses a preset without it.
- It plays through the user's speakers. Say so, and get a yes, before calling it.
- The FM9's ASIO driver must be free: ask the user to close Reaper or any other ASIO program first.
- With `stem` it compares each take with the target; with `match: true` it also fits a Parametric EQ channel per
  scene into `matched.syx`. With `level: true` it also levels the preset (see the fractone-levelling skill).
- Silence at the start of the DI is trimmed up to the first note unless `trim` is given. A silent take means the DI
  didn't reach that scene: check Input 4's cabling and the Output level.

## Fitting the amp's input to the player's guitar (first)

The player's pickups hit the amp harder or softer, darker or brighter, than the artist's did. No cab or EQ after the amp
can undo that, and the amp is nonlinear, so it is fitted by re-amping, before the cab and the Parametric EQ.

- **Opt-in:** `reamp` with a `stem` runs it only when `inputEq: true` is passed (with or without `match`). Use it only when
  the scene already matches the stem closely; it can't fix a wrong amp or cab (see preliminary findings below). From up to 8 probes of the DI's loudest 4 s (about 45 s of playing per scene), it fits the Amp's **Input EQ** as
  one high shelf (800 Hz, within 6 dB) and its **Input Trim** (within 6 dB of where it was) so the take's crest
  (how hard the amp clips) and spectral tilt from 40 Hz to 5 kHz come closest to the stem's. Bass presets work the same.
- It starts from the preset's own trim and shelf (a generated preset's pickup settings), so it refines rather than
  replaces them. An Input EQ of another type that isn't flat is kept; only the trim is fitted.
- It changes only an Amp channel that no scene outside the list plays; otherwise it says so and skips. Copy the channel
  to a free one and compose a scene first, as for a cab A/B.
- It is live and kept as a snapshot first: report the start, the result and the probes (`inputEq` in the reply), and
  offer `restore_snapshot` if the player doesn't like it. Levelling, the full takes and the match then play the fitted
  input. If no probe beats the start clearly, the start is put back.
- Then shortlist the cab, choose it by ear and fit the Parametric EQ fully, as below. The player's ears outrank the
  score here too.

Preliminary findings (2026-10-23, one session; FM9, Ride DI against Chris's isolated Ride stem; neither base tone was one
he is happy with yet, so re-check once there is one):

- IIC++ scene, already close (cost 1.55): chose a +4.5 dB high shelf at 800 Hz and -3 dB trim (cost 0.46); run 1 gave
  +3.9 dB / -3 dB, so it is repeatable. Chris preferred it to the unfitted copy, but it was "a smidge too much high".
- Brit 800 scene, far from the target (cost 29.5 to 25.2, spectral deviation 5.3 dB): chose -3 dB shelf / -5.2 dB trim.
  Chris preferred the unfitted scene.
- So far: use it only when the starting match is already close, since input EQ can't fix a wrong amp or cab. The
  brightness term looks slightly too strong. Chris chose opt-in over adding guards.

## Choosing the cab: shortlist, then the player's ears

When a match stays far off, or the user relies on an IR blend, look for a factory cab (or a DynaCab placement) and a
Parametric EQ after it. One cab can beat a downloaded IR (Ride the Lightning, 2026-10-14: 3.35 dB with the user's IR
blend, 2.75 dB with a factory 4x12 and a gentle PEQ).

**The method: shortlist, A/B by ear, fit fully, refit after amp edits.**

- **The gap is a shortlist, not a verdict.** `rank_cabs` ranks every cab with a gentle EQ (broad bands, 3 dB at most)
  so they compare fairly, but the gap rewards the low-mid body a stem carries from bleed and mastering. On Ride the
  player hated the closest cab ("too much fat", lost the sustained, scooped sound) and found the cab from his own IR
  blend, the Legacy 4x12 1960B T75, alone, far closer by ear.
- **The cab is chosen by the era-correct gear and the player's ear**, from the shortlist.
- **Then the EQ is fitted fully.** On that cab a gentle EQ hit its caps; a full refit after his amp edits (+8.2 dB low
  shelf at 142 Hz, -6.5 dB at 709 Hz, +3.2 dB at 2.8 kHz, +10.1 dB at 5.3 kHz) took the deviation from 1.98 to 0.39 dB,
  and he clearly preferred it. `rank_cabs` returns that full fit as `parametricEqSettings` (`eqGapDecibels`) unless
  `eq: "gentle"` is passed; `tone_match` always fits fully.

1. Re-amp the scene once with its **Cab block and any Parametric EQ you will fit bypassed** (`set_block`, then `reamp`).
   Keep the amp, drive and everything before the cab as they are. If the player plays rather than uses a DI, record a
   take instead.
2. Call `rank_cabs` with that take and the stem. It predicts every cab from its measured response, so nothing else
   plays. `include` picks the pool: `"factory"` (default), `"dynacab"` (DynaCab types and mics at a few positions, 1 cm
   out) or `"both"`.
3. **Prefer the cab family of the player's own IR or rig** over a slightly smaller gap: pass a `filter` with its name
   (`"1960"`, `"V30"`, `"Recto"`) or size (`"4x12"`). Many cabs land within a few tenths of a dB, and a 1x8 practice
   amp at the top of a metal song's list is a near tie to ignore, not a discovery.
4. Apply **one change at a time** as an A/B, never over the user's sound: `copy_channel` the Cab channel the scene
   plays onto a channel no scene plays, `set_channel` the returned `cabSettings` there (they set Mode, the cab or the
   DynaCab type, mic, position and Distance in cm, and mute slot 2) plus `Level: "0"`, `Low Cut: "20"`,
   `High Cut: "20000"`, `Proximity: "0"`; then `compose_scene` a free scene as a copy of the original playing that
   channel. Try the cab alone first, and let the player choose between the candidates by ear.
5. **Fit the EQ fully on the chosen cab:** put the returned `parametricEqSettings` (a full fit) on a free Parametric EQ
   channel, or better, re-amp or record the scene with the chosen cab and run `tone_match`, which fits from the real
   take. Offer it as its own A/B step.
6. **Keep the player's post-cab EQ** (e.g. their Graphic EQ) engaged in every comparison scene: it is part of their
   tone, not something the fit replaces.
7. Level the scenes (`level: true`, `levelTarget: "match <original>"`) so loudness doesn't decide, report the gaps,
   then let the player listen and choose. Their ears outrank the score.
8. **Refit after any amp or drive change** the player makes: record a new take and run `tone_match` again on the
   scene's own EQ channel. The earlier fit was made for the old amp.

## Judging the result

- Compare a preset only with **its own song**. Never tune a preset against another song's recording or another preset.
- A match fixes EQ, not gear. If the result is still far off, the amp, drive or cab choice is the likelier cause; see
  the fractone-tone-designer skill.
