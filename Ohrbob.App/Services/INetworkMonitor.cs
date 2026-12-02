using System;

namespace Ohrbob.App.Services;

/// <summary>
/// Reports whether the OS currently has a usable network and raises an event
/// when connectivity comes back after being offline.
/// </summary>
public interface INetworkMonitor
{
    bool IsOnline { get; }

    event EventHandler? NetworkBecameAvailable;

    void StartWatching();

    void StopWatching();
}

/// <summary>Set by each platform entry point before Avalonia creates the view model.</summary>
public static class NetworkMonitorProvider
{
    public static INetworkMonitor? Current { get; set; }
}
