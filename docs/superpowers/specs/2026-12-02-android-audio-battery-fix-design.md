# Android Auto battery drain fix — design

Date: 2026-12-02
Status: Draft for approval

## Problem

A phone running Ohrbob through Android Auto drained noticeably. Device evidence
showed four separate contributors:

1. **The audio output device is started even when nothing is playing.**
   `SoundFlowAudioPlayer.InitializePlaybackAsync` calls `device.Start()`
   unconditionally. Opening or preloading an episode (including Android Auto
   launching the app paused) therefore opens a long-lived AAudio stream and
   acquires the `MmapPlayback` partial wake lock.
2. **Pause and end-of-episode never stop the audio device.**
   `SoundPlayer.Pause()` only sets `Enabled = false` / `State = Paused`; it does
   not stop the underlying `AudioPlaybackDevice`. `OnPlaybackEnded` also leaves
   the device running. Only `Stop()`/dispose tears it down.
3. **A stalled network stream keeps the audio callback alive forever.**
   `HttpBufferingStream.Read` loops with `Thread.Sleep(50)` until data arrives
   or the download completes. If the network dies, the callback, device, and
   wake lock can stay alive indefinitely.
4. **Idle background work keeps waking the process.** `MainViewModel` writes
   the offline snapshot every 10 s and polls status every 15 s. Logcat showed
   explicit GCs every 10–20 s while the app was idle. Status polling also keeps
   running (and failing) while the OS reports no network.

Observed sessions:

- 2026-12-01 16:43–17:42: Android Auto session; app held audio focus and was the
  active media app; force-stopped at 17:42:24.
- 2026-12-02 17:44–19:24: clean reproduction; media session stayed `PAUSED` at
  46:10 while the AAudio stream remained `started` and `MmapPlayback` was held
  for 1 h 40 min.
- 2026-12-02 07:36: OS killed the app for excessive CPU.

## Goals

- When playback is paused or an episode ends, release the audio device and the
  `MmapPlayback` wake lock promptly.
- Never open/start audio output for a loaded but non-playing episode.
- When the network stalls during playback, stop playback and release the device
  within a bounded time instead of waiting forever.
- While paused/idle, stop periodic snapshot writes and stop periodic status
  polling when the OS reports no network.
- When a connection attempt fails because the OS is offline, subscribe to the
  OS network-change notification and retry once the network is back — do not
  busy-poll while offline.
- Never block the Avalonia UI thread on audio teardown.
- Preserve offline playback, resume position, Android Auto controls, and media
  session behavior.

## Non-goals

- Changing codecs, audio quality, the SoundFlow backend, or UI.
- Reworking episode pre-fetch/download policy.
- Fixing Android Auto or the head unit.
- Changing the server protocol or polling endpoint semantics.

## Anti-goals

- Stopping playback on a healthy, momentarily empty buffer.
- Losing the saved resume position when pausing.
- Deleting prefetched episodes or changing which episodes are downloaded.
- Making Android Auto show a stopped/error state after a normal pause.
- Freezing the UI while a stalled audio callback is being torn down.
- Retrying forever in the background while the phone has no network.

## Design

### 1. Playback device lifecycle and teardown

Introduce an internal `PlaybackDeviceLifetime` that owns the
`AudioPlaybackDevice`:

- A small seam (`IPlaybackDevice` + adapter) makes it testable without native
  audio; the adapter forwards `Start`, `Stop`, `IsRunning`, `Dispose`.
- Requests are non-blocking and serialized on one worker. `RequestStart()` and
  `RequestStop()` store the latest desired state and wake the worker; the worker
  applies the latest state. Last request wins, so a quick pause → play cannot
  leave the device stopped while the UI says playing.
- Start/stop/dispose are idempotent and guarded so a released lifetime never
  touches a disposed device.
- The lifetime is **per attached device**. `Load()` releases the old one and
  creates a new one after the new device is initialized.

Teardown sequencing (resolves the builder check):

- `SoundFlowAudioPlayer.Stop()` detaches the full playback session (player,
  device, provider, buffer/local stream, temp file) and queues teardown on the
  lifetime worker. It updates `_isPlaying`/events immediately and returns; it
  does **not** wait on the audio callback.
- Teardown order on the worker: stop device → dispose device → dispose player
  (which disposes the provider and source stream) → delete temp file. This
  prevents disposing a stream still in use by a callback and avoids the
  `MiniAudioEngine._activeDevices` race.
- `Load()` is async and **awaits the previous teardown before creating a new
  device**. This keeps station switches correct without blocking the UI.
- A pending teardown is exposed internally so tests can await it.

