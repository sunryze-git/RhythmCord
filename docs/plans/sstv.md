# SSTV transmissions (`/sstv`)

## Goal

Let anyone send an image "over SSTV" from Discord: the bot encodes it as Robot36 or Martin M1
audio, passes it through a simulated radio or phone recording, decodes it the way a receiver
would, and replies with an mp4 of the line-by-line reveal with the transmission audio. Native C#,
using only ffmpeg (already required) for image decoding and mp4 output.

Reference implementation: `~/sstv-meme/sstv_meme.py` (validated by eye on several images). The C#
port follows its modes, channel models, sync-tracking decoder and video timing.

## Design

- `Features/Sstv/` vertical slice:
  - `Dsp/`: FFT (radix-2, Bluestein not needed: pad to a power of two), mode definitions
    (`Robot36`, `Martin1`), `SstvEncoder` (VIS header plus phase-continuous FM on an exact sample
    grid), `SstvChannel` (`Radio` = HF SSB with mistuning, two-path Rician fading, QRN, QRM, AGC;
    `Phone` = speaker, room, mic AGC; `Clean` = plain hiss), `SstvDecoder` (band-limited
    analytic-signal frequency estimate, sync tracking, per-pixel averaging).
  - `SstvRenderer`: ffmpeg decodes the input image to 320xH RGB with aspect-preserving padding,
    and muxes the reveal frames (raw RGB on stdin) plus the WAV into H.264/AAC mp4.
  - `SstvService`: runs a job with a global concurrency limit and a timeout, in a private temp
    directory that is always deleted.
  - `SstvCommands`: `/sstv image mode signal noise` and a message command "Send as SSTV" that
    uses the first image attachment of the message (attachments only, never embed URLs).
- `SstvOptions` (`Sstv:*`): `Cooldown` (30 s), `MaxConcurrent` (1), `MaxImageBytes` (25 MiB),
  `JobTimeout` (60 s).
- Randomness: each job gets a fresh seed. The DSP takes an explicit seed so tests are repeatable.

## Done criteria

1. `dotnet build` and `dotnet test` pass in the dev shell (`nix develop --command ...`).
2. Round trip with the noise-free channel: decoded image mean absolute error against the encoder
   input is below 8 (of 255) for both modes (unit test on a synthetic gradient and colour-bar
   image).
3. Timing: Robot36 audio length is 36.9 s and Martin M1 is 115.2 s at 44.1 kHz, within one line
   (unit test).
4. Channels: with a fixed seed, output is identical across runs; with different seeds it differs;
   the Radio and Phone presets at default noise keep the image recognisable (error below 40) and
   are clearly worse than Clean (unit tests).
5. Rendering: for a synthetic PNG, the service produces an mp4 with one H.264 video stream and one
   AAC stream whose duration matches the audio within 1 s plus the 1 s hold, and an aspect-preserving
   320x240 frame for a square input (test with ffprobe; these tests need ffmpeg, which the bot
   already requires, so they fail rather than skip without it).
6. Input handling: a non-image attachment, an image over `MaxImageBytes` and a file ffmpeg cannot
   decode each get a clear private reply (ephemeral, or a deleted placeholder plus an ephemeral
   followup once work has started) and leave no temp files (tests).
7. Load limits: cooldown and the concurrency limit are enforced and configurable (tests); README
   Features and Settings list `/sstv`, "Send as SSTV" and the `Sstv:*` settings.
8. `/sstv` and "Send as SSTV" register on a real host (`StartupWiringTests` style test).
9. Speed: a Robot36 job end to end (decode image, DSP, mp4) takes under 5 s on polaris; Martin M1
   under 15 s (measured with a timing test or log line; numbers recorded in Progress).
10. **Manual (user):** with a test token, `/sstv` on an image and "Send as SSTV" on a message both
    reply with a video that plays in Discord with sound.

## Chunks

1. [x] DSP core and tests: `Features/Sstv/Dsp/*`, `Singularity.Tests/Sstv*Tests.cs`. Criteria 2-4.
       Skills: `test-driven-development`. Verify: `nix develop --command dotnet test --filter Sstv`.
2. [x] Renderer, service, options, commands, DI wiring, README. Criteria 1, 5-9.
       Verify: `nix develop --command dotnet build && nix develop --command dotnet test`.
3. [x] Fresh-context review (`gpt-6.3-astra`, medium) against these criteria.

## Progress

- 2026-12-18: plan drafted; user said "go".
- Chunk 1 (Sonnet worker): `a5866be`, `8262276`, `ef20c4d`. Clean round trip error Robot36 6.16,
  Martin1 2.20. Seed 7 Robot36: Clean 6.19, Radio 17.31, Phone 17.38. Drift 1500 ppm: 92.6 without
  sync tracking, 7.1 with it.
