# Media3 + ExoPlayer Android migration — design

Date: 2026-12-02
Status: Draft for approval

## Problem

Android playback and Android Auto still use the deprecated `androidx.media`
compat APIs (`MediaBrowserServiceCompat`, `MediaSessionCompat`) and SoundFlow as
the Android audio engine. The compat library is deprecated in favour of Media3,
and keeping our own media-session/notification plumbing means carrying two
parallel implementations of playback state, notification actions and library
browsing.

CameraX has already replaced the legacy QR camera. This document covers the
remaining migration: Media3 + ExoPlayer on Android only.

## Intent

Use the standard Android media stack on Android:

- `androidx.media3.session.MediaLibraryService`
- `androidx.media3.session.MediaSession` / `MediaLibrarySession`
- `androidx.media3.exoplayer.ExoPlayer`
- Media3's own media notification and foreground service

Keep SoundFlow on desktop and iOS. The shared `IAudioPlayer` abstraction and
`MainViewModel` stay the source of truth.

## Goals

- Replace `AndroidMediaSession` (`MediaSessionCompat`), `AutoMediaBrowserService`
  (`MediaBrowserServiceCompat`) and `MediaPlaybackService` with one Media3
  service/session implementation.
- Play Android audio through ExoPlayer behind `IAudioPlayer`.
- Preserve Android Auto browsing: station grid, tap-to-play, setup-required
  state, and the current playback controls.
- Preserve notification controls: play/pause, seek back, seek forward, skip
  previous, skip next.
- Keep the server authoritative for skips/queue changes.
- Keep the Android battery behaviour fixed earlier: pause/end releases audio
  output and no custom wake lock is held.
- Keep the app's metadata, artwork, progress sync, offline downloads, and
  media-session coordinator behaviour unchanged from the user's perspective.

## Non-goals

- Changing desktop/iOS playback from SoundFlow.
- Replacing the server-side station/episode model with an ExoPlayer queue.
- Changing the QR scanner further.
- Changing the app's UI.
- Bumping `versionCode`/`versionName` or creating tags.
- Adding a second media app identity for testing.

## Anti-goals

- Two audio engines playing at once.
- A native ExoPlayer queue that diverges from the server's queue.
- Losing Android Auto's ability to start the app before the UI exists.
- Keeping a foreground/wake lock after pause.
- Losing notification controls or showing a blank media item.
- Double-loading or restarting the stream when Media3 and the ViewModel both
  react to a station tap.

## Constraints

- Android project only; shared projects must not reference Media3.
- `MainViewModel` and `IAudioPlayer` keep their public shape.
- Media3 packages: `Xamarin.AndroidX.Media3.Session` and
  `Xamarin.AndroidX.Media3.ExoPlayer` (1.11.1), transitive Common.
- Remove `Xamarin.AndroidX.Media` once the compat files are gone.
- Debug builds may be installed on the connected phone for verification, using
  the same version code as the installed app.
- Do not install a higher version or change versioning.

## Design

### 1. Audio engine

Add an Android-only `ExoPlayerAudioPlayer : IAudioPlayer`.

- One `ExoPlayer` instance is owned by a process-wide `Media3SessionHost` so the
  Media3 `MediaSession` and the audio player share the same player.
- `Load(url)` sets a `MediaItem` for the URL, prepares, and records
  `CurrentUrl`. It is idempotent: loading the URL already prepared must not
  restart it.
- `Play`/`Pause`/`Stop`/`Seek`/`Volume` delegate to ExoPlayer.
- `PositionSeconds`/`DurationSeconds` map ExoPlayer values to the shared
  interface (`C.TimeUnset` → 0).
- A main-thread handler polls position/duration every 500 ms while playback is
  intended (`playWhenReady`) and raises the existing
  `PositionChanged`/`DurationChanged` events. It also raises `PositionChanged`
  immediately after a seek or position discontinuity, even while paused.
- `IsPlaying` maps to ExoPlayer’s `PlayWhenReady` (user intent), not the
  transient `IsPlaying` render flag, and `PlaybackStateChanged` is raised when
  `PlayWhenReady` changes. A rebuffer therefore does not look like a pause and
  cannot leave the ViewModel stuck paused. `STATE_ENDED` maps to
  `PlaybackEnded`.
