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
    private readonly NWPathMonitor _monitor;
    private bool _started;

    public AppleNetworkMonitor() : base(false)
    {
        _monitor = new NWPathMonitor();
        _monitor.SetUpdatedHandler(OnPathUpdated);
    }

    protected override void OnStartWatching()
    {
        if (_started)
            return;

        _started = true;
        _monitor.Start(DispatchQueue.DefaultGlobalQueue);
    }

    protected override void OnStopWatching()
    {
        if (!_started)
            return;

        _started = false;
        _monitor.Cancel();
    }

    private void OnPathUpdated(NWPath path)
    {
        Update(path.Status == NWPathStatus.Satisfied);
    }
}
