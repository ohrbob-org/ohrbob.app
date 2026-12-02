using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Models;
using Ohrbob.App.Services;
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

    private sealed class SwitchableHttpHandler : HttpMessageHandler
    {
        public bool Fail { get; set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Fail)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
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
