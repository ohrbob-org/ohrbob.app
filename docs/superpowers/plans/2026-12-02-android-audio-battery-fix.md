# Android Audio Battery Fix Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Stop Ohrbob from holding the audio device/wake lock while paused or stalled, cut idle background wakeups, and reconnect when the OS reports the network is back.

**Architecture:** A per-device `PlaybackDeviceLifetime` serializes start/stop/dispose off the UI thread and owns teardown; `SoundFlowAudioPlayer` only starts it on `Play`, stops it on `Pause`/EOF, and aborts a stalled stream. A shared `INetworkMonitor` abstraction gets native implementations per platform; `MainViewModel` stops polling while offline and retries once on the OS network event.

**Tech Stack:** .NET 10, Avalonia 12, SoundFlow 1.4.1, NUnit 4, Android ConnectivityManager, iOS/macOS Network.framework/SystemConfiguration, Windows `NetworkChange`, Linux NetworkManager D-Bus via `Tmds.DBus.Protocol`.

**Spec:** `docs/superpowers/specs/2026-12-02-android-audio-battery-fix-design.md`

## Global Constraints

- .NET 10 / Avalonia; **no new NuGet packages**.
- SoundFlow 1.4.1 semantics: `SoundPlayer.Pause()` does not stop the device.
- Never block the Avalonia UI thread on device stop/dispose or audio teardown.
- Do not bump/choose versions, create tags, or install a build (`agents.md`).
- Keep `IAudioPlayer`, media-session, Android Auto, offline playback, and deep-link behavior intact.
- Work in the current checkout (user declined an isolated worktree).
- Every task ends with `dotnet test` green for its new tests; final task runs the full suite.
- Platform glue in Android/iOS/Desktop is compile/manual-verified; shared transition logic is unit-tested.

## Review Focus

- **Pause while the stream is stalled** — UI must stay responsive and the device/wake lock must go away. Covered by `HttpBufferingStreamTests` and the `SoundFlowAudioPlayer` lifetime tests (Tasks 6–7).
- **Rapid pause → play around a station switch** — the final desired state must win and the new device must not be stopped by a stale request. Covered by `PlaybackDeviceLifetimeTests` last-wins/release tests (Task 5) and `Load()` awaiting teardown (Task 7).
- **Offline → online transition** — exactly one reconnect attempt per transition, no polling storm, no duplicate watchers. Covered by `MainViewModel` network tests (Task 10).
- **Episode ends with no next episode** — the device stops and the final resume position is saved. Covered by `SoundFlowAudioPlayer` ended tests and snapshot tests (Tasks 7–8).
- **Platform where the preferred network API is unavailable** — the managed fallback must not throw and `IsOnline` must stay meaningful. Covered by `ManagedNetworkMonitor` tests (Task 1) and compile/manual checks (Tasks 2–4).

---

### Task 0: Commit the approved design and plan

**Files:**
- Add: `docs/superpowers/specs/2026-12-02-android-audio-battery-fix-design.md`
- Add: `docs/superpowers/plans/2026-12-02-android-audio-battery-fix.md`

- [ ] **Step 1: Commit the documents**

```bash
git add docs/superpowers/specs/2026-12-02-android-audio-battery-fix-design.md docs/superpowers/plans/2026-12-02-android-audio-battery-fix.md
git commit -m "docs: plan the Android audio battery fix"
```

---

### Task 1: Network monitor contract, shared transition logic, managed fallback

**Files:**
- Create: `Ohrbob.App/Services/INetworkMonitor.cs`
- Create: `Ohrbob.App/Services/NetworkMonitorBase.cs`
- Create: `Ohrbob.App/Services/ManagedNetworkMonitor.cs`
- Test: `Ohrbob.App.Tests/Services/NetworkMonitorTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public interface INetworkMonitor
  {
      bool IsOnline { get; }
      event EventHandler? NetworkBecameAvailable;
      void StartWatching();
      void StopWatching();
  }

  public static class NetworkMonitorProvider
  {
      public static INetworkMonitor? Current { get; set; }
  }

  public abstract class NetworkMonitorBase : INetworkMonitor
  {
      protected NetworkMonitorBase(bool initialOnline);
      protected void Update(bool online);
      protected abstract void OnStartWatching();
      protected abstract void OnStopWatching();
  }

  public sealed class ManagedNetworkMonitor : NetworkMonitorBase
  {
      public ManagedNetworkMonitor();
  }
  ```

