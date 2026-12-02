# Media3 + ExoPlayer Android Migration Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace Android’s deprecated media-compat playback/browser stack with Media3 + ExoPlayer while keeping SoundFlow on desktop/iOS and preserving Android Auto behaviour.

**Architecture:** A shared `AudioPlayerHost` lets Android supply an `ExoPlayerAudioPlayer`. A process-wide `Media3SessionHost` owns one ExoPlayer, a `MediaLibrarySession`, a `Media3PlayerBridge` that advertises standard transport commands, and a `Media3MediaSession` adapter implementing the existing `IMediaSessionService`. `Media3LibraryService` serves the station library and Media3’s notification/foreground service. The ViewModel stays the source of truth for stations, queue and progress.

**Tech Stack:** .NET 10, Avalonia 12, AndroidX Media3 1.11.1 (`Session`, `ExoPlayer`), ExoPlayer, existing NUnit shared tests.

**Spec:** `docs/superpowers/specs/2026-12-02-media3-exoplayer-design.md`

## Global Constraints

- Android-only migration; shared projects must not reference Media3.
- `MainViewModel` and `IAudioPlayer` keep their public shape; use `InternalsVisibleTo("Ohrbob.App.Android")` for the narrow external-playback API.
- Do not bump `versionCode`/`versionName`, create tags, or install a higher version (`agents.md`).
- Debug builds may be installed on the connected phone using the installed version code.
- Preserve Android Auto cold-start, station browsing, setup-required state, and the five playback controls.
- No custom audio wake lock; pause/end must release audio output.
- All shared tests must stay green (`dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj`).

## Review Focus

- **Android Auto cold start before stations/network are ready** — a “Loading…” or setup-required tree must appear, then stations must arrive; never an unexplained empty tree. Covered by Task 4’s placeholder/notify logic and Task 6’s device check.
- **Tapping a station in the car must not double-load or restart** — the ViewModel must suppress its own load for Media3-initiated selection; the item is set once. Covered by Task 1’s external-playback test and Task 6.
- **Rebuffer/slow network must not look like pause** — `IsPlaying` follows `playWhenReady`, not the transient render flag. Covered by Task 2’s mapping and Task 6.
- **Seek while paused** — position and offline snapshot update even when ExoPlayer is not rendering. Covered by Task 2’s position events and Task 6.
- **Notification and foreground lifecycle after Media3 owns it** — the notification must show all five controls and stop on pause. Covered by Task 3/4 and Task 6.

---

### Task 0: Commit the design and plan

**Files:**
- Add: `docs/superpowers/specs/2026-12-02-media3-exoplayer-design.md`
- Add: `docs/superpowers/plans/2026-12-02-media3-exoplayer.md`

- [ ] **Step 1: Commit**

```bash
git add docs/superpowers/specs/2026-12-02-media3-exoplayer-design.md docs/superpowers/plans/2026-12-02-media3-exoplayer.md
git commit -m "docs: plan the Media3 and ExoPlayer migration"
```

---

### Task 1: Shared audio-player host and external playback API

**Files:**
- Create: `Ohrbob.App/Services/AudioPlayerHost.cs`
- Modify: `Ohrbob.App/Properties/AssemblyInfo.cs`
- Modify: `Ohrbob.App/ViewModels/MainViewModel.cs`
- Test: `Ohrbob.App.Tests/Services/AudioPlayerHostTests.cs`
- Test: `Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public static class AudioPlayerHost
  {
      public static Func<IAudioPlayer>? Factory { get; set; }
  }

  internal sealed record ExternalPlaybackRequest(
      string StreamUri, string Title, string? Artist, string? CoverUrl);

  // MainViewModel
  internal Task<ExternalPlaybackRequest?> OpenStationForExternalPlaybackAsync(string stationId);
  ```
