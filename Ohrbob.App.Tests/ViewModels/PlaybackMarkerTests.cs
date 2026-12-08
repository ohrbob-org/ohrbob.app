using System;
using System.Collections.Generic;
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
public class PlaybackMarkerTests
{
    private string _tempConfigPath = null!;
    private string _tempOfflinePath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempConfigPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString() + ".json");
        _tempOfflinePath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString(), "offline.json");
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var path in new[] { _tempConfigPath, _tempOfflinePath })
        {
            try { if (System.IO.File.Exists(path)) System.IO.File.Delete(path); } catch { }
        }
    }

    private sealed class MarkerHttpHandler : HttpMessageHandler
    {
        public string StationsJson { get; set; } = "[]";
        public string PlaylistJson { get; set; } = "{\"stationId\":\"s1\",\"episodes\":[]}";
        public string StatusJson { get; set; } = "{}";
        public int NextRequests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            if (request.Method == HttpMethod.Post && path.EndsWith("/stream/next"))
                Interlocked.Increment(ref NextRequests);

            var body = path.EndsWith("/stream/stations")
                ? StationsJson
                : path.EndsWith("/stream/playlist")
                    ? PlaylistJson
                    : path.EndsWith("/stream/status")
                        ? StatusJson
                        : "{}";

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FailingHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
    }

    private static string CurrentStatus(int playheadSeconds, double? startMarker, double? endMarkerOffset) =>
        "{\"stationId\":\"s1\",\"current\":{" +
        "\"episodeId\":\"e1\",\"title\":\"One\",\"streamUri\":\"https://example.com/1.mp3\"," +
        $"\"playheadPositionSeconds\":{playheadSeconds}," +
        $"\"startMarkerSeconds\":{(startMarker?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")}," +
        $"\"endMarkerOffsetSeconds\":{(endMarkerOffset?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null")}" +
        "}}";

    private MainViewModel CreateViewModel(HttpMessageHandler handler, out ConfigService config, out TestAudioPlayer player)
    {
        config = new ConfigService(_tempConfigPath);
        var client = new OhrbobClient(config, handler);
        player = new TestAudioPlayer();
        return new MainViewModel(config, client, null, player, action => action(), offlineState: new OfflineStateService(_tempOfflinePath));
    }

    [Test]
    public async Task PollStatus_CapturesFeedMarkers()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 45, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out _);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.PollStatusAsync();

        Assert.That(vm.CurrentStartMarkerSeconds, Is.EqualTo(45d).Within(0.001));
        Assert.That(vm.CurrentEndMarkerOffsetSeconds, Is.EqualTo(30d).Within(0.001));
    }

    [Test]
    public async Task NoCurrentEpisode_ClearsFeedMarkers()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 45, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out _);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        Assert.That(vm.CurrentStartMarkerSeconds, Is.Not.Null);

        handler.StatusJson = "{}";
        await vm.PollStatusAsync();

        Assert.That(vm.CurrentStartMarkerSeconds, Is.Null);
        Assert.That(vm.CurrentEndMarkerOffsetSeconds, Is.Null);
    }

    [Test]
    public async Task EpisodeStart_SkipsIntroToEntryMarker()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 45, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.PollStatusAsync();

        Assert.That(player.PositionSeconds, Is.EqualTo(45));
    }

    [Test]
    public async Task EpisodeStart_ResumeAfterEntryMarkerIsKept()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(90, startMarker: 45, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.PollStatusAsync();

        Assert.That(player.PositionSeconds, Is.EqualTo(90));
    }

    [Test]
    public async Task EpisodeStart_WithoutMarkers_KeepsResumePosition()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(10, startMarker: null, endMarkerOffset: null) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.PollStatusAsync();

        Assert.That(player.PositionSeconds, Is.EqualTo(10));
    }

    [Test]
    public async Task ReachingEndMarker_AdvancesImmediately()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.DurationSeconds = 600;
        vm.IsPlaying = true;

        player.RaisePosition(570);
        await WaitForNextAsync(handler);

        Assert.That(handler.NextRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task EndMarker_DoesNotAdvanceWhilePaused()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.DurationSeconds = 600;
        vm.IsPlaying = false;

        player.RaisePosition(570);
        await Task.Delay(100);

        Assert.That(handler.NextRequests, Is.Zero);
    }

    [Test]
    public async Task BeforeEndMarker_DoesNotAdvance()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.DurationSeconds = 600;
        vm.IsPlaying = true;

        player.RaisePosition(569);
        await Task.Delay(100);

        Assert.That(handler.NextRequests, Is.Zero);
    }

    [Test]
    public async Task EndMarker_IsIgnoredWhileDurationIsUnknown()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();

        player.RaisePosition(900);
        await Task.Delay(100);

        Assert.That(handler.NextRequests, Is.Zero);
    }

    [Test]
    public async Task EndMarker_IsIgnoredWhenOffsetExceedsDuration()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 700) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.DurationSeconds = 600;
        vm.IsPlaying = true;

        player.RaisePosition(600);
        await Task.Delay(100);

        Assert.That(handler.NextRequests, Is.Zero);
    }

    [Test]
    public async Task EndMarker_TriggersOnlyOnce()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.DurationSeconds = 600;
        vm.IsPlaying = true;

        player.RaisePosition(570);
        await WaitForNextAsync(handler);
        for (var i = 0; i < 5; i++)
            player.RaisePosition(570);
        await Task.Delay(150);

        Assert.That(handler.NextRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task DurationKnownWhileAlreadyPastEndMarker_Advances()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(0, startMarker: 0, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out var player);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        await vm.PollStatusAsync();
        vm.IsPlaying = true;

        player.RaisePosition(590);
        player.RaiseDuration(600);
        await WaitForNextAsync(handler);

        Assert.That(handler.NextRequests, Is.EqualTo(1));
    }

    [Test]
    public async Task PlaylistEpisodes_CarryTheirFeedMarkers()
    {
        var handler = new MarkerHttpHandler
        {
            StatusJson = CurrentStatus(0, startMarker: null, endMarkerOffset: null),
            PlaylistJson = "{\"stationId\":\"s1\",\"episodes\":[{" +
                "\"episodeId\":\"e1\",\"title\":\"One\",\"streamUri\":\"https://example.com/1.mp3\",\"isCurrent\":true," +
                "\"startMarkerSeconds\":45,\"endMarkerOffsetSeconds\":30}]}",
        };
        var vm = CreateViewModel(handler, out var config, out _);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.RefreshAllAsync();

        var item = vm.PlaylistItems.Single();
        Assert.That(item.StartMarkerSeconds, Is.EqualTo(45d).Within(0.001));
        Assert.That(item.EndMarkerOffsetSeconds, Is.EqualTo(30d).Within(0.001));
        Assert.That(vm.CurrentStartMarkerSeconds, Is.EqualTo(45d).Within(0.001),
            "the playlist's markers should refresh the current episode too");
    }

    [Test]
    public async Task SaveOfflineSnapshot_PersistsFeedMarkers()
    {
        var handler = new MarkerHttpHandler
        {
            StationsJson = "[{\"station\":{\"id\":\"s1\",\"name\":\"One\"},\"feeds\":[]}]",
            StatusJson = CurrentStatus(0, startMarker: 45, endMarkerOffset: 30),
            PlaylistJson = PlaylistWithMarkers(),
        };
        var vm = CreateViewModel(handler, out var config, out _);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        await vm.RefreshAllAsync();
        Assert.That(vm.PlaylistItems, Is.Not.Empty);

        vm.SaveOfflineSnapshot();

        var saved = new OfflineStateService(_tempOfflinePath).Load();
        var episode = saved!.StationStates["s1"].Playlist.Single(e => e.EpisodeId == "e1");
        Assert.That(episode.StartMarkerSeconds, Is.EqualTo(45d).Within(0.001));
        Assert.That(episode.EndMarkerOffsetSeconds, Is.EqualTo(30d).Within(0.001));
    }

    [Test]
    public void RestoringOfflinePlayback_AppliesEntryMarker()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(Path.Combine(root, "s1"));
        File.WriteAllBytes(Path.Combine(root, "s1", "e1.mp3"), new byte[] { 1, 2, 3 });

        var config = new ConfigService(_tempConfigPath);
        var offline = new OfflineStateService(_tempOfflinePath);
        offline.Save(OfflineSnapshotWithMarkers());
        var downloads = new EpisodeDownloadService(root, null, _ => TimeSpan.FromMinutes(1));
        var player = new TestAudioPlayer();
        var vm = new MainViewModel(config, new OhrbobClient(config, new FailingHttpHandler()),
            null, player, a => a(), downloads, offline);
        vm.Stations.Add(new StationWithFeedsDto { Station = new Station { Id = "s1", Name = "One" } });
        vm.IsOffline = true;

        vm.SelectedStation = vm.Stations.Single();

        Assert.That(vm.CurrentStartMarkerSeconds, Is.EqualTo(45d).Within(0.001));
        Assert.That(player.CurrentUrl, Is.EqualTo(Path.Combine(root, "s1", "e1.mp3")));
        Assert.That(player.PositionSeconds, Is.EqualTo(45));
    }

    [Test]
    public async Task OfflineAdvance_AppliesNextEpisodesMarkers()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
        Directory.CreateDirectory(Path.Combine(root, "s1"));
        File.WriteAllBytes(Path.Combine(root, "s1", "e1.mp3"), new byte[] { 1 });
        File.WriteAllBytes(Path.Combine(root, "s1", "e2.mp3"), new byte[] { 2 });

        var config = new ConfigService(_tempConfigPath);
        var offline = new OfflineStateService(_tempOfflinePath);
        offline.Save(OfflineSnapshotWithMarkers(episodeStartMarker: 0, episodeEndOffset: 20, includeSecondEpisode: true));
        var downloads = new EpisodeDownloadService(root, null, _ => TimeSpan.FromMinutes(1));
        var player = new TestAudioPlayer();
        var vm = new MainViewModel(config, new OhrbobClient(config, new FailingHttpHandler()),
            null, player, a => a(), downloads, offline);
        vm.Stations.Add(new StationWithFeedsDto { Station = new Station { Id = "s1", Name = "One" } });
        vm.IsOffline = true;
        vm.SelectedStation = vm.Stations.Single();
        vm.DurationSeconds = 600;

        player.RaisePosition(580);
        for (var i = 0; i < 50 && vm.CurrentEpisodeId != "e2"; i++) await Task.Delay(20);

        Assert.That(vm.CurrentEpisodeId, Is.EqualTo("e2"));
        Assert.That(vm.CurrentStartMarkerSeconds, Is.EqualTo(50d).Within(0.001));
        Assert.That(player.CurrentUrl, Is.EqualTo(Path.Combine(root, "s1", "e2.mp3")));
        Assert.That(player.PositionSeconds, Is.EqualTo(50));
    }

    [Test]
    public async Task ExternalPlayback_UsesMarkerAdjustedStartPosition()
    {
        var handler = new MarkerHttpHandler { StatusJson = CurrentStatus(10, startMarker: 45, endMarkerOffset: 30) };
        var vm = CreateViewModel(handler, out var config, out _);
        config.Save("https://example.com", "token");
        vm.IsConnected = true;
        vm.Stations.Add(new StationWithFeedsDto { Station = new Station { Id = "s1", Name = "One" } });

        var request = await vm.OpenStationForExternalPlaybackAsync("s1");

        Assert.That(request, Is.Not.Null);
        Assert.That(request!.PositionSeconds, Is.EqualTo(45));
    }

    private static string PlaylistWithMarkers() =>
        "{\"stationId\":\"s1\",\"episodes\":[{" +
        "\"episodeId\":\"e1\",\"title\":\"One\",\"streamUri\":\"https://example.com/1.mp3\",\"isCurrent\":true," +
        "\"startMarkerSeconds\":45,\"endMarkerOffsetSeconds\":30}]}";

    private static OfflineSnapshot OfflineSnapshotWithMarkers(
        double episodeStartMarker = 45,
        double episodeEndOffset = 30,
        bool includeSecondEpisode = false)
    {
        var playlist = new List<PlaylistEpisodeDto>
        {
            new()
            {
                EpisodeId = "e1",
                Title = "One",
                StreamUri = "https://audio/1",
                IsCurrent = true,
                StartMarkerSeconds = episodeStartMarker,
                EndMarkerOffsetSeconds = episodeEndOffset,
            },
        };

        if (includeSecondEpisode)
        {
            playlist.Add(new PlaylistEpisodeDto
            {
                EpisodeId = "e2",
                Title = "Two",
                StreamUri = "https://audio/2",
                StartMarkerSeconds = 50,
                EndMarkerOffsetSeconds = 25,
            });
        }

        return new OfflineSnapshot
        {
            ActiveStationId = "s1",
            Stations = new List<StationWithFeedsDto> { new() { Station = new Station { Id = "s1", Name = "One" } } },
            StationStates = new Dictionary<string, StationOfflineState>
            {
                ["s1"] = new()
                {
                    StationId = "s1",
                    CurrentEpisodeId = "e1",
                    Playlist = playlist,
                },
            },
        };
    }

    private static async Task WaitForNextAsync(MarkerHttpHandler handler)
    {
        for (var i = 0; i < 50 && handler.NextRequests == 0; i++)
            await Task.Delay(20);
    }
}