- [ ] **Step 1: Write the failing tests**

```csharp
[Test] public void Update_OfflineToOnline_RaisesOnce()
{
    var monitor = new TestMonitor(initialOnline: false);
    int raised = 0;
    monitor.NetworkBecameAvailable += (_, _) => raised++;
    monitor.StartWatching();
    monitor.SetOnline(true);
    monitor.SetOnline(true);
    Assert.That(raised, Is.EqualTo(1));
}

[Test] public void Update_OnlineToOnline_DoesNotRaise() { /* raise 0 */ }

[Test] public void StopWatching_DoesNotRaise()
{
    var monitor = new TestMonitor(false);
    int raised = 0;
    monitor.NetworkBecameAvailable += (_, _) => raised++;
    monitor.StartWatching();
    monitor.StopWatching();
    monitor.SetOnline(true);
    Assert.That(raised, Is.Zero);
}

[Test] public void StartWatching_Twice_CallsNativeStartOnce()
{
    var monitor = new TestMonitor(false);
    monitor.StartWatching();
    monitor.StartWatching();
    Assert.That(monitor.StartCalls, Is.EqualTo(1));
}

[Test] public void ManagedMonitor_DoesNotThrow_WhenStartedAndStopped()
{
    var monitor = new ManagedNetworkMonitor();
    Assert.DoesNotThrow(() => { monitor.StartWatching(); monitor.StopWatching(); });
}
```

`TestMonitor` is a private test subclass exposing `SetOnline`, `StartCalls`, `StopCalls`.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~NetworkMonitorTests"`
Expected: FAIL (types missing).

- [ ] **Step 3: Implement the interface, base, and managed monitor**

`NetworkMonitorBase` must:
- Track `_online`, `_watching`, `_hasState` under a lock.
- Raise `NetworkBecameAvailable` only when `_watching`, `_hasState`, previous offline, new online.
- Make `StartWatching`/`StopWatching` idempotent and call the abstract hooks once.
- `Update` on the first call only records state.

