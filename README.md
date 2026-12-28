# AirPlay Receiver for Windows

Turn a Windows 10/11 PC into an AirPlay target, so an iPhone or iPad can mirror
its screen to it, play a video to it, or show a photo on it.

## What works

| Mode | How you use it | Notes |
|------|----------------|-------|
| **Screen mirroring** | Control Center → Screen Mirroring | Full path is implemented: pairing, FairPlay key unwrap, AES-CTR stream decryption, H.264 decode, AAC-ELD audio. |
| **AirPlay Video (URL playback)** | The AirPlay button inside an app that hands over a normal `https://` media URL | The receiver becomes the player: it fetches and decodes the URL itself. Play/pause, scrub and volume come from the phone. |
| **YouTube** | AirPlay button in the YouTube app | YouTube hands over `mlhls://localhost/master.m3u8`, which only the phone can resolve, so the receiver pulls each playlist back over the reverse channel (the "FCUP" exchange) and re-serves them to its own player from loopback. **VOD only.** |
| **Photos (single photo)** | AirPlay button on a photo in Photos | The phone `PUT`s a JPEG; it is decoded and shown on the same surface video uses, so it inherits letterboxing and fullscreen. |

## What does not work

- **DRM-protected video** — Netflix, Disney+, Prime Video, the Apple TV app.
  These use FairPlay Streaming, whose content keys never leave Apple silicon.
  This is not a missing feature; no non-Apple receiver can play them.
- **YouTube live streams.** The FCUP exchange fetches each playlist once, so a
  sliding live-edge playlist is never refreshed. Uploaded videos (VOD) play.
- **AirPlay from a browser tab** (Safari/Chrome page mirroring) — untested and
  not supported.
- **Photo slideshows.** Only the single-photo push is implemented. A slideshow
  asks the *receiver* to pull each image back over a reverse channel, which
  needs a request/response correlator this receiver does not have yet.

### Known limitation

HLS playback (the YouTube path especially) can stall for ~2–3 seconds at some
segment boundaries over a slow or distant connection. Demux, decode and present
share one thread, so a slow segment fetch blocks the frames already decoded.
Moving the demuxer to its own thread is the fix and is not done yet.

## Download and run

> **⚠️ Skip the old 1.0.0 and 1.1.0 releases.** Their `AirPlayReceiverSetup.exe`
> was built by hand without the video decoder DLLs, so it installs fine but
> mirrors only a black screen. Use a release newer than 1.1.0. If there isn't one
> yet, use a workflow build (see "If a release is missing a download" below) or
> build from source.

Go to the [**Releases** page](../../releases), pick the newest release, and take
either download — they're the same app:

- **`AirPlayReceiverSetup.exe`** — the installer. **Recommended:** it adds a
  Start-menu entry and an uninstaller, and pre-approves the receiver in Windows
  Firewall so there's no prompt to get wrong. Needs admin rights.
- **`AirPlayReceiver-win-x64.zip`** — portable, no install. Right-click →
  **Extract All**, then run **`AirPlayReceiver.exe`** from the extracted folder
  (don't run it from inside the zip). No .NET install needed — it's
  self-contained.

Then:

1. Windows SmartScreen will warn that the app is unrecognized (it isn't code
   signed). Click **More info** → **Run anyway**.
2. **Zip only:** Windows Firewall prompts on first launch — **allow access on
   Private networks**. The receiver listens on UDP 5353 (discovery), TCP 7000
   (control), and UDP 7011 (video), plus a few per-session ports. It won't be
   discoverable if you decline. The installer sets these rules up for you.
3. On your iPhone: open Control Center → **Screen Mirroring** → pick your PC.
   Not sure which entry is yours? The receiver window shows the exact name it
   advertises ("Discoverable in Screen Mirroring as …"). For video or a photo,
   use the AirPlay button inside the app instead.

Press **F11** or double-click the window to toggle fullscreen.

### If a release is missing a download

Every run of the build workflow leaves both files attached to it: open the
[**Actions** tab](../../actions/workflows/release.yml), click the most recent
successful run, and grab `AirPlayReceiver-win-x64` under **Artifacts**.
(Downloading Actions artifacts requires being signed in to GitHub.)

## Requirements

- Windows 10 version 1809 (build 17763) or newer, **64-bit (x64 only)**
- The PC and the iPhone/iPad on the **same network and subnet** (see below)
- The installer and the release zip both bundle the native **FFmpeg 7.x** DLLs the app needs.
  Building from source means supplying them yourself — see [BUILD.md](BUILD.md).

## How devices connect

AirPlay runs over your local IP network — there is no Bluetooth involved, so
the PC needs no Bluetooth hardware and pairing happens automatically over the
network. Any of these setups work:

- **Wi-Fi** — PC and iPhone on the same Wi-Fi network (the usual setup).
- **Ethernet** — the PC can be wired to the same router the iPhone's Wi-Fi
  hangs off; wired + wireless on one subnet is fine.
- **Windows Mobile Hotspot** — no router? Turn on **Settings → Network &
  internet → Mobile hotspot** on the PC and join the iPhone to it. The
  receiver listens on the hotspot adapter too.

The receiver accepts connections over both **IPv4 and IPv6** on every network
adapter. Discovery uses mDNS/Bonjour (UDP 5353), control uses Apple's RTSP
dialect (TCP 7000), and the media streams follow on ports negotiated per
session. Apple's Bluetooth-assisted "peer-to-peer AirPlay" (mirroring without
a shared network, as an Apple TV can) relies on Apple-proprietary hardware
support and is not possible on a Windows PC.

