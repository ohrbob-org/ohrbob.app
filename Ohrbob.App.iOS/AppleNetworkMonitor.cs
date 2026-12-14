using System;
using CoreFoundation;
using Network;
using Ohrbob.App.Services;

namespace Ohrbob.App.iOS;

/// <summary>
/// Reports connectivity from Apple's Network.framework. A path is online only
/// when it is satisfied (has a usable route to the internet).
/// </summary>
public sealed class AppleNetworkMonitor : NetworkMonitorBase
{
    private NWPathMonitor? _monitor;

    public AppleNetworkMonitor() : base(false)
    {
    }

    protected override void OnStartWatching()
    {
        // Keep one monitor alive instead of cancelling it: NWPathMonitor is
        // one-shot after Cancel(), and a live monitor also keeps IsOnline
        // accurate between watch cycles.
        if (_monitor is null)
        {
            _monitor = new NWPathMonitor();
            _monitor.SnapshotHandler = OnPathUpdated;
            _monitor.SetQueue(DispatchQueue.DefaultGlobalQueue);
            _monitor.Start();
        }

        Update(_monitor.CurrentPath?.Status == NWPathStatus.Satisfied);
    }

    protected override void OnStopWatching()
    {
        // Intentionally keep the monitor running; it is event-driven and cheap.
    }

    protected override bool ProbeIsOnline()
        => _monitor?.CurrentPath?.Status == NWPathStatus.Satisfied;

    private void OnPathUpdated(NWPath path)
    {
        Update(path.Status == NWPathStatus.Satisfied);
    }
}
