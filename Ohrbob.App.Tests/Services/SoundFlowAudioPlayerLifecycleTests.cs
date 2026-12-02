using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class SoundFlowAudioPlayerLifecycleTests
{
    [Test]
    public void Stop_DuringInitialization_DoesNotDisposeTheSourceStream()
    {
        var path = Path.GetTempFileName();
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var player = new SoundFlowAudioPlayer();

        SetField(player, "_localStream", source);
        SetField(player, "_initializingCount", 1);

        player.Stop();

        Assert.DoesNotThrow(() => source.ReadByte(),
            "Stop must leave the source alive while SoundFlow is still initializing it");

        // Let normal disposal run so the timer and stream do not outlive the test.
        SetField(player, "_initializingCount", 0);
        player.Dispose();
        try { File.Delete(path); } catch { }
    }

    [Test]
    public void Pause_WhenPlaying_RequestsDeviceStop()
    {
        var player = new SoundFlowAudioPlayer();
        var lifetime = new FakeLifetime();
        SetField(player, "_deviceLifetime", lifetime);
        SetField(player, "_isPlaying", true);

        player.Pause();

        Assert.That(lifetime.StopRequests, Is.EqualTo(1));
        player.Dispose();
    }

    [Test]
    public void OnPlaybackEnded_RequestsDeviceStop()
    {
        var player = new SoundFlowAudioPlayer();
        var lifetime = new FakeLifetime();
        SetField(player, "_deviceLifetime", lifetime);
        var ended = 0;
        player.PlaybackEnded += (_, _) => ended++;

        InvokePrivate(player, "OnPlaybackEnded", null, EventArgs.Empty);

        Assert.That(lifetime.StopRequests, Is.EqualTo(1));
        Assert.That(ended, Is.EqualTo(1));
        player.Dispose();
    }

    [Test]
    public void Stop_AbortsBufferAndReleasesLifetime()
    {
        var path = Path.GetTempFileName();
        var buffer = new HttpBufferingStream(path, 0, stallTimeout: TimeSpan.FromSeconds(5));
        var player = new SoundFlowAudioPlayer();
        var lifetime = new FakeLifetime();
        SetField(player, "_deviceLifetime", lifetime);
        SetField(player, "_bufferStream", buffer);

        player.Stop();

        Assert.That(buffer.IsAborted, Is.True);
        Assert.That(lifetime.ReleaseRequests, Is.EqualTo(1));
        player.Dispose();
        buffer.Dispose();
        try { File.Delete(path); } catch { }
    }

    [Test]
    public void OnPlaybackEnded_FromStaleSender_IsIgnored()
    {
        var player = new SoundFlowAudioPlayer();
        var lifetime = new FakeLifetime();
        SetField(player, "_deviceLifetime", lifetime);
        var ended = 0;
        player.PlaybackEnded += (_, _) => ended++;

        InvokePrivate(player, "OnPlaybackEnded", new object(), EventArgs.Empty);

        Assert.That(lifetime.StopRequests, Is.Zero);
        Assert.That(ended, Is.Zero);
        player.Dispose();
    }

    [Test]
    public void HandleStalledStream_ClearsCurrentUrl()
    {
        var player = new SoundFlowAudioPlayer();
        SetField(player, "_deviceLifetime", new FakeLifetime());
        SetField(player, "<CurrentUrl>k__BackingField", "https://audio/one");
        using var cts = new CancellationTokenSource();

        InvokePrivate(player, "HandleStalledStream", 0, cts);

        Assert.That(player.CurrentUrl, Is.Null);
        Assert.That(cts.IsCancellationRequested, Is.True);
        player.Dispose();
    }

    [Test]
    public async Task WaitForPendingTeardownAsync_WaitsForRelease()
    {
        var player = new SoundFlowAudioPlayer();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        SetField(player, "_pendingTeardown", release.Task);

        var wait = InvokePrivateTask(player, "WaitForPendingTeardownAsync");
        Assert.That(wait.IsCompleted, Is.False);

        release.TrySetResult();
        await wait.WaitAsync(TimeSpan.FromSeconds(1));
        player.Dispose();
    }

    private static Task InvokePrivateTask(SoundFlowAudioPlayer player, string name, params object?[] args)
    {
        var method = typeof(SoundFlowAudioPlayer).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, $"missing method {name}");
        return (Task)method!.Invoke(player, args)!;
    }

    private static void InvokePrivate(SoundFlowAudioPlayer player, string name, params object?[] args)
    {
        var method = typeof(SoundFlowAudioPlayer).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(method, Is.Not.Null, $"missing method {name}");
        method!.Invoke(player, args);
    }

    private sealed class FakeLifetime : IPlaybackDeviceLifetime
    {
        public int StartRequests { get; private set; }
        public int StopRequests { get; private set; }
        public int ReleaseRequests { get; private set; }

        public void RequestStart() => StartRequests++;

        public void RequestStop() => StopRequests++;

        public Task ReleaseAsync(Action cleanupAfterDeviceStop)
        {
            ReleaseRequests++;
            return Task.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    private static void SetField<T>(SoundFlowAudioPlayer player, string name, T value)
    {
        var field = typeof(SoundFlowAudioPlayer).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, $"missing field {name}");
        field!.SetValue(player, value);
    }
}