`ManagedNetworkMonitor`:
- Constructor uses `NetworkInterface.GetIsNetworkAvailable()`.
- `OnStartWatching` subscribes `NetworkChange.NetworkAvailabilityChanged` and `NetworkChange.NetworkAddressChanged`, then refreshes.
- `OnStopWatching` unsubscribes both.
- Wrap `NetworkChange` subscription in `try/catch` for platforms where it is unsupported.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~NetworkMonitorTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/INetworkMonitor.cs Ohrbob.App/Services/NetworkMonitorBase.cs Ohrbob.App/Services/ManagedNetworkMonitor.cs Ohrbob.App.Tests/Services/NetworkMonitorTests.cs
git commit -m "feat(network): add cross-platform network monitor contract"
```

---

### Task 2: Android native network monitor

**Files:**
- Create: `Ohrbob.App.Android/Services/AndroidNetworkMonitor.cs`
- Modify: `Ohrbob.App.Android/Application.cs`
- Modify: `Ohrbob.App.Android/Properties/AndroidManifest.xml`

**Interfaces:**
- Consumes: `NetworkMonitorBase`, `NetworkMonitorProvider`.
- Produces: `public sealed class AndroidNetworkMonitor : NetworkMonitorBase` with `AndroidNetworkMonitor(Context context)`.

- [ ] **Step 1: Implement `AndroidNetworkMonitor`**

Use `ConnectivityManager.RegisterDefaultNetworkCallback` with a `NetworkCallback` subclass:
- `OnAvailable` and `OnCapabilitiesChanged` → `Update(HasValidatedInternet())`.
- `OnLost` → `Update(HasValidatedInternet())` (other networks may remain).
- `OnStartWatching` registers once; `OnStopWatching` unregisters.
- `HasValidatedInternet()` checks `ActiveNetwork` + `GetNetworkCapabilities` for `NetCapability.Internet` and `NetCapability.Validated`.
- Constructor calls `base(HasValidatedInternet())` after storing the manager.
- Catch `SecurityException`/`ArgumentException` and fall back to `false`.

- [ ] **Step 2: Register it in `Application.OnCreate`**

Before `base.OnCreate()`:

```csharp
NetworkMonitorProvider.Current = new Services.AndroidNetworkMonitor(this);
```

- [ ] **Step 3: Add the permission**

In `Ohrbob.App.Android/Properties/AndroidManifest.xml` add:

```xml
<uses-permission android:name="android.permission.ACCESS_NETWORK_STATE" />
```

- [ ] **Step 4: Build the Android project**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj`
Expected: build succeeds. (No unit test; transition logic is covered by Task 1 and device verification is manual.)

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App.Android/Services/AndroidNetworkMonitor.cs Ohrbob.App.Android/Application.cs Ohrbob.App.Android/Properties/AndroidManifest.xml
git commit -m "feat(android): report network availability through ConnectivityManager"
```

---

### Task 3: iOS native network monitor

**Files:**
- Create: `Ohrbob.App.iOS/AppleNetworkMonitor.cs`
- Modify: `Ohrbob.App.iOS/AppDelegate.cs`

**Interfaces:**
- Consumes: `NetworkMonitorBase`, `NetworkMonitorProvider`.
- Produces: `public sealed class AppleNetworkMonitor : NetworkMonitorBase`.

- [ ] **Step 1: Implement `AppleNetworkMonitor` with `NWPathMonitor`**

- Create `Network.NWPathMonitor` in the constructor and `base(false)`.
- `OnStartWatching`: `monitor.SetUpdatedHandler(path => Update(path.Status == NWPathStatus.Satisfied)); monitor.Start(DispatchQueue.DefaultGlobalQueue);`
- `OnStopWatching`: `monitor.Cancel();`
- Guard against double start/cancel.
- If the binding exposes `UpdatedHandler` instead of `SetUpdatedHandler`, use that; the behavior is identical.

- [ ] **Step 2: Register it in `AppDelegate` constructor**

Before the existing `QrScannerProvider.Current` line:

```csharp
NetworkMonitorProvider.Current = new AppleNetworkMonitor();
```

- [ ] **Step 3: Build on macOS (or mark manual in CI)**

Run: `dotnet build Ohrbob.App.iOS/Ohrbob.App.iOS.csproj`
Expected: build succeeds on macOS. On Linux this project is not buildable; record that in the task completion note.

- [ ] **Step 4: Commit**

```bash
git add Ohrbob.App.iOS/AppleNetworkMonitor.cs Ohrbob.App.iOS/AppDelegate.cs
git commit -m "feat(ios): watch network changes with NWPathMonitor"
```

---

### Task 4: Desktop network monitors (macOS, Linux, Windows/fallback)

**Files:**
- Create: `Ohrbob.App.Desktop/MacNetworkMonitor.cs`
- Create: `Ohrbob.App.Desktop/LinuxNetworkMonitor.cs`
- Modify: `Ohrbob.App.Desktop/Program.cs`

**Interfaces:**
- Consumes: `NetworkMonitorBase`, `ManagedNetworkMonitor`, `NetworkMonitorProvider`.
- Produces:
  - `public sealed class MacNetworkMonitor : NetworkMonitorBase`
  - `public sealed class LinuxNetworkMonitor : NetworkMonitorBase`

- [ ] **Step 1: Implement `MacNetworkMonitor`**

Use SystemConfiguration P/Invoke:
- `SCNetworkReachabilityCreateWithName(IntPtr.Zero, "captive.apple.com")` (or an address-based target).
- `SCNetworkReachabilitySetCallback`, `SCNetworkReachabilityScheduleWithRunLoop` on the main CFRunLoop, and `SCNetworkReachabilityGetFlags`.
- Online = `Reachable` set and `ConnectionRequired` clear.
- `OnStartWatching` schedules; `OnStopWatching` unschedules and releases.
- If any native call fails, log a warning and start a `ManagedNetworkMonitor` fallback instead (delegate to it).
- Keep native handles in `IntPtr` fields; use `[DllImport("SystemConfiguration")]` / `[DllImport("/System/Library/Frameworks/SystemConfiguration.framework/SystemConfiguration")]`.

- [ ] **Step 2: Implement `LinuxNetworkMonitor`**

Use `Tmds.DBus.Protocol`:
- Connect to `DBusAddress.System`; if empty, delegate to `ManagedNetworkMonitor`.
- `AddMatchAsync` for `org.freedesktop.NetworkManager` signal `StateChanged` (path `/org/freedesktop/NetworkManager`, interface `org.freedesktop.NetworkManager`).
- Read the `State` property initially and on each signal; online = `State == 70` (NM_STATE_CONNECTED_GLOBAL).
- On any D-Bus error, log a warning, dispose the connection, and delegate to `ManagedNetworkMonitor`.
- `OnStartWatching` starts the watcher asynchronously; `OnStopWatching` disposes/cancels it.

- [ ] **Step 3: Select the monitor in `Program.Main`**

Before Avalonia initializes:

```csharp
NetworkMonitorProvider.Current =
    OperatingSystem.IsMacOS() ? new MacNetworkMonitor()
    : OperatingSystem.IsLinux() ? new LinuxNetworkMonitor()
    : new ManagedNetworkMonitor();