- `MainViewModel` constructor uses `player ?? AudioPlayerHost.Factory?.Invoke() ?? new SoundFlowAudioPlayer()`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Test] public void AudioPlayerHost_FactoryIsUsedWhenNoPlayerIsInjected()
{
    var created = new TestAudioPlayer();
    AudioPlayerHost.Factory = () => created;
    var vm = new MainViewModel(new ConfigService(_tempConfigPath), null, null, null, a => a());
    Assert.That(created, Is.Not.Null); // factory ran; assert via a factory call count
}

[Test] public async Task ExternalPlayback_ResolvesStationWithoutLoadingThePlayer()
{
    // Configure a VM with one station and a current stream URI using the
    // existing playlist/status test handler pattern.
    // Await vm.OpenStationForExternalPlaybackAsync("s1").
    // Assert request.StreamUri == current stream, request.Title matches,
    // player.LoadCount == 0, and vm.IsPlaying is true.
}
```

Use a factory-call counter for the first test. Reset `AudioPlayerHost.Factory = null` in `TearDown` so tests do not leak state.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~AudioPlayerHostTests|FullyQualifiedName~MainViewModelBatteryTests"`
Expected: FAIL (host/method missing).

- [ ] **Step 3: Implement**

- Add `AudioPlayerHost` and wire the constructor fallback.
- Add `[assembly: InternalsVisibleTo("Ohrbob.App.Android")]` in `AssemblyInfo.cs`.
- In `MainViewModel`:
  - add `private bool _suppressPlayerLoadForExternalPlayback;`
  - `OpenStationForExternalPlaybackAsync`:
    - find the station by id in `Stations`; return null if absent,
    - set the suppression flag,
    - call the existing `OpenStation(station)`,
    - await `StationPlaybackReadyTask`,
    - build `ExternalPlaybackRequest` from `CurrentEpisodeStreamUri`, `CurrentEpisodeTitle`, `SelectedStation?.Station?.Name`, `CurrentEpisodeCoverUrl`,
    - set `IsPlaying = true`,
    - clear the suppression flag in `finally`, return the request.
  - in `OnCurrentEpisodeStreamUriChanged`, when the flag is set, set `_loadedStreamUri = value` and return before `_ = LoadAudioUrlAsync(value)`.
  - in `OnIsPlayingChanged`, when the flag is set and `value` is true, skip the `LoadAudioUrlAsync`/`_player.Play()` block (the Media3 item will be set by the caller).
