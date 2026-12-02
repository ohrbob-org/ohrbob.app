using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Ohrbob.App.Services;

internal interface IPlaybackDeviceLifetime
{
    void RequestStart();

    void RequestStop();

    Task ReleaseAsync(Action cleanupAfterDeviceStop);

    void Dispose();
}

/// <summary>
/// Serializes start/stop/dispose of one playback device on a background worker.
/// The latest requested state wins, so a quick pause → play cannot leave the
/// device stopped while the UI says playing, and the UI never waits on a stuck
/// audio callback.
/// </summary>
internal sealed class PlaybackDeviceLifetime : IPlaybackDeviceLifetime, IDisposable
{
    private readonly IPlaybackDevice _device;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly List<TaskCompletionSource> _waiters = new();
    private readonly Task _worker;

    private bool _desiredRunning;
    private bool _released;
    private bool _disposed;
    private Action? _cleanup;
    private TaskCompletionSource? _releaseCompletion;

    public PlaybackDeviceLifetime(IPlaybackDevice device)
    {
        _device = device;
        _worker = Task.Run(WorkerAsync);
    }

    internal Task PendingRelease
    {
        get
        {
            lock (_gate)
                return _releaseCompletion?.Task ?? Task.CompletedTask;
        }
    }

    public void RequestStart() => _ = RequestStartAsync();

    public void RequestStop() => _ = RequestStopAsync();

    internal Task RequestStartAsync() => Enqueue(start: true);

    internal Task RequestStopAsync() => Enqueue(start: false);

    public Task ReleaseAsync(Action cleanupAfterDeviceStop)
    {
        TaskCompletionSource completion;
        lock (_gate)
        {
            if (_releaseCompletion is not null)
                return _releaseCompletion.Task;

            _released = true;
            _desiredRunning = false;
            _cleanup = cleanupAfterDeviceStop;
            completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _releaseCompletion = completion;
        }

        _signal.Release();
        return completion.Task;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReleaseAsync(static () => { }).GetAwaiter().GetResult();
        _signal.Dispose();
    }

    private Task Enqueue(bool start)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_released || _disposed)
            {
                completion.SetResult();
                return completion.Task;
            }

            _desiredRunning = start;
            _waiters.Add(completion);
        }

        _signal.Release();
        return completion.Task;
    }

    private async Task WorkerAsync()
    {
        while (true)
        {
            await _signal.WaitAsync().ConfigureAwait(false);

            TaskCompletionSource[] waiters;
            bool released;
            bool desired;
            Action? cleanup;
            TaskCompletionSource? releaseCompletion;

            lock (_gate)
            {
                waiters = _waiters.ToArray();
                _waiters.Clear();
                released = _released;
                desired = _desiredRunning;
                cleanup = _cleanup;
                releaseCompletion = _releaseCompletion;
            }

            if (released)
            {
                try
                {
                    if (_device.IsRunning)
                        _device.Stop();
                    _device.Dispose();
                    cleanup?.Invoke();
                }
                catch (Exception)
                {
                    // Device teardown is best effort.
                }
                finally
                {
                    Complete(waiters);
                    releaseCompletion?.TrySetResult();
                }

                return;
            }

            try
            {
                if (desired)
                {
                    if (!_device.IsRunning)
                        _device.Start();
                }
                else
                {
                    if (_device.IsRunning)
                        _device.Stop();
                }
            }
            catch (Exception)
            {
                // A late request can race a released device; ignore it.
            }

            Complete(waiters);
        }
    }

    private static void Complete(IEnumerable<TaskCompletionSource> waiters)
    {
        foreach (var waiter in waiters)
            waiter.TrySetResult();
    }
}
