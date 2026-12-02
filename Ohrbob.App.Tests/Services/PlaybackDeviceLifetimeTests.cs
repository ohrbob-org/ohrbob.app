using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class PlaybackDeviceLifetimeTests
{
    [Test]
    public async Task RequestStart_StartsDevice()
    {
        var device = new FakeDevice();
        using var lifetime = new PlaybackDeviceLifetime(device);

        await lifetime.RequestStartAsync();

        Assert.That(device.IsRunning, Is.True);
        Assert.That(device.StartCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Construction_DoesNotStartDevice()
    {
        var device = new FakeDevice();
        using var lifetime = new PlaybackDeviceLifetime(device);

        await Task.Delay(50);

        Assert.That(device.StartCount, Is.Zero);
    }

    [Test]
    public async Task RequestStop_StopsRunningDevice()
    {
        var device = new FakeDevice();
        using var lifetime = new PlaybackDeviceLifetime(device);

        await lifetime.RequestStartAsync();
        await lifetime.RequestStopAsync();

        Assert.That(device.IsRunning, Is.False);
        Assert.That(device.StopCount, Is.EqualTo(1));
    }

    [Test]
    public async Task LastRequestWins()
    {
        var device = new FakeDevice();
        using var lifetime = new PlaybackDeviceLifetime(device);

        var start = lifetime.RequestStartAsync();
        var stop = lifetime.RequestStopAsync();
        await Task.WhenAll(start, stop);

        Assert.That(device.IsRunning, Is.False);
    }

    [Test]
    public async Task Start_WhenAlreadyRunning_DoesNotStartTwice()
    {
        var device = new FakeDevice();
        using var lifetime = new PlaybackDeviceLifetime(device);

        await lifetime.RequestStartAsync();
        await lifetime.RequestStartAsync();

        Assert.That(device.StartCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Release_StopsDisposesThenRunsCleanup()
    {
        var device = new FakeDevice();
        var lifetime = new PlaybackDeviceLifetime(device);
        await lifetime.RequestStartAsync();

        await lifetime.ReleaseAsync(() => device.Calls.Add("cleanup"));

        Assert.That(device.Calls, Is.EqualTo(new[] { "start", "stop", "dispose", "cleanup" }));
        Assert.That(device.DisposeCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Release_IsIdempotent()
    {
        var device = new FakeDevice();
        var lifetime = new PlaybackDeviceLifetime(device);
        var cleanups = 0;

        var first = lifetime.ReleaseAsync(() => cleanups++);
        var second = lifetime.ReleaseAsync(() => cleanups++);
        await Task.WhenAll(first, second);

        Assert.That(device.DisposeCount, Is.EqualTo(1));
        Assert.That(cleanups, Is.EqualTo(1));
    }

    private sealed class FakeDevice : IPlaybackDevice
    {
        public bool IsRunning { get; private set; }
        public int StartCount { get; private set; }
        public int StopCount { get; private set; }
        public int DisposeCount { get; private set; }
        public List<string> Calls { get; } = new();

        public void Start()
        {
            StartCount++;
            IsRunning = true;
            Calls.Add("start");
        }

        public void Stop()
        {
            StopCount++;
            IsRunning = false;
            Calls.Add("stop");
        }

        public void Dispose()
        {
            DisposeCount++;
            Calls.Add("dispose");
        }
    }
}