`SoundFlowAudioPlayer` changes:

- `InitializePlaybackAsync`: attach player and device, but **do not start** the
  device.
- `Play()`: set playing, `_player.Play()`, then `RequestStart()`.
- `Pause()`: set not playing, `_player.Pause()`, then `RequestStop()`.
- `OnPlaybackEnded`: set not playing, `RequestStop()` (queued; never call
  `Stop()` from the audio callback), then raise the existing events.
- `Stop()` / `Dispose()`: detach and queue session teardown as above.

### 2. Stalled stream handling

`HttpBufferingStream` gets a configurable `stallTimeout` (default **30 s**) and an
`onStalled` callback:

- `Read` remembers when it last obtained bytes. While the download is incomplete
  and no new bytes arrive for `stallTimeout`, it invokes `onStalled` once and
  returns `0` (EOF).
- `SoundFlowAudioPlayer` wires `onStalled` to a `HandleStalledStream()` safety
  net that:
  - logs a warning and cancels the current load CTS,
  - sets `_isPlaying = false`, raises `PlaybackStateChanged(false)` and
    `PlaybackEnded` (same threads/pattern as the existing end-of-stream path),
  - requests device stop through the lifetime worker.
- Full session/temp-file teardown stays on the next `Load()`/`Stop()`; doing it
  from the audio thread could race an auto-advance to the next episode. The
  battery-critical part — stopping the device — happens immediately.
- This means battery release does **not** depend on SoundFlow emitting
  `PlaybackEnded` for an unknown-length/incomplete source.
- The timeout is injectable so tests can use a short value; a normally buffering
  stream is unaffected.

### 3. Background work

`MainViewModel`:

- Replace the 10 s unconditional `SaveOfflineSnapshot()` with
  `SaveOfflineSnapshotIfChanged()`:
  - Compute a cheap string signature from all persisted fields: active station,
    profile name/color, station ids/names/covers/flags, station host-pace/aging,
    current episode, position, and every persisted playlist item field
    (including completion, title/description/artist/cover/stream URI/published
    date).
  - If the signature matches the last saved one, skip snapshot rebuild and disk
    write. `_snapshot` stays valid because it matches the last save.
  - If it differs, rebuild the snapshot, save, and store the new signature.
- Run `_syncTimer` only while `IsPlaying`:
  - Follow **all** `IsPlaying` transitions, including those originating from the
    player (`_isUpdatingStateFromPlayer`). Move timer start/stop outside that
    early-return.
  - On play: start the timer. On pause: stop it, then call
    `SaveOfflineSnapshotIfChanged()` and `SyncProgressAsync(allowPaused: true)`
    once.
  - This removes 10 s wakeups while idle while keeping progress sync during
    playback.
- Make `_statusTimer` adaptive:
  - 15 s while playing and healthy (current behavior).
  - 60 s while paused.
  - On consecutive failures while the network is up, back off 30 s → 60 s →
    120 s → 300 s (cap), and reset to the base interval on success.
  - Stop polling entirely while the OS reports offline; the network monitor
    (section 4) takes over.
  - Keep `DispatcherTimer`; no new timer types.

### 4. OS network-change subscription (all platforms)

Add an `INetworkMonitor` abstraction in the shared project:

```csharp
public interface INetworkMonitor
{
    bool IsOnline { get; }
    event EventHandler? NetworkBecameAvailable;
    void StartWatching();
    void StopWatching();
}
```

A shared `NetworkMonitorBase` owns the offline → online transition logic
(idempotent start/stop, only raise `NetworkBecameAvailable` on a real
offline → online transition). Platform monitors call `Update(isOnline)` from
their native callback. A shared `ManagedNetworkMonitor` implements the base
with `NetworkChange.NetworkAvailabilityChanged` / `NetworkAddressChanged` plus
`NetworkInterface.GetIsNetworkAvailable()` and is the default for tests and any
unknown platform.

Platform wiring follows the existing `QrScannerProvider`/`MediaSessionHost`
pattern: `NetworkMonitorProvider.Current`, set in the platform entry point
before Avalonia creates the view model.