```

- [ ] **Step 4: Build the desktop project**

Run: `dotnet build Ohrbob.App.Desktop/Ohrbob.App.Desktop.csproj`
Expected: build succeeds on Linux (macOS P/Invoke compiles; runtime is manual).

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App.Desktop/MacNetworkMonitor.cs Ohrbob.App.Desktop/LinuxNetworkMonitor.cs Ohrbob.App.Desktop/Program.cs
git commit -m "feat(desktop): watch native network changes on macOS and Linux"
```

---

### Task 5: Playback device seam and serialized lifetime

**Files:**
- Create: `Ohrbob.App/Services/IPlaybackDevice.cs`
- Create: `Ohrbob.App/Services/PlaybackDeviceLifetime.cs`
- Test: `Ohrbob.App.Tests/Services/PlaybackDeviceLifetimeTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  internal interface IPlaybackDevice
  {
      bool IsRunning { get; }
      void Start();
      void Stop();
      void Dispose();
  }

  internal sealed class AudioPlaybackDeviceAdapter : IPlaybackDevice
  {
      public AudioPlaybackDeviceAdapter(SoundFlow.Abstracts.Devices.AudioPlaybackDevice device);
  }

  internal interface IPlaybackDeviceLifetime
  {
      void RequestStart();
      void RequestStop();
      Task ReleaseAsync(Action cleanupAfterDeviceStop);
      void Dispose();
  }

  internal sealed class PlaybackDeviceLifetime : IPlaybackDeviceLifetime
  {
      internal PlaybackDeviceLifetime(IPlaybackDevice device);
      internal Task RequestStartAsync();
      internal Task RequestStopAsync();
      internal Task PendingRelease { get; }
  }
  ```

- [ ] **Step 1: Write the failing tests**

Use a `FakePlaybackDevice` with `StartCount`, `StopCount`, `DisposeCount`, `IsRunning` and a `Fake` cleanup counter.

