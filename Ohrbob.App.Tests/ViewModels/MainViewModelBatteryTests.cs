using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Models;
using Ohrbob.App.Services;
using Ohrbob.App.Tests.Services;
using Ohrbob.App.ViewModels;

namespace Ohrbob.App.Tests.ViewModels;

[TestFixture]
public class MainViewModelBatteryTests
{
    private string _tempConfigPath = null!;
    private string _tempOfflinePath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempConfigPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".json");
        _tempOfflinePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "offline.json");
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var path in new[] { _tempConfigPath, _tempOfflinePath })
        {
            if (!File.Exists(path)) continue;
            try { File.Delete(path); } catch { }
        }
    }

    [Test]
    public void SaveOfflineSnapshotIfChanged_WhenNothingChanged_DoesNotWriteAgain()
    {
        var store = new CountingOfflineStateService(_tempOfflinePath);
        var vm = CreateVm(store);

        vm.SaveOfflineSnapshotIfChanged();
        vm.SaveOfflineSnapshotIfChanged();

        Assert.That(store.SaveCount, Is.EqualTo(1));
    }

    [Test]
    public void SaveOfflineSnapshotIfChanged_WhenPositionChanges_Writes()
    {
        var store = new CountingOfflineStateService(_tempOfflinePath);
        var vm = CreateVm(store);

        vm.SaveOfflineSnapshotIfChanged();
        vm.PositionSeconds = 42;
        vm.SaveOfflineSnapshotIfChanged();

        Assert.That(store.SaveCount, Is.EqualTo(2));
    }

    [Test]
    public void SyncTimer_StopsWhenPaused_StartsWhenPlaying()
    {
        var vm = CreateVm(new CountingOfflineStateService(_tempOfflinePath));

        vm.IsPlaying = true;
        Assert.That(vm.IsSyncTimerEnabled, Is.True);

        vm.IsPlaying = false;
        Assert.That(vm.IsSyncTimerEnabled, Is.False);
    }

    [Test]
    public async Task PollStatusAsync_OnFailure_BacksOff()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var vm = CreatePollingVm(handler);
        vm.IsPlaying = true;

        await vm.PollStatusAsync();

        Assert.That(vm.StatusPollFailures, Is.EqualTo(1));
        Assert.That(vm.StatusInterval, Is.EqualTo(TimeSpan.FromSeconds(30)));
    }

    [Test]
    public async Task PollStatusAsync_OnSuccess_ResetsToBase()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var vm = CreatePollingVm(handler);
        vm.IsPlaying = true;

        await vm.PollStatusAsync();
        handler.Fail = false;
        await vm.PollStatusAsync();

        Assert.That(vm.StatusPollFailures, Is.Zero);
        Assert.That(vm.StatusInterval, Is.EqualTo(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public void StatusInterval_WhenPaused_IsSixtySeconds()
    {
        var vm = CreatePollingVm(new SwitchableHttpHandler());

        Assert.That(vm.StatusInterval, Is.EqualTo(TimeSpan.FromSeconds(60)));

        vm.IsPlaying = true;
        Assert.That(vm.StatusInterval, Is.EqualTo(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task OfflineFailure_StopsPollingAndWatchesNetwork()
    {
        var monitor = new FakeNetworkMonitor { IsOnline = false };
        var vm = CreateNetworkVm(new FailingAllHandler(), monitor);

        await vm.RetryConnectionAsync();

        Assert.That(monitor.StartWatchingCalls, Is.EqualTo(1));
        Assert.That(vm.IsWatchingNetwork, Is.True);
        Assert.That(vm.IsStatusTimerEnabled, Is.False);
    }

    [Test]
    public async Task NetworkBecameAvailable_RetriesOnceAndStopsWatching()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = false };
        var vm = CreateNetworkVm(handler, monitor);

        await vm.RetryConnectionAsync();
        Assert.That(vm.IsWatchingNetwork, Is.True);

        handler.Fail = false;
        monitor.IsOnline = true;
        monitor.RaiseAvailable();

        await handler.SuccessSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await WaitUntilAsync(() => !vm.IsWatchingNetwork, TimeSpan.FromSeconds(2));

        Assert.That(vm.IsWatchingNetwork, Is.False);
        Assert.That(monitor.StopWatchingCalls, Is.GreaterThanOrEqualTo(1));
    }

    [Test]
    public async Task ServerFailureWhileOnline_DoesNotWatchNetwork()
    {
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(new FailingAllHandler(), monitor);

        await vm.RetryConnectionAsync();

        Assert.That(monitor.StartWatchingCalls, Is.Zero);
        Assert.That(vm.IsWatchingNetwork, Is.False);
    }

    [Test]
    public async Task Disconnect_StopsWatching()
    {
        var monitor = new FakeNetworkMonitor { IsOnline = false };
        var vm = CreateNetworkVm(new FailingAllHandler(), monitor);
        await vm.RetryConnectionAsync();

        vm.DisconnectCommand.Execute(null);

        Assert.That(vm.IsWatchingNetwork, Is.False);
        Assert.That(monitor.StopWatchingCalls, Is.EqualTo(1));
    }

    [Test]
    public void FreshlyConstructedPausedViewModel_DoesNotRunSyncTimer()
    {
        var config = new ConfigService(_tempConfigPath);
        config.Save("https://example.com", "token");
        var vm = new MainViewModel(config, new OhrbobClient(config, new SwitchableHttpHandler()),
            null, new TestAudioPlayer(), a => a());

        Assert.That(vm.IsSyncTimerEnabled, Is.False);
    }

    [Test]
    public async Task FailedOnlineReconnect_SchedulesAutomaticRetry()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);

        await vm.RetryConnectionAsync();

        Assert.That(vm.IsReconnectTimerEnabled, Is.True);
        Assert.That(vm.ReconnectInterval, Is.EqualTo(TimeSpan.FromSeconds(15)));
    }

    [Test]
    public async Task FailedAutomaticRetry_BacksOff()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);

        await vm.RetryConnectionAsync();
        await vm.TryReconnectNowAsync();

        Assert.That(vm.ReconnectInterval, Is.EqualTo(TimeSpan.FromSeconds(30)));
    }

    [Test]
    public async Task SuccessfulAutomaticRetry_StopsTimerAndClearsError()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);
        await vm.RetryConnectionAsync();

        handler.Fail = false;
        await vm.TryReconnectNowAsync();

        Assert.That(vm.IsReconnectTimerEnabled, Is.False);
        Assert.That(vm.HasConnectionError, Is.False);
    }

    [Test]
    public async Task Navigation_WhenOfflineAndOnline_TriggersRetry()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);
        await vm.RetryConnectionAsync();

        handler.Fail = false;
        vm.ShowStationsCommand.Execute(null);

        await handler.SuccessSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(vm.IsReconnectTimerEnabled, Is.False);
    }

    [Test]
    public async Task PlayPause_WhenOfflineAndOnline_TriggersRetry()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);
        await vm.RetryConnectionAsync();

        handler.Fail = false;
        vm.TogglePlayCommand.Execute(null);

        await handler.SuccessSignal.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.That(vm.IsReconnectTimerEnabled, Is.False);
    }

    [Test]
    public async Task Disconnect_StopsReconnectTimer()
    {
        var handler = new SwitchableHttpHandler { Fail = true };
        var monitor = new FakeNetworkMonitor { IsOnline = true };
        var vm = CreateNetworkVm(handler, monitor);
        await vm.RetryConnectionAsync();

        vm.DisconnectCommand.Execute(null);

        Assert.That(vm.IsReconnectTimerEnabled, Is.False);
    }

    [Test]
    public async Task Playing_WhenPlayerUrlWasCleared_Reloads()
    {
        var player = new TestAudioPlayer();
        var config = new ConfigService(_tempConfigPath);
        var vm = new MainViewModel(config, null, null, player, a => a());
        vm.CurrentEpisodeStreamUri = "https://audio/ep1";
        await WaitUntilAsync(() => player.LoadCount == 1, TimeSpan.FromSeconds(2));

        player.ClearCurrentUrl();
        vm.IsPlaying = true;
        await WaitUntilAsync(() => player.LoadCount == 2, TimeSpan.FromSeconds(2));

        Assert.That(player.LoadCount, Is.EqualTo(2));
    }

    [Test]
    public void Pause_SavesFinalPosition()
    {
        var store = new CountingOfflineStateService(_tempOfflinePath);
        var vm = CreateVm(store);
        vm.IsPlaying = true;
        vm.PositionSeconds = 77;

        vm.IsPlaying = false;

        var saved = new OfflineStateService(_tempOfflinePath).Load();
        Assert.That(saved, Is.Not.Null);
        Assert.That(saved!.StationStates["s1"].PositionSeconds, Is.EqualTo(77));
    }

    [Test]
    public async Task ExternalPlayback_ResolvesStationWithoutLoadingThePlayer()
    {
        var player = new TestAudioPlayer();
        var config = new ConfigService(_tempConfigPath);
        var vm = new MainViewModel(config, new OhrbobClient(config, new ExternalPlaybackHandler()),
            null, player, a => a());
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        var station = new StationWithFeedsDto
        {
            Station = new Station { Id = "s1", Name = "Station One" }
        };
        vm.Stations.Add(station);

        var request = await vm.OpenStationForExternalPlaybackAsync("s1");

        Assert.That(request, Is.Not.Null);
        Assert.That(request!.StreamUri, Is.EqualTo("https://audio/ep1"));
        Assert.That(request.Title, Is.EqualTo("Episode One"));
        Assert.That(player.LoadCount, Is.Zero);
        Assert.That(vm.IsPlaying, Is.True);
    }

    private MainViewModel CreateVm(OfflineStateService store)
    {
        var config = new ConfigService(_tempConfigPath);
        var vm = new MainViewModel(config, null, null, new TestAudioPlayer(), a => a(), offlineState: store);
        var station = new StationWithFeedsDto
        {
            Station = new Station { Id = "s1", Name = "Station" }
        };

        vm.Stations.Add(station);
        vm.SelectedStation = station;
        vm.CurrentEpisodeId = "ep1";
        vm.PlaylistItems.Add(new PlaylistItem { EpisodeId = "ep1", Title = "One" });
        vm.IsConnected = true;
        return vm;
    }

    private MainViewModel CreatePollingVm(SwitchableHttpHandler handler)
    {
        var config = new ConfigService(_tempConfigPath);
        var vm = new MainViewModel(config, new OhrbobClient(config, handler), null, new TestAudioPlayer(), a => a());
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        return vm;
    }

    private MainViewModel CreateNetworkVm(HttpMessageHandler handler, FakeNetworkMonitor monitor)
    {
        var config = new ConfigService(_tempConfigPath);
        var vm = new MainViewModel(config, new OhrbobClient(config, handler), null,
            new TestAudioPlayer(), a => a(), networkMonitor: monitor);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        return vm;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
                return;
            await Task.Delay(10);
        }
    }

    private sealed class FailingAllHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }

    private sealed class ExternalPlaybackHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            var body = path.EndsWith("/stream/status")
                ? "{\"stationId\":\"s1\",\"current\":{\"episodeId\":\"ep1\",\"title\":\"Episode One\",\"coverUrl\":\"https://cover/ep1\",\"streamUri\":\"https://audio/ep1\"}}"
                : path.EndsWith("/stream/playlist")
                    ? "{\"stationId\":\"s1\",\"episodes\":[{\"episodeId\":\"ep1\",\"title\":\"Episode One\",\"streamUri\":\"https://audio/ep1\",\"isCurrent\":true}]}"
                    : "{}";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
        }
    }

    private sealed class SwitchableHttpHandler : HttpMessageHandler
    {
        public bool Fail { get; set; }
        public TaskCompletionSource SuccessSignal { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Fail)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            SuccessSignal.TrySetResult();
            var path = request.RequestUri?.AbsolutePath ?? "";
            var body = path.EndsWith("/stream/stations") ? "[]" : "{}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            });
        }
    }

    private sealed class CountingOfflineStateService : OfflineStateService
    {
        public CountingOfflineStateService(string path) : base(path)
        {
        }

        public int SaveCount { get; private set; }

        public override void Save(OfflineSnapshot snapshot)
        {
            SaveCount++;
            base.Save(snapshot);
        }
    }
}
