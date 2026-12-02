using System;
using NUnit.Framework;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class NetworkMonitorTests
{
    [Test]
    public void Update_OfflineToOnline_RaisesOnce()
    {
        var monitor = new TestMonitor(initialOnline: false);
        var raised = 0;
        monitor.NetworkBecameAvailable += (_, _) => raised++;

        monitor.StartWatching();
        monitor.SetOnline(true);
        monitor.SetOnline(true);

        Assert.That(raised, Is.EqualTo(1));
    }

    [Test]
    public void Update_OnlineToOnline_DoesNotRaise()
    {
        var monitor = new TestMonitor(initialOnline: true);
        var raised = 0;
        monitor.NetworkBecameAvailable += (_, _) => raised++;

        monitor.StartWatching();
        monitor.SetOnline(true);

        Assert.That(raised, Is.Zero);
    }

    [Test]
    public void StopWatching_DoesNotRaise()
    {
        var monitor = new TestMonitor(initialOnline: false);
        var raised = 0;
        monitor.NetworkBecameAvailable += (_, _) => raised++;

        monitor.StartWatching();
        monitor.StopWatching();
        monitor.SetOnline(true);

        Assert.That(raised, Is.Zero);
    }

    [Test]
    public void StartWatching_Twice_CallsNativeStartOnce()
    {
        var monitor = new TestMonitor(initialOnline: false);

        monitor.StartWatching();
        monitor.StartWatching();

        Assert.That(monitor.StartCalls, Is.EqualTo(1));
    }

    [Test]
    public void StopWatching_Twice_CallsNativeStopOnce()
    {
        var monitor = new TestMonitor(initialOnline: false);

        monitor.StartWatching();
        monitor.StopWatching();
        monitor.StopWatching();

        Assert.That(monitor.StopCalls, Is.EqualTo(1));
    }

    [Test]
    public void ManagedMonitor_DoesNotThrow_WhenStartedAndStopped()
    {
        var monitor = new ManagedNetworkMonitor();

        Assert.DoesNotThrow(() =>
        {
            monitor.StartWatching();
            monitor.StopWatching();
        });
    }

    [Test]
    public void IsOnline_WhenNotWatching_UsesProbe()
    {
        var monitor = new TestMonitor(initialOnline: false) { ProbeOnline = true };

        Assert.That(monitor.IsOnline, Is.True);
    }

    private sealed class TestMonitor : NetworkMonitorBase
    {
        public TestMonitor(bool initialOnline) : base(initialOnline)
        {
        }

        public int StartCalls { get; private set; }
        public int StopCalls { get; private set; }
        public bool ProbeOnline { get; set; }

        public void SetOnline(bool online) => Update(online);

        protected override bool ProbeIsOnline() => ProbeOnline;

        protected override void OnStartWatching() => StartCalls++;

        protected override void OnStopWatching() => StopCalls++;
    }
}
