using System;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

internal sealed class FakeNetworkMonitor : INetworkMonitor
{
    public bool IsOnline { get; set; }
    public int StartWatchingCalls { get; private set; }
    public int StopWatchingCalls { get; private set; }

    public event EventHandler? NetworkBecameAvailable;

    public void StartWatching() => StartWatchingCalls++;

    public void StopWatching() => StopWatchingCalls++;

    public void RaiseAvailable() => NetworkBecameAvailable?.Invoke(this, EventArgs.Empty);
}