```csharp
[Test] public async Task RequestStart_StartsDevice() { await lifetime.RequestStartAsync(); Assert.That(fake.StartCount, Is.EqualTo(1)); }
[Test] public async Task RequestStop_StopsRunningDevice() { await lifetime.RequestStartAsync(); await lifetime.RequestStopAsync(); Assert.That(fake.StopCount, Is.EqualTo(1)); }
[Test] public async Task LastRequestWins() { var a = lifetime.RequestStartAsync(); var b = lifetime.RequestStopAsync(); await Task.WhenAll(a, b); Assert.That(fake.IsRunning, Is.False); }
[Test] public async Task Start_WhenAlreadyRunning_DoesNotStartTwice() { /* counts stay 1 */ }
[Test] public async Task Release_StopsDisposesThenRunsCleanup() { /* order: stop, dispose, cleanup */ }
[Test] public async Task Release_IsIdempotent() { /* one dispose, one cleanup */ }
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~PlaybackDeviceLifetimeTests"`
Expected: FAIL (types missing).

- [ ] **Step 3: Implement the lifetime**

- One worker task + `SemaphoreSlim` signal; store the latest `_desiredRunning`.
- `RequestStart`/`RequestStop` are void wrappers around the async methods.
- Worker applies the latest desired state; skip if `_released`.
- Keep a list of waiters; complete all waiters after each apply so tests can await.
- `ReleaseAsync(cleanup)`: mark released, signal, then worker does `if (IsRunning) Stop(); Dispose(); cleanup();` and completes `PendingRelease`.
- `Dispose()` calls `ReleaseAsync(() => { }).GetAwaiter().GetResult()` only when not already on the worker (or make it fire-and-forget; keep idempotent).
- Catch and swallow `ObjectDisposedException` from the device.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~PlaybackDeviceLifetimeTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/IPlaybackDevice.cs Ohrbob.App/Services/PlaybackDeviceLifetime.cs Ohrbob.App.Tests/Services/PlaybackDeviceLifetimeTests.cs
git commit -m "feat(audio): serialize playback device start and stop"
```

---

### Task 6: `HttpBufferingStream` stall timeout and abort

**Files:**
- Modify: `Ohrbob.App/Services/HttpBufferingStream.cs`
- Test: `Ohrbob.App.Tests/Services/HttpBufferingStreamTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  public HttpBufferingStream(
      string tempFile,
      long contentLength,
      Action<bool>? onBufferingChanged = null,
      TimeSpan? stallTimeout = null,
      Action? onStalled = null);
  public void Abort();
  ```
- `stallTimeout` defaults to 30 s.

- [ ] **Step 1: Write the failing tests**

```csharp
[Test] public void Read_ReturnsAvailableBytes()
[Test] public void Read_WhenStalled_ReturnsZeroAndInvokesCallbackOnce()
[Test] public void Read_WhenDownloadCompletes_ReturnsZeroWithoutStall()
[Test] public void Read_WhenDataArrivesBeforeTimeout_DoesNotStall()
[Test] public void Abort_UnblocksRead()
```

Write the temp file bytes, set a 100 ms timeout for tests, call `Read` on a `Task.Run` thread, and assert elapsed/callback counts.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~HttpBufferingStreamTests"`
Expected: FAIL (constructor/method missing).

- [ ] **Step 3: Implement stall/abort**

