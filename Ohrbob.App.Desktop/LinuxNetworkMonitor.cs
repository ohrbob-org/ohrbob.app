using System;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using Ohrbob.App.Services;
using Serilog;
using Tmds.DBus.Protocol;

namespace Ohrbob.App.Desktop;

/// <summary>
/// Watches NetworkManager's state on Linux over the system D-Bus. Falls back to
/// the managed NetworkChange monitor when NetworkManager is unavailable.
/// </summary>
public sealed class LinuxNetworkMonitor : NetworkMonitorBase
{
    private const string NetworkManager = "org.freedesktop.NetworkManager";
    private const string NetworkManagerPath = "/org/freedesktop/NetworkManager";
    private const uint ConnectedGlobal = 70;

    private readonly ManagedNetworkMonitor _fallback = new();
    private DBusConnection? _connection;
    private IDisposable? _watch;
    private bool _started;
    private bool _starting;
    private bool _usingFallback;

    public LinuxNetworkMonitor() : base(NetworkInterface.GetIsNetworkAvailable())
    {
    }

    protected override bool ProbeIsOnline() => NetworkInterface.GetIsNetworkAvailable();

    protected override void OnStartWatching()
    {
        if (_started)
            return;

        _started = true;
        if (_starting)
            return;

        _starting = true;
        _ = StartAsync();
    }

    private async Task StartAsync()
    {
        try
        {
            var address = DBusAddress.System;
            if (string.IsNullOrEmpty(address))
                throw new InvalidOperationException("No system D-Bus address");

            var connection = new DBusConnection(address);
            await connection.ConnectAsync();
            if (!_started)
            {
                connection.Dispose();
                return;
            }

            var watch = await connection.WatchSignalAsync<uint>(
                NetworkManager,
                NetworkManagerPath,
                NetworkManager,
                "StateChanged",
                static (message, _) => message.GetBodyReader().ReadUInt32(),
                (Notification<uint> notification) =>
                {
                    if (notification.HasValue)
                        Update(notification.Value == ConnectedGlobal);
                },
                ObserverFlags.None);

            _connection = connection;
            _watch = watch;
            Update(NetworkInterface.GetIsNetworkAvailable());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "NetworkManager is unavailable; using the managed network monitor");
            _usingFallback = true;
            _fallback.NetworkBecameAvailable += OnFallbackAvailable;
            _fallback.StartWatching();
            Update(_fallback.IsOnline);
        }
        finally
        {
            _starting = false;
        }
    }

    protected override void OnStopWatching()
    {
        if (!_started)
            return;

        _started = false;
        _watch?.Dispose();
        _watch = null;
        _connection?.Dispose();
        _connection = null;

        if (_usingFallback)
        {
            _fallback.NetworkBecameAvailable -= OnFallbackAvailable;
            _fallback.StopWatching();
            _usingFallback = false;
        }
    }

    private void OnFallbackAvailable(object? sender, EventArgs e) => Update(_fallback.IsOnline);
}
