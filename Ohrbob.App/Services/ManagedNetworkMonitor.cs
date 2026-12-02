using System;
using System.Net.NetworkInformation;

namespace Ohrbob.App.Services;

/// <summary>
/// Managed fallback used on platforms without a dedicated monitor (and by the
/// test suite). Backed by <see cref="NetworkChange"/> where available.
/// </summary>
public sealed class ManagedNetworkMonitor : NetworkMonitorBase
{
    public ManagedNetworkMonitor() : base(ReadIsOnline())
    {
    }

    protected override bool ProbeIsOnline() => ReadIsOnline();

    protected override void OnStartWatching()
    {
        try
        {
            NetworkChange.NetworkAvailabilityChanged += OnNetworkChanged;
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
        }
        catch (Exception)
        {
            // Some platforms do not implement NetworkChange; the initial
            // NetworkInterface probe still gives us a usable value.
        }

        Update(ReadIsOnline());
    }

    protected override void OnStopWatching()
    {
        try
        {
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkChanged;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
        }
        catch (Exception)
        {
            // Best effort.
        }
    }

    private void OnNetworkChanged(object? sender, EventArgs e) => Update(ReadIsOnline());

    private static bool ReadIsOnline()
    {
        try
        {
            return NetworkInterface.GetIsNetworkAvailable();
        }
        catch (Exception)
        {
            return false;
        }
    }
}