- Keep all existing behavior when the flag is false.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~AudioPlayerHostTests|FullyQualifiedName~MainViewModelBatteryTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/AudioPlayerHost.cs Ohrbob.App/Properties/AssemblyInfo.cs Ohrbob.App/ViewModels/MainViewModel.cs Ohrbob.App.Tests/Services/AudioPlayerHostTests.cs Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs
git commit -m "feat(audio): allow a platform audio player and external station resolution"
```

---

### Task 2: Media3 packages and `ExoPlayerAudioPlayer`

**Files:**
- Modify: `Ohrbob.App.Android/Ohrbob.App.Android.csproj`
- Create: `Ohrbob.App.Android/Media/ExoPlayerAudioPlayer.cs`

**Interfaces:**
- Consumes: `IAudioPlayer`.
- Produces:
  ```csharp
  internal sealed class ExoPlayerAudioPlayer : IAudioPlayer
  {
      public ExoPlayerAudioPlayer(ExoPlayer player);
  }
  ```

- [ ] **Step 1: Add packages**

Add to the Android project:

```xml
<PackageReference Include="Xamarin.AndroidX.Media3.Session" Version="1.11.1" />
<PackageReference Include="Xamarin.AndroidX.Media3.ExoPlayer" Version="1.11.1" />
```

Keep the existing packages until Task 5 removes the compat one.

- [ ] **Step 2: Implement `ExoPlayerAudioPlayer`**

- `Load(url)`: if `url == CurrentUrl` and the player is prepared, return; otherwise `Stop()`, create a `MediaItem` with the URI, `SetMediaItem`, `Prepare`, set `CurrentUrl`.
- `Play`/`Pause`/`Stop`: `PlayWhenReady` and `Stop`/`ClearMediaItems`; `Stop` clears `CurrentUrl`.
- `Seek(seconds)`: `SeekTo(seconds * 1000L)` and raise `PositionChanged` immediately.
- `PositionSeconds`/`DurationSeconds`: ExoPlayer values; `C.TimeUnset` → 0.
- `Volume`: `_player.Volume`.
- `Player.Listener`:
  - `OnPlayWhenReadyChanged` → `PlaybackStateChanged(playWhenReady)`.
  - `OnPlaybackStateChanged(STATE_ENDED)` → `PlaybackEnded`.
  - `OnPositionDiscontinuity` → raise `PositionChanged`.
- Main-thread handler poll every 500 ms while `PlayWhenReady`; raise position/duration when changed.
- Audio attributes with media/music and `handleAudioFocus: false`; `SetHandleAudioBecomingNoisy(true)`.
- `Dispose`: remove listener, stop polling, `_player.Release()`.
- Expose `internal ExoPlayer Player => _player;` for the session host.

- [ ] **Step 3: Build the Android project**

Run (with JDK/SDK env used earlier):
`dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -p:JavaSdkDirectory="$JAVA_HOME" -p:AndroidSdkDirectory="$ANDROID_HOME"`
Expected: success.

- [ ] **Step 4: Commit**

```bash
git add Ohrbob.App.Android/Ohrbob.App.Android.csproj Ohrbob.App.Android/Media/ExoPlayerAudioPlayer.cs
git commit -m "feat(android): add an ExoPlayer audio player"
```

---

### Task 3: Media3 session host, forwarding player, and session adapter

**Files:**
- Create: `Ohrbob.App.Android/Media/Media3SessionHost.cs`
- Create: `Ohrbob.App.Android/Media/Media3PlayerBridge.cs`
- Create: `Ohrbob.App.Android/Media/Media3MediaSession.cs`
- Modify: `Ohrbob.App.Android/Application.cs`

**Interfaces:**
- Consumes: `ExoPlayerAudioPlayer`, `MainViewModel.OpenStationForExternalPlaybackAsync`, `ExternalPlaybackRequest`, `IMediaSessionService`.
- Produces:
  ```csharp
  internal sealed class Media3SessionHost
  {
      public static Media3SessionHost EnsureCreated(Context context);
      public ExoPlayerAudioPlayer AudioPlayer { get; }
      public Media3MediaSession Service { get; }
      public MediaLibrarySession Session { get; }
      public void EnsureServiceStarted(Context context);
      public void UpdateNowPlaying(MediaSessionInfo info);
  }

  internal sealed class Media3PlayerBridge : ForwardingPlayer
  {
      public Media3PlayerBridge(ExoPlayer player, Action skipNext, Action skipPrevious, Action<int> seekBy);
  }

  internal sealed class Media3MediaSession : IMediaSessionService
  {
      public Media3MediaSession(Context context, MediaLibrarySession session, Func<MainViewModel?> viewModel);
  }
  ```

- [ ] **Step 1: Implement `Media3PlayerBridge`**

- Subclass `ForwardingPlayer`, wrapping the shared ExoPlayer.
- Override `AvailableCommands` to add `CommandSeekToNext`, `CommandSeekToPrevious`, `CommandSeekBack`, `CommandSeekForward` to the base commands.
- Override `SeekToNext`/`SeekToPrevious` to invoke the skip callbacks.
- Override `SeekBack`/`SeekForward` to invoke `seekBy(-15)` / `seekBy(30)`.
- Override `SeekBackIncrement` = 15_000, `SeekForwardIncrement` = 30_000.

- [ ] **Step 2: Implement `Media3SessionHost`**

- Create one `ExoPlayer` (`new ExoPlayer.Builder(context).Build()`).
- Create `ExoPlayerAudioPlayer`.
- Create `Media3PlayerBridge` with callbacks that dispatch to the shared ViewModel:
  - skip next → `MainViewModel.SkipToNextCommand.Execute(null)`,
  - skip previous → `SkipToPreviousCommand`,
  - seekBy → `PositionSeconds = Math.Max(0, PositionSeconds + delta)`.
- Build a `MediaLibrarySession` with `MediaLibrarySession.Builder(context, bridge, new Media3LibraryCallback(...))` (callback implemented in Task 4; use a placeholder callback in this task).
- Build `Media3MediaSession` adapter.
- `EnsureServiceStarted(context)` calls `ContextCompat.StartForegroundService(context, new Intent(context, typeof(Media3LibraryService)))`.
- `UpdateNowPlaying(info)` updates the current `MediaItem` metadata without changing position/URI:
  - build `MediaMetadata` with title/artist/artwork URI/duration,
  - `ReplaceMediaItem(0, currentItem.BuildUpon().SetMediaMetadata(metadata).Build())` or the equivalent binding call,
  - keep the same URI.
- `Application.OnCreate`: ensure host, set `AudioPlayerHost.Factory` and `MediaSessionHost.Factory`.
- `ExoPlayerAudioPlayer.Play()` calls `Media3SessionHost.EnsureServiceStarted(context)`; pass the context into the player constructor or expose a callback.

- [ ] **Step 3: Implement `Media3MediaSession`**

- Implement `IMediaSessionService`:
  - `Update(MediaSessionInfo)` → `Media3SessionHost.UpdateNowPlaying(info)`.
  - Events `PlayRequested`, `PauseRequested`, `TogglePlayPauseRequested`, `NextRequested`, `PreviousRequested`, `SeekToRequested`, `SeekByRequested`, `PlayFromMediaIdRequested` remain; standard play/pause/seek are handled by ExoPlayer/bridge, and the events are available for any explicit session callbacks.
- Set `MediaSession.Builder.SetSessionActivity(PendingIntent)` to open `MainActivity`.
- The session’s `Player` is `Media3PlayerBridge`, not the raw ExoPlayer.

- [ ] **Step 4: Build**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -p:JavaSdkDirectory="$JAVA_HOME" -p:AndroidSdkDirectory="$ANDROID_HOME"`
Expected: success.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App.Android/Media/Media3SessionHost.cs Ohrbob.App.Android/Media/Media3PlayerBridge.cs Ohrbob.App.Android/Media/Media3MediaSession.cs Ohrbob.App.Android/Application.cs
git commit -m "feat(android): host a Media3 session over ExoPlayer"
```

---

### Task 4: Media3 library service, station mapper, and cold start

**Files:**
- Create: `Ohrbob.App.Android/Media/Media3LibraryService.cs`
- Create: `Ohrbob.App.Android/Media/Media3LibraryMapper.cs`
- Create: `Ohrbob.App.Android/Media/Media3LibraryCallback.cs`
- Modify: `Ohrbob.App.Android/Media/Media3SessionHost.cs` (provide the real callback)

**Interfaces:**
- Consumes: `Media3SessionHost`, `MainViewModel`, `ExternalPlaybackRequest`.
- Produces:
  ```csharp
  internal static class Media3LibraryMapper
  {
      public static MediaItem BuildRoot();
      public static MediaItem BuildSetupRequired();
      public static MediaItem BuildLoading();
      public static MediaItem BuildStation(StationWithFeedsDto station);
  }

  internal sealed class Media3LibraryCallback : MediaLibrarySession.Callback
  {
  }
  ```

- [ ] **Step 1: Implement `Media3LibraryMapper`**

- Root: mediaId `ohrbob_root`, metadata `IsBrowsable = true`, title “Ohrbob”.
- Setup required: mediaId `setup_required`, title “Set up Ohrbob on your phone”, `IsBrowsable = false`, `IsPlayable = false`.
- Loading: mediaId `loading`, title “Loading…”, playable/browsable false.
- Station: mediaId = station id, title = station name, artwork URI = `DisplayCoverUrl`, `IsPlayable = true`, `IsBrowsable = false`.
- Use `MediaMetadata.Builder().SetTitle(...).SetArtworkUri(...).SetIsPlayable(...).SetIsBrowsable(...)`.

- [ ] **Step 2: Implement `Media3LibraryService`**

- Subclass `MediaLibraryService`.
- `OnCreate`: ensure `Media3SessionHost`; create `App.SharedViewModel` and `MediaSessionCoordinator` if Android Auto started before the UI, mirroring the old browser service.
- `OnGetSession`: return `Media3SessionHost.Session`.
- Add `OnTaskRemoved`/default Media3 behavior; do not stop playback explicitly.

- [ ] **Step 3: Implement `Media3LibraryCallback`**

- `OnGetLibraryRoot` → `Futures.ImmediateFuture(LibraryResult.OfItem(Media3LibraryMapper.BuildRoot(), null))`.
- `OnGetChildren`:
  - if `App.SharedViewModel` is null or `Stations` is empty, return a future containing a loading/setup item as appropriate,
  - if a connection error exists, trigger `RetryConnectionAsync` once,
  - otherwise map stations via `BuildStation` and return `LibraryResult.OfItemList`.
- `OnGetItem` → return the matching station or root item.
- `OnSetMediaItems` (or the binding’s playable-item callback):
  - find the media item’s `mediaId`,
  - if it is a station, call `viewModel.OpenStationForExternalPlaybackAsync(mediaId)` on the UI thread,
  - return a `MediaItem` with the resolved `StreamUri` and metadata,
  - if it is already a stream item, return it unchanged.
- `OnAddMediaItems` → same resolution helper.
- `OnCustomCommand` → not used for standard commands; leave default.
- Cold start: after the ViewModel loads stations, call `session.NotifyChildrenChanged("ohrbob_root")`; subscribe to `Stations.CollectionChanged` once.

- [ ] **Step 4: Build**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -p:JavaSdkDirectory="$JAVA_HOME" -p:AndroidSdkDirectory="$ANDROID_HOME"`
Expected: success.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App.Android/Media/Media3LibraryService.cs Ohrbob.App.Android/Media/Media3LibraryMapper.cs Ohrbob.App.Android/Media/Media3LibraryCallback.cs Ohrbob.App.Android/Media/Media3SessionHost.cs
git commit -m "feat(android): serve stations through Media3's library service"
```

---

### Task 5: Manifest, removals, and package cleanup

**Files:**
- Modify: `Ohrbob.App.Android/Properties/AndroidManifest.xml`
- Modify: `Ohrbob.App.Android/Ohrbob.App.Android.csproj`
- Modify: `Ohrbob.App.Android/Application.cs` (if final wiring changed)
- Delete: `Ohrbob.App.Android/Media/AndroidMediaSession.cs`
- Delete: `Ohrbob.App.Android/Media/AutoMediaBrowserService.cs`
- Delete: `Ohrbob.App.Android/Media/MediaPlaybackService.cs`

- [ ] **Step 1: Manifest**

Remove the old service declarations and add:

```xml
<service
    android:name=".Media.Media3LibraryService"
    android:foregroundServiceType="mediaPlayback"
    android:exported="true">
    <intent-filter>
        <action android:name="androidx.media3.session.MediaLibraryService" />
        <action android:name="android.media.browse.MediaBrowserService" />
    </intent-filter>