- Chunk 2 (planner): `da4dbd6`, `5aceab3`. `dotnet test`: 393 passed. Whitespace format verified on
  the changed files. End to end in Release on polaris (angry cat image, warm): Robot36 Radio 0.79 s,
  Robot36 Phone 0.89 s, Martin1 Radio 3.96 s, Martin1 Phone 3.43 s; mp4 about 0.7 MiB (Robot36)
  and 1.9 MiB (Martin1). Frames from the C# videos checked by eye against the Python output.
- Review 1 (`gpt-6.3-astra`, medium): changes required. Blocking: failures after the public
  placeholder were public; the job timeout did not cover the download (a stalled CDN body could
  hold a slot forever); no command-level tests and the quality test did not use production noise
  for both modes. Also: Martin M1 job peaks at about 1.1 GiB (test host process), cooldown
  rejection briefly held a slot, ffmpeg not reaped on cancellation, README said CPU time.
- Fixes (folded into their commits with fixup + autosquash): `SstvJobRunner` owns the flow behind
  `ISstvReplies`; one deadline (`JobTimeout`) covers download and rendering and is linked to host
  shutdown; failures delete the placeholder and follow up ephemerally; slot freed before replying;
  10 MiB upload check; ffmpeg killed and reaped in `finally`; `MaxConcurrent` default 1; quality
  test covers both modes and all signals at the Normal settings. 13 new runner/cancellation tests.
- After fixes: each commit builds and passes `dotnet test` on its own; final 406 passed.
- Review 2 (`gpt-6.3-astra`, medium): timeout and coverage fixed; still blocking: (a) the ephemeral
  followup was sent even if deleting the placeholder failed, and Discord may let the first followup
  replace a still-deferred placeholder and drop the ephemeral flag; (b) the acknowledgement ran
  outside the deadline, so a stuck Discord request held the slot. Non-blocking: no recovery when
  the upload is rejected; quality test compared to noise-free, not Clean; the ffmpeg cleanup test
  did not prove ffmpeg had started or rule out a zombie.
- Fixes: the placeholder is first edited to a neutral text, then deleted, then the reason goes out
  as an ephemeral followup (if both edit and delete fail, nothing is sent); acknowledgement runs
  under the deadline and gives up quietly; a rejected upload gets a private explanation; quality
  test asserts Radio and Phone > Clean > noise-free for both modes; the cleanup test waits for a
  running ffmpeg, cancels, and checks the pid is gone from /proc. Timing tests passed 5 of 5 runs.
  Each commit builds and tests on its own; final 408 passed.
- Review 3 (`gpt-6-luna`, medium) on the two fixes: privacy and failure replies fixed. Raised as
  blocking: cancellation inside a DSP stage is cooperative, so a cancelled job keeps its slot until
  the stage ends. Not changed, by design: the slot caps memory and the stage is at most about 1.6 s
  on polaris; documented in `SstvService.TransmitAsync`. Raised: production `FailAsync` untested.
  Fixed: the sequence is `SstvCommands.FailPrivatelyAsync`, tested for all four edit/delete
  outcomes. Each commit builds and tests on its own; final 412 passed.
- Not verified: the edit, delete and ephemeral followup sequence against real Discord (manual, with
  criterion 10). Discord playback (criterion 10, manual), speed on solstice, peak memory for Martin
  (worker estimate: a few hundred MB).

## Friction

- Chunk 1 worker: in-place `sed -i` blocked by the hook (used Edit). `dotnet format` over the whole
  repo would rewrite the unrelated `OpusPackets.cs`; scoped to changed files with `--include` (globs
  did not work). One full test run failed once on an existing network-touching test
  (`ConnectToTcpHostAsync`), passed on rerun.
- Planner: first test file failed to compile on tuple types (fixed). Per-commit check found two
  commits whose tests used types from later commits; tests moved to the right commits.
- Reviewer: `hostname` missing on polaris; used `/proc/sys/kernel/hostname`.
- PR CI: the runner had no ffmpeg, so 9 SSTV tests failed there; the workflow now installs it.
  CI also hit races in two existing master tests (player prefetch, scheduled voice join); both now
  wait for the event instead of a fixed delay.

## Later

- Flaky existing test that touches the network (`ConnectToTcpHostAsync`), seen once by the chunk 1 worker.
- Peak memory measurement for Martin M1 jobs, before raising `Sstv:MaxConcurrent`; the DSP keeps
  several full-length double arrays and could use float or streaming stages.
- `CommandCooldown` prunes entries older than 5 minutes past 2048 users, so cooldowns over 5 minutes
  can expire early (existing code, all commands).

- Deploy to solstice (flake input bump in `~/flake`, `nh os switch` on solstice): needs its own go.
- Optional extra output: the decoded PNG or the WAV alongside the mp4.
- More modes (Scottie S1, PD120) and a "slant" option (fixed timing plus clock drift).