## Troubleshooting

**Start with the log.** Every run writes one to
`%LOCALAPPDATA%\AirPlayReceiver\logs\airplay-<date>-<pid>.log` (paste that path
into Explorer's address bar; the ten most recent runs are kept). Its first lines
are an environment banner that reports `PRESENT`/`MISSING` for each native DLL —
a `MISSING avcodec-61.dll` or `MISSING playfair.dll` explains a black window
immediately.

**Then look for `[Pipeline]`.** During a mirroring session the log gets one
summary line every five seconds, and it localises a black screen in one glance:

```
[Pipeline] rx=312 rejected=0 submitted=312 decoded=311 presented=311 decrypt=yes (5s)
```

| What you see | What it means |
|--------------|---------------|
| `rx=0` | The video stream never arrived — firewall, or the phone couldn't reach the port. |
| `rejected` ≈ `rx` | Frames arrive but decrypt to garbage — the FairPlay key unwrap failed (check `playfair.dll`). |
| `submitted>0`, `decoded=0` | The decoder is the problem (missing or mismatched FFmpeg). |
| `decoded>0`, `presented=0` | The renderer is the problem. |

The window itself also says so: if a session has been live for five seconds with
no frame presented, the HUD shows "Session active but no video frames" and the
path of the log file.

| Symptom | Fix |
|---------|-----|
| PC doesn't appear under Screen Mirroring | Same network and subnet? Firewall allowed for Private networks? Some guest/corporate networks block mDNS between devices — the Mobile Hotspot setup above sidesteps that. |
| "Windows protected your PC" | SmartScreen — click **More info** → **Run anyway**. |
| App closes right away | If you used the zip, check that you extracted the whole thing rather than running the exe from inside it. |
| Connects, but the window stays black | Read the log as above — the `[Pipeline]` line names the failing stage. |
| A video from Netflix / Disney+ / Prime / Apple TV won't start | Expected: FairPlay DRM, which cannot be played on a non-Apple receiver. |
| A YouTube video won't start | Live streams aren't supported. Try an uploaded video. |
| YouTube playback pauses for a couple of seconds now and then | Known limitation — see the note above. |

## Building from source

See **[BUILD.md](BUILD.md)** for the Visual Studio setup, and
**[ARCHITECTURE.md](ARCHITECTURE.md)** for how the protocol and pipeline fit
together.

## Releasing

Pushing a version tag builds the app and publishes a release with both
`AirPlayReceiverSetup.exe` and `AirPlayReceiver-win-x64.zip` attached. Both
`v`-prefixed and bare tags work (existing releases use the bare form):

```
git tag 1.2.0
git push origin 1.2.0
```

The tag name becomes the installer's version in Programs & Features. If a
release for the tag already exists, the workflow adds the files to it instead of
creating a new one. The same workflow can also be run manually from the Actions
tab.

The installer is built with [Inno Setup](https://jrsoftware.org/isinfo.php) from
[`installer/AirPlayReceiver.iss`](installer/AirPlayReceiver.iss) — see
[BUILD.md](BUILD.md) to build it locally.
