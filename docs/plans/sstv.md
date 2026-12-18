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
- `SstvOptions` (`Sstv:*`): `Cooldown` (30 s), `MaxConcurrent` (2), `MaxImageBytes` (25 MiB),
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
   AAC stream whose duration matches the audio within 1 s, and an aspect-preserving 320x240 frame
   for a square input (test with ffprobe; skipped with a reason if ffmpeg is missing).
6. Input handling: a non-image attachment, an image over `MaxImageBytes` and a file ffmpeg cannot
   decode each get a clear ephemeral reply and leave no temp files (tests).
7. Load limits: cooldown and the concurrency limit are enforced and configurable (tests); README
   Features and Settings list `/sstv`, "Send as SSTV" and the `Sstv:*` settings.
8. `/sstv` and "Send as SSTV" register on a real host (`StartupWiringTests` style test).
9. Speed: a Robot36 job end to end (decode image, DSP, mp4) takes under 5 s on polaris; Martin M1
   under 15 s (measured with a timing test or log line; numbers recorded in Progress).
10. **Manual (user):** with a test token, `/sstv` on an image and "Send as SSTV" on a message both
    reply with a video that plays in Discord with sound.

## Chunks

1. [ ] DSP core and tests: `Features/Sstv/Dsp/*`, `Singularity.Tests/Sstv*Tests.cs`. Criteria 2-4.
       Skills: `test-driven-development`. Verify: `nix develop --command dotnet test --filter Sstv`.
2. [ ] Renderer, service, options, commands, DI wiring, README. Criteria 1, 5-9.
       Verify: `nix develop --command dotnet build && nix develop --command dotnet test`.
3. [ ] Fresh-context review (`gpt-6.3-astra`, medium) against these criteria.

## Progress

- 2026-12-18: plan drafted, waiting for "go".

## Friction

- none yet

## Later

- Deploy to solstice (flake input bump in `~/flake`, `nh os switch` on solstice): needs its own go.
- Optional extra output: the decoded PNG or the WAV alongside the mp4.
- More modes (Scottie S1, PD120) and a "slant" option (fixed timing plus clock drift).