- Add `volatile bool _aborted` and `long _lastProgressTicks = Environment.TickCount64`.
- In `Read`, check `_aborted` first; return 0.
- Update `_lastProgressTicks` whenever bytes are read or the file length grows.
- If `!_isDownloadComplete` and `Environment.TickCount64 - _lastProgressTicks >= stallTimeoutMs`, invoke `_onStalled` once and return 0.
- Keep the 50 ms sleep; `Abort` must make the loop exit within one iteration.
- `Seek` should return 0/current position when aborted rather than block.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~HttpBufferingStreamTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/HttpBufferingStream.cs Ohrbob.App.Tests/Services/HttpBufferingStreamTests.cs
git commit -m "feat(audio): abort stalled streams and bound buffer waits"
```

---

### Task 7: `SoundFlowAudioPlayer` device lifecycle and stall safety net

**Files:**
- Modify: `Ohrbob.App/Services/SoundFlowAudioPlayer.cs`
- Test: `Ohrbob.App.Tests/Services/SoundFlowAudioPlayerLifecycleTests.cs`

**Interfaces:**
- Consumes: `PlaybackDeviceLifetime`, `IPlaybackDeviceLifetime`, `HttpBufferingStream.Abort`.
- Produces: no public API change; add `internal Task? PendingTeardown` for tests.

- [ ] **Step 1: Add failing lifecycle tests**

Using reflection like the existing test, inject a `FakePlaybackDeviceLifetime` into `_deviceLifetime` and set `_isPlaying = true`:

```csharp
[Test] public void Pause_WhenPlaying_RequestsDeviceStop()
[Test] public void OnPlaybackEnded_RequestsDeviceStop()
[Test] public void Stop_AbortsBufferAndReleasesLifetime()
```

For the end test, invoke the private `OnPlaybackEnded` via reflection (or make it `internal` with `InternalsVisibleTo`; reflection matches the existing style).

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~SoundFlowAudioPlayerLifecycleTests"`
Expected: FAIL (no device-lifetime seam; Pause does not stop).

- [ ] **Step 3: Implement the wiring**

- Replace `_device` ownership with `IPlaybackDeviceLifetime? _deviceLifetime`; keep `_device` only while initializing/cleanup.
- `InitializePlaybackAsync`: remove `device.Start()`; after adoption create `new PlaybackDeviceLifetime(new AudioPlaybackDeviceAdapter(device))` and assign `_deviceLifetime`.
- `Play()`: after `_player.Play()`, call `_deviceLifetime?.RequestStart()`.
- `Pause()`: change guard to `if (!_isPlaying) return;`, set false, `_player?.Pause()`, then `_deviceLifetime?.RequestStop()`, raise the event.
- `OnPlaybackEnded`: set false, `_deviceLifetime?.RequestStop()`, raise both events (no synchronous Stop).
- `Stop()`: call `bufferStream?.Abort()` before detaching; if `disposeLifecycle`, detach the lifetime and call `ReleaseAsync(cleanup)` where cleanup disposes player/provider/streams and deletes the temp file; store the task in `_pendingTeardown`. Remove direct `device.Dispose()` from this path.
- `Load()`: after `Stop()`, capture and `await` `_pendingTeardown` before creating a new device.
- `Cleanup()` (unadopted initialization) keeps direct device dispose.
- In `Load`, pass `stallTimeout: TimeSpan.FromSeconds(30)` and `onStalled: () => HandleStalledStream(version, cts)` to `HttpBufferingStream`.
- `HandleStalledStream`: cancel the CTS, set `_isPlaying=false`, request device stop, raise state/ended once. Do not tear down from the audio thread.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~SoundFlowAudioPlayerLifecycleTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/SoundFlowAudioPlayer.cs Ohrbob.App.Tests/Services/SoundFlowAudioPlayerLifecycleTests.cs
git commit -m "fix(audio): release the playback device when paused or ended"
```

---

### Task 8: Snapshot deduplication and playback-only sync timer

**Files:**
- Modify: `Ohrbob.App/Services/OfflineStateService.cs` (`Save` becomes `virtual`)
- Modify: `Ohrbob.App/ViewModels/MainViewModel.cs`
- Test: `Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  internal void SaveOfflineSnapshotIfChanged();
  internal string BuildOfflineSnapshotSignature();
  internal bool IsSyncTimerEnabled { get; }
  ```
- Uses `OfflineStateService.Save` virtual for a counting test double.

- [ ] **Step 1: Write the failing tests**

```csharp
[Test] public void SaveOfflineSnapshotIfChanged_WhenNothingChanged_DoesNotWriteAgain()
[Test] public void SaveOfflineSnapshotIfChanged_WhenPositionChanges_Writes()
[Test] public void SyncTimer_StopsWhenPaused_StartsWhenPlaying()
```

Use a `CountingOfflineStateService : OfflineStateService` overriding `Save`; create the VM with a successful playlist handler, call `SaveOfflineSnapshotIfChanged()` twice, assert `SaveCount == 1`; change `PositionSeconds` and assert `2`.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: FAIL (members missing).

- [ ] **Step 3: Implement snapshot signature and timer changes**

- Make `OfflineStateService.Save` `public virtual`.
- Add `_lastSavedSnapshotSignature` and `SaveOfflineSnapshotIfChanged()`; if the signature matches, return without rebuilding the snapshot or writing.
- `BuildOfflineSnapshotSignature()` includes: active station id, profile name/color, station list fields, host-pace/aging, current episode, position, and every persisted playlist field (id/title/description/artist/cover/stream URI/published date/current/completed). Use a `StringBuilder`.
- At the end of a successful `SaveOfflineSnapshot()`, set `_lastSavedSnapshotSignature = BuildOfflineSnapshotSignature();`.
- `_syncTimer.Tick` calls `SaveOfflineSnapshotIfChanged()` instead of `SaveOfflineSnapshot()`.
- In `OnIsPlayingChanged`, update the timer before the `_isUpdatingStateFromPlayer` early return: start when playing (and connected), stop when not; on the false transition call `SaveOfflineSnapshotIfChanged()` and `_ = SyncProgressAsync(allowPaused: true)`.
- Remove the unconditional `_syncTimer?.Start()` from `ConnectAsync` and `InitializeAppAsync`; start it only when `IsPlaying`.
- Add `internal bool IsSyncTimerEnabled => _syncTimer?.IsEnabled == true;`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/Services/OfflineStateService.cs Ohrbob.App/ViewModels/MainViewModel.cs Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs
git commit -m "perf: skip unchanged snapshots and idle progress timers"
```