- Audio attributes: media/music, `handleAudioFocus: false`; the existing
  `AndroidAudioFocus` remains responsible for focus and pauses the ViewModel,
  which pauses ExoPlayer.
- `SetHandleAudioBecomingNoisy(true)`.
- No custom wake lock and no `SetWakeMode`; audio playback holds what it needs,
  and pause releases it.
- Local downloaded episodes are loaded as `file://` URIs; streaming episodes as
  `https://` URIs.

Add `AudioPlayerHost.Factory` in the shared project, following
`MediaSessionHost`. Android sets it in `Application.OnCreate`; desktop/iOS leave
it null and keep `new SoundFlowAudioPlayer()`.

ExoPlayer state is reported through the existing `IAudioPlayer` events only;
the shared ViewModel keeps owning station, queue and progress logic.

### 2. Media3 session and service

`Media3SessionHost` (Android) owns:

- the shared `ExoPlayer`,
- a `MediaLibrarySession`,
- a `Media3MediaSession : IMediaSessionService` adapter,
- the `ExoPlayerAudioPlayer` wrapper.

`Application.OnCreate` ensures the host and sets:

```csharp
AudioPlayerHost.Factory = () => Media3SessionHost.EnsureCreated(this).AudioPlayer;
MediaSessionHost.Factory = () => Media3SessionHost.EnsureCreated(this).Service;
```

`Media3LibraryService : MediaLibraryService`:

- `OnCreate` ensures the shared host and, if Android Auto started before the UI,
  creates `App.SharedViewModel` and the `MediaSessionCoordinator` exactly like
  the old browser service did.
- `OnGetSession` returns the process-wide session.
- `ExoPlayerAudioPlayer.Play()` calls
  `Media3SessionHost.EnsureServiceStarted(context)`, which starts
  `Media3LibraryService` as a foreground service. This gives UI-started playback
  the Media3 notification/foreground service even though the app controls the
  player in-process.
- Manifest intent filters:
  - `androidx.media3.session.MediaLibraryService`
  - `android.media.browse.MediaBrowserService`
- `foregroundServiceType="mediaPlayback"`, exported.

Media3 owns the media notification and foreground service. The old
`MediaPlaybackService` and its manual notification builder are removed.

### 3. Library browsing

`MediaLibrarySession.Callback`:

- **Root:** one browsable `ohrbob_root` item titled “Ohrbob”.
- **Children:** stations from `App.SharedViewModel.Stations`, each a playable
  `MediaItem` with `mediaId = station id`, title, and artwork URI.
- **Setup required:** if no server/token is configured, return a root item that
  says “Set up Ohrbob on your phone” (or an empty root with that title) instead
  of failing.
- **Cold start:** preserve the old browser behaviour. If stations have not
  loaded yet, return a “Loading…” placeholder and notify children changed once
  they arrive. If the first sync failed, retry once via the existing
  `RetryConnectionAsync` before giving up. Never show an empty tree on a cold
  start where the old service would have waited.
- **Selection ownership:** Media3 owns the media item; the ViewModel does not
  load it a second time.
  - Add an internal `MainViewModel.OpenStationForExternalPlaybackAsync(string
    stationId)` that opens the station, sets `IsPlaying = true`, suppresses the
    normal `_player.Stop()/LoadAudioUrlAsync` for that URI change, and returns
    the resolved `CurrentEpisodeStreamUri` plus title/artwork.
  - Grant `InternalsVisibleTo("Ohrbob.App.Android")` so the Android layer can
    call it; the shared public surface is unchanged.
  - The Media3 callback returns a `MediaItem` with the resolved URI and
    metadata. Media3 sets it on ExoPlayer. Because the ViewModel suppressed its
    own load, there is no double-load and no position reset.
  - UI-initiated station selection continues through the normal ViewModel path
    and `ExoPlayerAudioPlayer.Load`; only Media3-initiated selection uses the
    external-playback method.
- **Unknown items:** return an empty result; never throw.

### 4. Controls and notification

Use **standard Media3/Player commands**, not custom commands, so hardware media
buttons, Android Auto, Assistant and the notification all agree.

