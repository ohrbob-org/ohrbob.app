using System;
using Android.Content;
using Android.Net;
using Ohrbob.App.Services;
using Serilog;

namespace Ohrbob.App.Android.Services;

/// <summary>
/// Reports connectivity from Android's ConnectivityManager. A network counts as
/// online only when it is validated (has working internet), not merely attached.
/// </summary>
public sealed class AndroidNetworkMonitor : NetworkMonitorBase
{
    private readonly ConnectivityManager? _manager;
    private readonly ConnectivityManager.NetworkCallback? _callback;
    private bool _registered;

    public AndroidNetworkMonitor(Context context) : base(ReadIsOnline(context))
    {
        _manager = context.GetSystemService(Context.ConnectivityService) as ConnectivityManager;
        _callback = _manager is null ? null : new Callback(this);
    }

    protected override bool ProbeIsOnline() => HasValidatedInternet();

    protected override void OnStartWatching()
    {
        if (_manager is null || _callback is null || _registered)
            return;

        try
        {
            _manager.RegisterDefaultNetworkCallback(_callback);
            _registered = true;
            Update(HasValidatedInternet());
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not register the Android network callback");
        }
    }

    protected override void OnStopWatching()
    {
        if (_manager is null || _callback is null || !_registered)
            return;

        try
        {
            _manager.UnregisterNetworkCallback(_callback);
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not unregister the Android network callback");
        }
        finally
        {
            _registered = false;
        }
    }

    private bool HasValidatedInternet()
    {
        try
        {
            var manager = _manager;
            var network = manager?.ActiveNetwork;
            if (manager is null || network is null)
                return false;

            var capabilities = manager.GetNetworkCapabilities(network);
            return capabilities is not null
                && capabilities.HasCapability(NetCapability.Internet)
                && capabilities.HasCapability(NetCapability.Validated);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ReadIsOnline(Context context)
    {
        try
        {
            if (context.GetSystemService(Context.ConnectivityService) is not ConnectivityManager manager)
                return false;

            var network = manager.ActiveNetwork;
            if (network is null)
                return false;

            var capabilities = manager.GetNetworkCapabilities(network);
            return capabilities is not null
                && capabilities.HasCapability(NetCapability.Internet)
                && capabilities.HasCapability(NetCapability.Validated);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private sealed class Callback : ConnectivityManager.NetworkCallback
    {
        private readonly AndroidNetworkMonitor _owner;

        public Callback(AndroidNetworkMonitor owner) => _owner = owner;

        public override void OnAvailable(Network network)
            => _owner.Update(_owner.HasValidatedInternet());

        public override void OnLost(Network network)
            => _owner.Update(_owner.HasValidatedInternet());

        public override void OnCapabilitiesChanged(Network network, NetworkCapabilities networkCapabilities)
            => _owner.Update(_owner.HasValidatedInternet());
    }
}