---

### Task 9: Status-poll backoff

**Files:**
- Modify: `Ohrbob.App/ViewModels/MainViewModel.cs`
- Test: `Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs`

**Interfaces:**
- Produces:
  ```csharp
  internal TimeSpan StatusInterval { get; }
  internal int StatusPollFailures { get; }
  ```

- [ ] **Step 1: Write the failing tests**

```csharp
[Test] public async Task PollStatusAsync_OnFailure_BacksOff()
{
    // 15 s base while playing → first failure → 30 s.
}

[Test] public async Task PollStatusAsync_OnSuccess_ResetsToBase()
[Test] public void StatusInterval_WhenPaused_IsSixtySeconds()
```

Use a `SwitchableHttpHandler` that can return success or throw.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: FAIL.

- [ ] **Step 3: Implement backoff**

- Add `_statusPollFailures`; `PollStatusAsync` captures the `Exception?` from `RefreshStatusAsync(periodic: true)`.
- On success reset to 0; on failure increment (cap 4).
- `ApplyStatusInterval()`: base = `IsPlaying ? 15s : 60s`; interval = `min(300s, base * 2^min(failures, 4))`; assign `_statusTimer.Interval`.
- Call `ApplyStatusInterval()` after every poll and from the `IsPlaying` transition.
- Do not change the 15 s healthy/playing behavior.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/ViewModels/MainViewModel.cs Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs
git commit -m "perf: back off status polling after failures"
```

---

### Task 10: Network-change subscription in `MainViewModel`

**Files:**
- Modify: `Ohrbob.App/ViewModels/MainViewModel.cs`
- Test: `Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs`
- Test helper: `Ohrbob.App.Tests/Services/FakeNetworkMonitor.cs`

**Interfaces:**
- Consumes: `INetworkMonitor`, `NetworkMonitorProvider`.
- Produces:
  ```csharp
  // Constructor gains an optional final parameter:
  INetworkMonitor? networkMonitor = null
  internal bool IsWatchingNetwork { get; }
  ```

- [ ] **Step 1: Write the failing tests**

`FakeNetworkMonitor` exposes `IsOnline`, `StartWatchingCalls`, `StopWatchingCalls`, and `RaiseAvailable()`.

```csharp
[Test] public async Task OfflineFailure_StopsPollingAndWatchesNetwork()
[Test] public async Task NetworkBecameAvailable_RetriesOnceAndStopsWatching()
[Test] public async Task ServerFailureWhileOnline_DoesNotWatchNetwork()
[Test] public void Disconnect_StopsWatching()
```

Use a handler that fails while offline and succeeds after `IsOnline = true`; a `TaskCompletionSource` in the handler signals the retry request.

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: FAIL.

- [ ] **Step 3: Implement the subscription**

- Constructor: `_networkMonitor = networkMonitor ?? NetworkMonitorProvider.Current ?? new ManagedNetworkMonitor();`
- `InitializeAppAsync` on failure: if `!_networkMonitor.IsOnline`, stop `_statusTimer`, call `WatchForNetwork()`; on success call `StopWatchingForNetwork()` and reset failures.
- `WatchForNetwork`/`StopWatchingForNetwork` add/remove the event handler once and call `StartWatching`/`StopWatching`.
- `OnNetworkBecameAvailable`: marshal with `_dispatch`, stop watching, then `_ = RetryConnectionAsync()`.
- `PollStatusAsync`: if `!_networkMonitor.IsOnline`, stop the timer, `WatchForNetwork()`, return.
- `Disconnect`: `StopWatchingForNetwork()`.
- Expose `internal bool IsWatchingNetwork`.
- Do not watch when the network is online and only the server is failing; keep the backoff polling.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj --filter "FullyQualifiedName~MainViewModelBatteryTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add Ohrbob.App/ViewModels/MainViewModel.cs Ohrbob.App.Tests/ViewModels/MainViewModelBatteryTests.cs Ohrbob.App.Tests/Services/FakeNetworkMonitor.cs
git commit -m "feat(network): retry once when the OS reports the network is back"
```