</service>
```

Add `android.permission.WAKE_LOCK` only if the build/merge or device test shows it is required.

- [ ] **Step 2: Delete old files and package**

- Delete the three old media files.
- Remove `<PackageReference Include="Xamarin.AndroidX.Media" ... />`.
- Search for remaining references to `Android.Support.V4.Media`, `MediaSessionCompat`, `MediaPlaybackService`, `AutoMediaBrowserService` and remove them.

- [ ] **Step 3: Build and run shared tests**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -p:JavaSdkDirectory="$JAVA_HOME" -p:AndroidSdkDirectory="$ANDROID_HOME"`
Expected: success, no deprecation warnings from the media stack.
Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj`
Expected: 337+ pass.

- [ ] **Step 4: Commit**

```bash
git add Ohrbob.App.Android/Properties/AndroidManifest.xml Ohrbob.App.Android/Ohrbob.App.Android.csproj Ohrbob.App.Android/Media Ohrbob.App.Android/Application.cs
git commit -m "feat(android): move the media stack to Media3"
```

---

### Task 6: Device verification and fixes

**Files:** none expected; fix only verified failures.

- [ ] **Step 1: Install a debug build with the installed version code**

Read the installed version first:
`adb shell dumpsys package org.ohrbob.App | grep versionCode`

Build and install (using the same version values; do not bump):

```bash
dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -c Debug \
  -p:EmbedAssembliesIntoApk=true \
  -p:ApplicationVersion=<installed-code> \
  -p:ApplicationDisplayVersion=<installed-name> \
  -p:AndroidSdkDirectory="$ANDROID_HOME" -p:JavaSdkDirectory="$JAVA_HOME"
