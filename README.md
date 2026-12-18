# Singularity

> A high-performance, general-purpose Discord bot built with C# and NetCord.

---

## Features

* **Fast Music:** A music feature capable of YouTube and most major services through YT-DLP.
* **DM Reminders (In Development):** Direct message scheduled alert system.
* **Booru Integration:** Image search through E621.
* **SSTV Transmissions:** Sends an image over a simulated slow-scan TV radio link and replies with a video of it being received, noise and all.

---

## Architecture & Project Structure

Singularity avoids monolithic layer folders (e.g. putting all commands or models in global directories). Instead, features are organized by **Vertical Slices** under `Features/`:

```text
Singularity/
├── Configuration/               # Application configuration models
├── Features/
│   ├── General/                 # Standard bot utilities (/ping, /info)
│   ├── Music/                   # Self-contained Audio Domain Slice
│   ├── Reminders/               # DM Reminder Slice (Scheduled tasks)
│   ├── Booru/                   # Booru Browser Slice
│   └── Sstv/                    # SSTV encoder, channel simulation, decoder and video
├── Infrastructure/              # Cross-cutting concerns & DI extension methods
└── Program.cs                   # Entry point and bot setup
```

---

## Prerequisites

* [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) or later
* [FFmpeg](https://ffmpeg.org/)
* [yt-dlp](https://github.com/yt-dlp/yt-dlp)

> These must be available in your system PATH.

---

## Configuration & Setup

1. **Clone the repository:**
```
git clone https://github.com/sunryze-git/Singularity.git
cd Singularity
```

2. **Configure the bot token** (never commit it). Sources, lowest to highest precedence:
   `appsettings.json` (placeholder only), .NET user-secrets, then the `Discord__Token` environment variable.

   For local development, use the per-user secret store (stored outside the repo in
   `~/.microsoft/usersecrets/<UserSecretsId>/secrets.json`; keep it `chmod 600`):
```
dotnet user-secrets set "Discord:Token" "<token>" --project Singularity/Singularity.csproj
```
   For servers (systemd/NixOS), use `Discord__Token` in the service's environment file instead.
   Other settings (see below) work the same way: in `appsettings.json` or as environment variables with `__` for nesting.

3. **Build & Run:**
```
dotnet build
dotnet run --project Singularity/Singularity.csproj
dotnet test
```

For a faster-starting standalone binary: `dotnet publish -c Release -o publish` (self-contained, single file, ReadyToRun).
### Nix

`nix build` produces a framework-dependent build (x86_64-linux only); a NixOS
module is exposed as `nixosModules.default`. After changing any `PackageReference`,
regenerate the offline NuGet lockfile with:

```
nix run .#fetch-deps -- deps.json
```

The Nix package includes a persistent yt-dlp worker. YouTube playback races it
against YoutubeExplode and keeps up to eight tracks (8 MiB each) in memory for
20 minutes. Up to three downloads run concurrently. Longer files, live streams
and worker failures use the regular playback path. With `Music:Normalize=false`,
fully buffered stereo Opus tracks with 20 ms packets can skip transcoding.
Other builds use the regular resolvers unless `SINGULARITY_PYTHON` and
`SINGULARITY_WORKER` point to a Python environment with yt-dlp and PyAV and
the bundled `youtube_worker.py` script.

Run `result/bin/Singularity --benchmark-youtube` after `nix build` to measure
time from a known video ID to the first decoded audio frame, including four
repeats. This uses YouTube and FFmpeg without joining Discord. The bot logs
the first successful voice write separately for live playback.

---

## Settings

All optional; defaults are in `MusicOptions` / `BooruOptions` / `SstvOptions`.

| Setting | Default | |
| :--- | :--- | :--- |
| `Music:Normalize` | `true` | EBU R128 loudness normalisation (about 1% of a core per playing stream). |
| `Music:MaxQueueLength` | `500` | Tracks waiting per server. |
| `Music:MaxPlaylistTracks` | `200` | Tracks taken from one playlist. |
| `Music:IdleTimeout` | `00:10:00` | Leave after this long with nothing to play. |
| `Music:AloneTimeout` | `00:01:00` | Leave after this long alone in the voice channel. |
| `Music:PlayCooldown` | `00:00:02` | Per-user cooldown on `/play` and `/search`. |
| `Music:SearchResults` | `5` | Matches offered by `/search` (at most 25). |
| `Music:SearchLifetime` | `00:05:00` | How long a `/search` menu keeps working. |
| `Music:MaxScheduledPlays` | `10` | Plays waiting in `/schedule` per server. |
| `Music:TimeZone` | _(system)_ | IANA time zone for clock times given to `/schedule`, e.g. `Europe/Berlin`. |
| `Music:StreamInfoLifetime` | `00:20:00` | How long a pre-fetched YouTube stream is trusted. |
| `Music:ResolverOrder` | `["youtube","ytdlp"]` | Which lookup is tried first. yt-dlp is slower but survives YouTube changes. |
| `Booru:Cooldown` | `00:00:03` | Per-user cooldown on `/e621`. |
| `Sstv:Cooldown` | `00:00:30` | Per-user cooldown on `/sstv` and "Send as SSTV". |
| `Sstv:MaxConcurrent` | `1` | SSTV jobs running at once; others are told to try again. A Robot36 job takes about a second and Martin M1 about four on a desktop CPU. A Martin M1 job peaks at about 1 GiB of memory. |
| `Sstv:MaxImageBytes` | `26214400` | Largest image accepted (25 MiB). |
| `Sstv:JobTimeout` | `00:01:00` | Give up on an SSTV job (download and rendering) after this long. |

---

## Errors

Problems are sorted by who can do something about them, and each goes to the right place:

| Kind | Examples | The person who ran the command sees | Logged as | Counted as |
| :--- | :--- | :--- | :--- | :--- |
| Expected (user-facing) | nothing found, queue full, not in voice, e621 rate-limiting | the specific reason | Info (Warning if there is an underlying cause) | `<command>.user` |
| Refused | failed permission or voice-channel check | the check's message, privately | Info | `<command>.refused` |
| Track trouble while playing | private video, download failed, undecodable audio | a message in the text channel saying why | Info/Warning/Error | `playback.*` |
| Bugs and outages | anything unexpected | a generic apology only (never internals) | Error with stack trace | `<command>.unexpected`, `playback.unexpected` |

Startup problems (missing token, ffmpeg/yt-dlp/libopus) print one clear line and exit with status 78; any other fatal error exits 1 after logging at Critical. Unhandled and unobserved task exceptions are logged and counted (`unhandled.*`).

The dashboard's **Errors** panel shows the counts by type. Note that errors in a deferred reply (`/play`, `/e621`) are posted in the channel, because Discord fixes a deferred reply's visibility when it is deferred.

## Metrics

All statistics are standard `System.Diagnostics.Metrics` instruments on the meter `Singularity` (names like `singularity.tracks.started`, `singularity.errors`), so any collector can read them, for example `dotnet-counters monitor --name Singularity Singularity`, or OpenTelemetry. The dashboard is just one consumer. Tags are low-cardinality (command name, resolver, error type); no instrument carries a guild, channel or user.

---

## Logging & Dashboard

**Console logs** use a compact, coloured one-line format (`NO_COLOR=1` disables colour; `LOG_FORMAT=json` switches to JSON lines for log shippers). Noisy framework and library output is
hidden by default; override any level with the usual settings, e.g. `Logging__LogLevel__Singularity=Debug` or `Logging__LogLevel__NetCord=Information`.
Guild/user context appears after each line.

**Dashboard:** a read-only status page at <http://127.0.0.1:8787/> (loopback only by default) showing aggregate statistics: uptime, connected servers (a count), voice sessions, queued and
played tracks, errors, command usage, resolver stats, CPU/memory and a feed of recent events. It never shows guild, channel or user identifiers: only totals, and log lines with long numeric IDs removed.

| Setting | Default | |
| :--- | :--- | :--- |
| `Dashboard:Enabled` | `true` | Set `false` to turn it off. |
| `Dashboard:Port` | `8787` | |
| `Dashboard:Host` | `127.0.0.1` | Any other address requires `Dashboard:Token`; open the page with `?key=<token>`. |
| `Dashboard:Token` | _(none)_ | Bearer token (`Authorization: Bearer …` or `?key=`). |

JSON is available at `/api/stats` and a health check at `/healthz`.

---

## Music Command Reference

| Command | Description |
| :--- | :--- |
| `/play <query>` | Play a URL or search query (optional `next` flag). Spotify track links search YouTube by artist and title, so versions may differ. Spotify albums and playlists are unsupported. |
| `/search <query>` | List the best matches in a menu and queue the one you pick. |
| `/skip` | Skip the current track. The requester, someone with Move Members, or whoever is alone with the bot skips immediately; otherwise it is a majority vote. |
| `/stop` | Stop playback and clear the guild queue (Move Members, or alone with the bot). |
| `/queue [page]` | Show upcoming tracks, 10 per page, with page buttons and a menu to remove songs. |
| `/remove <position>` | Remove a song from the queue (the person who queued it, or Move Members). |
| `/status` | Show the current song with playback controls. |
| `/loop [mode]` | Repeat nothing (`Off`), the current song (`Track`) or the whole queue (`Queue`). Without a mode it moves to the next one. |
| `/shuffle` | Randomize the order of the current queue. |
| `/leave` | Disconnect the bot from the voice channel (Move Members, or alone with the bot). |
| `/schedule play <time> <query>` | Play a track in your voice channel later, within 24 hours. `time` is a delay (`30m`, `1h30m`) or a clock time (`21:00`, `9pm`). At that time the bot joins the channel if anyone is in it, and quietly drops the play if nobody is. Supports `next`. |
| `/schedule list` | Show the plays waiting in this server. |
| `/schedule cancel <id>` | Cancel a scheduled play (the person who scheduled it, or Move Members). |

Scheduled plays are kept in memory: restarting the bot forgets them.

Replies are Components V2 messages. `/status` carries Skip, Loop, Shuffle, Stop, Queue and Refresh buttons that follow the same rules as the commands; they only work for people in the bot's voice channel.

---

## Booru Command Reference
| Command | Description |
| :--- | :--- |
| `/e621 <tags>` | Searches for a random post. Supports optional `<type>` and `<rating>` filters.

---

## SSTV Command Reference
| Command | Description |
| :--- | :--- |
| `/sstv <image>` | Encodes the image as SSTV audio, sends it through a simulated channel, decodes it like a receiver and replies with an mp4 of the picture arriving line by line, with the transmission audio. Optional `<mode>` (Robot36, 37 s, or Martin M1, 2 min), `<signal>` (shortwave radio, a phone recording a speaker, or clean hiss) and `<noise>` (light, normal, heavy). Each run gets different noise. Only the finished video is posted; problems are told only to the person who asked. |
| _Apps → Send as SSTV_ | Message context menu: the same with Robot36 over shortwave radio, using the first image attached to the message. |
