using System;
using Serilog;

namespace Ohrbob.App.Services;

/// <summary>
/// Shared offline → online transition logic. Platform monitors only need to
/// call <see cref="Update"/> from their native callback.
/// </summary>
public abstract class NetworkMonitorBase : INetworkMonitor
{
    private readonly object _gate = new();
    private bool _online;
    private bool _watching;

    protected NetworkMonitorBase(bool initialOnline)
    {
        _online = initialOnline;
    }

    public bool IsOnline
    {
        get
        {
            lock (_gate)
            {
                if (_watching)
                    return _online;
            }

            try
            {
                return ProbeIsOnline();
            }
            catch (Exception)
            {
                lock (_gate)
                    return _online;
            }
        }
    }

    public event EventHandler? NetworkBecameAvailable;

    public void StartWatching()
    {
        lock (_gate)
        {
            if (_watching)
                return;
            _watching = true;
        }

        try
        {
            OnStartWatching();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not start the network monitor");
            lock (_gate)
                _watching = false;
        }
    }

    public void StopWatching()
    {
        lock (_gate)
        {
            if (!_watching)
                return;
            _watching = false;
        }

        try
        {
            OnStopWatching();
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not stop the network monitor");
        }
    }

    protected void Update(bool online)
    {
        EventHandler? handler = null;
        lock (_gate)
        {
            var wasOnline = _online;
            _online = online;

            if (_watching && !wasOnline && online)
                handler = NetworkBecameAvailable;
        }

        handler?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Queried when no native callback is registered, so <see cref="IsOnline"/>
    /// is not stale between watch cycles.
    /// </summary>
    protected virtual bool ProbeIsOnline() => _online;

    protected abstract void OnStartWatching();

    protected abstract void OnStopWatching();
}
