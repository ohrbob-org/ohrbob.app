using System;
using System.Threading.Tasks;
using Android.OS;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using Ohrbob.App.Services;

namespace Ohrbob.App.Android.Media;

/// <summary>
/// Android audio player backed by ExoPlayer. The same ExoPlayer instance is
/// shared with the Media3 session host so the notification and the app see the
/// same playback state.
/// </summary>
internal sealed class ExoPlayerAudioPlayer : IAudioPlayer
{
    private readonly IExoPlayer _player;
    private readonly Handler _handler = new(Looper.MainLooper!);
    private readonly Java.Lang.Runnable _pollRunnable;
    private bool _polling;
    private bool _disposed;
    private bool _ended;
    private int _lastPosition = -1;
    private int _lastDuration = -1;
    private bool _lastPlayWhenReady;

    public ExoPlayerAudioPlayer(IExoPlayer player)
    {
        _player = player;
        _pollRunnable = new Java.Lang.Runnable(Poll);
        _player.SetAudioAttributes(
            new AudioAttributes.Builder()
                .SetUsage(C.UsageMedia)
                .SetContentType(C.AudioContentTypeMusic)
                .Build(),
            false);
        _player.SetHandleAudioBecomingNoisy(true);
    }

    public bool IsPlaying => _player.PlayWhenReady;

    public int PositionSeconds => (int)(_player.CurrentPosition / 1000L);

    public int DurationSeconds
    {
        get
        {
            var duration = _player.Duration;
            return duration == C.TimeUnset || duration <= 0 ? 0 : (int)(duration / 1000L);
        }
    }

    public string? CurrentUrl { get; private set; }

    public float Volume
    {
        get => _player.Volume;
        set => _player.Volume = value;
    }

    /// <summary>Raised immediately before playback starts, so the host can start its service.</summary>
    public Action? PlaybackStarting { get; set; }

    /// <summary>Called when Media3 itself selected and prepared the current item.</summary>
    internal void AdoptExternalItem(string url)
    {
        CurrentUrl = url;
        _ended = false;
        _lastPosition = -1;
        _lastDuration = -1;
        StartPolling();
    }

    public event EventHandler<int>? PositionChanged;
    public event EventHandler<int>? DurationChanged;
    public event EventHandler<bool>? PlaybackStateChanged;
    public event EventHandler? PlaybackEnded;

    public Task Load(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
            return Task.CompletedTask;

        if (string.Equals(url, CurrentUrl, StringComparison.Ordinal) && _player.MediaItemCount > 0)
            return Task.CompletedTask;

        _player.Stop();
        _player.ClearMediaItems();
        var item = new MediaItem.Builder()
            .SetUri(url)
            .Build();
        if (item is null)
            return Task.CompletedTask;

        _player.SetMediaItem(item);
        _player.Prepare();
        CurrentUrl = url;
        _ended = false;
        _lastPosition = -1;
        _lastDuration = -1;
        StartPolling();
        return Task.CompletedTask;
    }

    public void Play()
    {
        if (_player.MediaItemCount == 0)
            return;

        PlaybackStarting?.Invoke();
        _player.Play();
    }

    public void Pause() => _player.Pause();

    public void Stop()
    {
        _player.Stop();
        _player.ClearMediaItems();
        CurrentUrl = null;
        StopPolling();
        _ended = false;
        _lastPosition = -1;
        _lastDuration = -1;
    }

    public void Seek(int positionSeconds)
    {
        _player.SeekTo(Math.Max(0, positionSeconds) * 1000L);
        PositionChanged?.Invoke(this, PositionSeconds);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        StopPolling();
        _player.Release();
    }

    private void StartPolling()
    {
        if (_polling)
            return;

        _polling = true;
        _handler.PostDelayed(_pollRunnable, 200);
    }

    private void StopPolling()
    {
        if (!_polling)
            return;

        _polling = false;
        _handler.RemoveCallbacks(_pollRunnable);
    }

    private void Poll()
    {
        if (_disposed || !_polling)
            return;

        var duration = DurationSeconds;
        if (duration != _lastDuration)
        {
            _lastDuration = duration;
            DurationChanged?.Invoke(this, duration);
        }

        var position = PositionSeconds;
        if (position != _lastPosition)
        {
            _lastPosition = position;
            PositionChanged?.Invoke(this, position);
        }

        var playWhenReady = _player.PlayWhenReady;
        if (playWhenReady != _lastPlayWhenReady)
        {
            _lastPlayWhenReady = playWhenReady;
            PlaybackStateChanged?.Invoke(this, playWhenReady);
        }

        if (!_ended && _player.PlaybackState == BasePlayer.InterfaceConsts.StateEnded)
        {
            _ended = true;
            PlaybackEnded?.Invoke(this, EventArgs.Empty);
        }

        _handler.PostDelayed(_pollRunnable, 500);
    }
}