adb install -r Ohrbob.App.Android/bin/Debug/net10.0-android/org.ohrbob.App-Signed.apk
```

- [ ] **Step 2: Verify the service and session**

```bash
adb shell dumpsys activity services org.ohrbob.App | grep Media3LibraryService
adb shell dumpsys media_session | grep -A3 -i ohrbob
```

Expected: `Media3LibraryService` running and a Media3 session with metadata.

- [ ] **Step 3: Verify playback and notification**

- Launch the app and play a station.
- Confirm the Media3 notification appears with play/pause, seek back/forward, skip previous/next.
- Pause and confirm the notification reflects paused state.
- Use `adb shell dumpsys audio` / `dumpsys power` to confirm no app-attributed `MmapPlayback` remains while paused (ExoPlayer should release its audio track).

- [ ] **Step 4: Verify rebuffer, seek, and station selection**

- Simulate a slow network; confirm the app stays in playing/buffering rather than pausing itself.
- Seek while paused; confirm `PositionSeconds` and the offline snapshot update.
- Tap a station in the app; confirm one `Load`/prepare (no restart).

- [ ] **Step 5: Verify Android Auto**

- Use the connected phone/car or Desktop Head Unit.
- Confirm stations appear, tapping one plays, setup-required appears when unconfigured, and play/pause/seek/skip work from the car and headset buttons.
- Confirm cold start shows “Loading…” then stations.

- [ ] **Step 6: Commit any fixes**

```bash
git add -A
git commit -m "fix(android): address Media3 device verification findings"
```

---

### Task 7: Final verification and review

- [ ] **Step 1: Full shared test suite**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj`
Expected: all pass.

- [ ] **Step 2: Desktop build**

Run: `dotnet build Ohrbob.App.Desktop/Ohrbob.App.Desktop.csproj`
Expected: success.

- [ ] **Step 3: Android build**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj -p:JavaSdkDirectory="$JAVA_HOME" -p:AndroidSdkDirectory="$ANDROID_HOME"`
Expected: success.

- [ ] **Step 4: Whole-branch review**

Run the project’s final review flow (fresh reviewer on the whole diff), fix Critical/Important findings once, and record deferred minors.

- [ ] **Step 5: Commit**

```bash
git add -A
git commit -m "test: verify the Media3 migration"
```

---

## Self-Review

- **Spec coverage:** audio engine (Task 2), session/service/notification (Tasks 3, 5), library/cold start (Task 4), standard commands (Task 3), shared API boundary (Task 1), device verification (Task 6), final checks (Task 7).
- **Type consistency:** `AudioPlayerHost`, `ExternalPlaybackRequest`, `Media3SessionHost`, `Media3PlayerBridge`, `Media3MediaSession`, `Media3LibraryService`, `Media3LibraryMapper`, and `Media3LibraryCallback` are named and typed consistently across consuming tasks.
- **Review Focus:** each line has a test or device check in Tasks 1–6.