---

### Task 11: Full verification and device checklist

**Files:**
- No code changes expected.

- [ ] **Step 1: Run the full test suite**

Run: `dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj`
Expected: all tests pass.

- [ ] **Step 2: Build the desktop app**

Run: `dotnet build Ohrbob.App.Desktop/Ohrbob.App.Desktop.csproj`
Expected: success.

- [ ] **Step 3: Build the Android app**

Run: `dotnet build Ohrbob.App.Android/Ohrbob.App.Android.csproj`
Expected: success.

- [ ] **Step 4: Record platform verification status**

- iOS: build on macOS (`dotnet build Ohrbob.App.iOS/Ohrbob.App.iOS.csproj`), then toggle Wi-Fi/airplane mode.
- macOS: toggle Wi-Fi and confirm one reconnect.
- Windows: disable/enable the active adapter and confirm one reconnect.
- Linux: disconnect/reconnect the default route and confirm one reconnect.
- Android Auto device: ask the human which build/version to use; do not install it. After they install it, pause playback and verify `dumpsys audio` has no `state:started` player for the app and `dumpsys power` has no app-attributed `MmapPlayback`.

- [ ] **Step 5: Commit any final fixes**

```bash
git add -A
git commit -m "test: verify audio battery fix"
```

---

## Self-Review

- **Spec coverage:** audio lifecycle (Tasks 5–7), stalled network (Task 6–7), snapshot/timers (Task 8), status backoff (Task 9), network monitor + all platforms (Tasks 1–4, 10), verification (Task 11).
- **Type consistency:** `INetworkMonitor`, `NetworkMonitorBase`, `IPlaybackDevice`, `IPlaybackDeviceLifetime`, `HttpBufferingStream` signatures are named identically in every task that consumes them.
- **Review Focus:** each line has a test in its owning task (Tasks 5–8, 10) or a compile/manual check (Tasks 2–4).