- Introduce a `Media3PlayerBridge : ForwardingPlayer` around the shared
  `ExoPlayer`. The Media3 `MediaSession` uses the bridge; the audio player uses
  the underlying ExoPlayer.
- The bridge advertises `COMMAND_SEEK_TO_NEXT`, `COMMAND_SEEK_TO_PREVIOUS`,
  `COMMAND_SEEK_BACK`, `COMMAND_SEEK_FORWARD`, and play/pause.
- `SeekToNext`/`SeekToPrevious` route to the ViewModel's existing skip commands
  (server-authoritative queue), not to an ExoPlayer playlist.
- `SeekBack`/`SeekForward` use the existing 15 s back / 30 s forward behaviour.
- Standard play/pause/seek are handled by ExoPlayer; its state changes flow back
  through `ExoPlayerAudioPlayer` to the ViewModel.
- Media3’s own notification uses these standard commands; add a custom layout
  only if needed to keep all five controls visible.

Metadata:

- `ExoPlayerAudioPlayer`/`Media3SessionHost` update the current `MediaItem`'s
  `MediaMetadata` (title, artist, artwork URI, duration) from
  `Media3MediaSession.Update(MediaSessionInfo)`.
- Update the media item without resetting the playback position.
- `SetSessionActivity` opens `MainActivity` when the notification is tapped.

### 5. Removals

Delete:

- `Ohrbob.App.Android/Media/AndroidMediaSession.cs`
- `Ohrbob.App.Android/Media/AutoMediaBrowserService.cs`
- `Ohrbob.App.Android/Media/MediaPlaybackService.cs`

Remove the `Xamarin.AndroidX.Media` package. Keep `AndroidAudioFocus`.

`MediaSessionCoordinator` stays; the Media3 adapter implements
`IMediaSessionService` so the shared coordinator is unchanged.

## Testing and verification

Shared tests must stay green (currently 337).

Android-specific tests/checks:

- A pure `MediaItemMapper` helper (station → MediaItem, setup-required root,
  metadata) can be unit-tested with fake station data.
- Build the Android project and install a debug build with the same version
  code as the installed app (no version bump).
- `dumpsys activity services` shows `Media3LibraryService`.
- `dumpsys media_session` shows the Media3 session and metadata.
- Notification appears; play/pause, seek ±, skip next/prev work.
- Start playback, pause, confirm the media notification state stops and no
  `MmapPlayback`/custom wake lock remains attributed to the app.
- Simulate a rebuffer/slow network and confirm the ViewModel stays in
  “playing” intent rather than pausing itself.
- Seek while paused and confirm `PositionSeconds`/offline snapshot update.
- Android Auto cold start: open the car/browser before stations load and confirm
  the “Loading…” placeholder is replaced when stations arrive, and the
  setup-required message appears when unconfigured.
- Android Auto: use the connected phone/car (or Desktop Head Unit if available)
  to confirm:
  - stations appear in the browse tree,
  - tapping a station plays it without double-loading/restarting,
  - play/pause/seek/skip controls work from the car and headset buttons,
  - the setup-required message appears when unconfigured.
- Reconnecting from the QR scanner still works after the migration.

## Risks

- Media3’s library/selection callbacks are asynchronous (`ListenableFuture`);
  resolve them on the UI thread and never block the session thread.
- Metadata updates via `ReplaceMediaItem` must not restart playback.
- Media3’s custom notification layout must show all five controls; verify on
  device.
- Android Auto may launch the service before the UI; preserve the old eager
  ViewModel/coordinator creation.
- ExoPlayer duration can be `C.TimeUnset` for some streams; map it to 0.

## Decisions left to the builder

- Exact Media3 1.11.1 C# binding names for `ForwardingPlayer` overrides and the
  `MediaLibrarySession.Callback` methods (verified during implementation).
- Whether the custom notification layout needs explicit standard buttons or
  Media3 supplies all five from the advertised commands.
- Exact station item metadata fields (artwork URI vs embedded art).
- Whether `WAKE_LOCK` must be added for Media3’s foreground service (add only
  if the manifest/merge requires it).
- How `OpenStationForExternalPlaybackAsync` is exposed internally without
  widening the public ViewModel API beyond `InternalsVisibleTo`.