| Platform | Implementation |
|---|---|
| **Android** | `AndroidNetworkMonitor` using `ConnectivityManager.RegisterDefaultNetworkCallback`; online only when the active network has `NET_CAPABILITY_INTERNET` + `NET_CAPABILITY_VALIDATED`. Add `android.permission.ACCESS_NETWORK_STATE`. |
| **iOS** | `AppleNetworkMonitor` in `Ohrbob.App.iOS` using `Network.NWPathMonitor`; online when the path status is `Satisfied`. Start/stop the monitor on its own dispatch queue. |
| **macOS** | `MacNetworkMonitor` in `Ohrbob.App.Desktop` using the SystemConfiguration `SCNetworkReachability` callback (P/Invoke) scheduled on the main CFRunLoop; fall back to `ManagedNetworkMonitor` if the native setup fails. |
| **Windows** | `WindowsNetworkMonitor` in `Ohrbob.App.Desktop` using `NetworkChange` / `NetworkInterface.GetIsNetworkAvailable()` (the .NET implementation is backed by the Windows network status APIs). No Windows-only TFM needed. |
| **Linux** | `LinuxNetworkMonitor` in `Ohrbob.App.Desktop` using NetworkManager’s D-Bus signals (`org.freedesktop.NetworkManager` state/connectivity) through the already-referenced `Tmds.DBus.Protocol`; fall back to `ManagedNetworkMonitor` when NetworkManager is unavailable. |
| **Unknown/test** | `ManagedNetworkMonitor` (managed fallback). |

`Ohrbob.App.Desktop/Program.cs` selects the desktop monitor by
`OperatingSystem.IsMacOS()` / `IsWindows()` / `IsLinux()` before Avalonia
starts. `AppDelegate` does the same for iOS; `Application.OnCreate` for Android.

- `MainViewModel` behavior:
  - On a connection/status failure, check `_network.IsOnline`.
  - If the OS says offline: stop `_statusTimer`, call `StartWatching()`, and do
    not retry until the event arrives.
  - On `NetworkBecameAvailable` (marshalled to the UI thread): call
    `RetryConnectionAsync()` once. On success, `StopWatching()`. On another
    offline failure, keep watching.
  - If the network is up but the server is unreachable: do not use the network
    watcher; keep the backoff polling from section 3.
  - `Disconnect()` and dispose unsubscribe.

## Testing

- `PlaybackDeviceLifetime`: fake device verifies start, stop, idempotency,
  last-request-wins, no concurrent start/stop, release, and teardown ordering.
- `SoundFlowAudioPlayer`: verify `Pause()` and `OnPlaybackEnded` request a stop;
  verify initialization does not start the device; verify stall triggers the
  safety-net teardown. Use the internal seam + reflection, matching the existing
  lifecycle test style.
- `HttpBufferingStream`: normal reads still work; a stalled stream returns 0
  after the timeout and invokes `onStalled` exactly once; a completed stream
  never times out.
- `MainViewModel`:
  - unchanged snapshot is not written; a changed position/playlist is written;
  - sync timer starts/stops with `IsPlaying` regardless of state origin;
  - status interval backs off on server failures and resets on success;
  - an offline failure stops polling and subscribes to the monitor;
  - `NetworkBecameAvailable` triggers one reconnect, and success unsubscribes.
- `AndroidNetworkMonitor`/manifest: permission present; callback registration is
  unit-tested through a thin wrapper where practical.
- `NetworkMonitorBase`: offline → online raises exactly once; online → online
  does not raise; stop/start is idempotent and unsubscribes.
- Platform monitors share the transition logic in `NetworkMonitorBase`, so the
  native callback wrappers stay thin. Manual verification per platform is
  listed below.
- Full `dotnet test` must stay green.

## Device verification

Per `agents.md`, do not install a build or pick a version. Ask the human for the
build to verify. On device, pause during an Android Auto session and check:

- `dumpsys audio` no longer reports the app's AAudio player as `state:started`.
- `dumpsys power` no longer shows `MmapPlayback` attributed to the app UID.
- Play/pause/skip from Android Auto still work, and resume position is preserved.
- Turn the network off/on: the app waits for the OS event and reconnects once.

Per-platform network verification:

- **Android:** `adb shell svc wifi disable` / `enable` (or airplane mode), then
  confirm one reconnect attempt per transition.
- **iOS:** toggle Wi-Fi/airplane mode in the simulator or device.
- **macOS:** turn Wi-Fi off/on and watch the reconnect.
- **Windows:** disable/enable the active adapter.
- **Linux:** disconnect/reconnect Wi-Fi or the default route (NetworkManager).

## Constraints

- .NET 10 / Avalonia; no new dependencies.
- SoundFlow 1.4.1 semantics (pause does not stop the device).
- Must not regress offline playback or media-session/Android Auto commands.
- UI thread must never block on audio teardown.

## Decisions left to the builder

- Exact internal seam shape (`IPlaybackDevice` adapter vs. a narrower delegate).
- Exact stall timeout default (30 s proposed) and log wording.
- Exact status backoff schedule (proposed above).
- How to expose timer/lifetime state for tests (internal accessor vs. reflection).
