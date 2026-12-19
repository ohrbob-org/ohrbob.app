using System;
using System.IO;
using System.Threading.Tasks;
using AVFoundation;
using CoreFoundation;
using CoreMedia;
using Foundation;
using Ohrbob.App.Services;
using Serilog;

namespace Ohrbob.App.iOS;

/// <summary>
/// Native iOS audio player built on AVPlayer. Handles HTTP MP3 streams and
/// downloaded files, with async seeking and native background playback.
/// </summary>
public sealed class AvPlayerAudioPlayer : IAudioPlayer
{
    private readonly object _gate = new();
    private AVPlayer? _player;
    private AVPlayerItem? _item;
    private NSObject? _timeObserver;
    private NSObject? _endObserver;
    private NSObject? _failedObserver;
    private int _loadVersion;
    private int _lastDuration;
    private bool _isPlaying;
    private bool _disposed;
    private float _volume = 1f;
    private string? _currentUrl;

    public bool IsPlaying
    {
        get
        {
            lock (_gate)
                return _isPlaying;
        }
    }

    public int PositionSeconds
    {
        get
        {
            AVPlayer? player;
            lock (_gate)
                player = _player;

            return player is null ? 0 : Seconds(player.CurrentTime);
        }
    }

    public int DurationSeconds
    {
        get
        {
            AVPlayerItem? item;
            lock (_gate)
                item = _item;

            return item is null ? 0 : Seconds(item.Duration);
        }
    }

    public string? CurrentUrl
    {
        get
        {
            lock (_gate)
                return _currentUrl;
        }

        private set
        {
            lock (_gate)
                _currentUrl = value;
        }
    }

    public float Volume
    {
        get
        {
            lock (_gate)
                return _volume;
        }
        set
        {
            AVPlayer? player;
            lock (_gate)
            {
                _volume = Math.Clamp(value, 0f, 1f);
                player = _player;
            }

            if (player is not null)
                player.Volume = _volume;
        }
    }

    public event EventHandler<int>? PositionChanged;
    public event EventHandler<int>? DurationChanged;
    public event EventHandler<bool>? PlaybackStateChanged;
    public event EventHandler? PlaybackEnded;

    public async Task Load(string url)
    {
        Stop();

        int version;
        lock (_gate)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(AvPlayerAudioPlayer));

            version = ++_loadVersion;
            _lastDuration = 0;
        }

        var nsUrl = File.Exists(url) ? NSUrl.FromFilename(url) : NSUrl.FromString(url);
        if (nsUrl is null)
            throw new ArgumentException("Invalid audio URL.", nameof(url));

        AVPlayerItem? item = null;
        AVPlayer? player = null;
        try
        {
            item = new AVPlayerItem(nsUrl);
            player = new AVPlayer(item)
            {
                Volume = _volume,
            };

            lock (_gate)
            {
                if (version != _loadVersion || _disposed)
                {
                    player.Dispose();
                    item.Dispose();
                    return;
                }

                _item = item;
                _player = player;
                _currentUrl = url;

                var observedItem = item;
                _endObserver = NSNotificationCenter.DefaultCenter.AddObserver(
                    AVPlayerItem.DidPlayToEndTimeNotification,
                    _ => OnDidPlayToEnd(version, observedItem),
                    observedItem);
                _failedObserver = NSNotificationCenter.DefaultCenter.AddObserver(
                    AVPlayerItem.ItemFailedToPlayToEndTimeNotification,
                    n => OnFailedToPlay(version, n, observedItem),
                    observedItem);
                _timeObserver = player.AddPeriodicTimeObserver(
                    new CMTime(500, 1000),
                    DispatchQueue.MainQueue,
                    time => OnTimeObserved(version, observedItem, time));
            }

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
            while (true)
            {
                AVPlayerItemStatus status;
                try
                {
                    status = item.Status;
                }
                catch (ObjectDisposedException)
                {
                    if (version != _loadVersion)
                        return;
                    throw;
                }

                if (version != _loadVersion)
                    return;
                if (status == AVPlayerItemStatus.ReadyToPlay)
                    break;
                if (status == AVPlayerItemStatus.Failed)
                {
                    var error = item.Error;
                    throw new InvalidOperationException(
                        error?.LocalizedDescription ?? "AVPlayer failed to load audio.");
                }
                if (DateTime.UtcNow > deadline)
                    throw new TimeoutException("Timed out waiting for audio to become ready.");

                await Task.Delay(50).ConfigureAwait(false);
            }

            if (version != _loadVersion)
                return;

            var duration = Seconds(item.Duration);
            lock (_gate)
                _lastDuration = duration;

            DurationChanged?.Invoke(this, duration);
            PositionChanged?.Invoke(this, Seconds(player.CurrentTime));
            Log.Debug("AVPlayer ready (duration {DurationSeconds}s)", duration);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (version == _loadVersion)
                Stop();
            throw;
        }
    }

    public void Play()
    {
        AVPlayer? player;
        lock (_gate)
        {
            if (_disposed || _player is null || _isPlaying)
                return;

            _isPlaying = true;
            player = _player;
        }

        player.Play();
        PlaybackStateChanged?.Invoke(this, true);
    }

    public void Pause()
    {
        AVPlayer? player;
        lock (_gate)
        {
            if (_player is null || !_isPlaying)
                return;

            _isPlaying = false;
            player = _player;
        }

        player.Pause();
        PlaybackStateChanged?.Invoke(this, false);
    }

    public void Stop()
    {
        AVPlayer? player;
        AVPlayerItem? item;
        NSObject? timeObserver;
        NSObject? endObserver;
        NSObject? failedObserver;
        bool hadItem;
        lock (_gate)
        {
            _loadVersion++;
            player = _player;
            item = _item;
            timeObserver = _timeObserver;
            endObserver = _endObserver;
            failedObserver = _failedObserver;
            hadItem = player is not null || item is not null;

            _player = null;
            _item = null;
            _timeObserver = null;
            _endObserver = null;
            _failedObserver = null;
            _currentUrl = null;
            _lastDuration = 0;
            _isPlaying = false;
        }

        if (timeObserver is not null && player is not null)
            player.RemoveTimeObserver(timeObserver);
        timeObserver?.Dispose();
        endObserver?.Dispose();
        failedObserver?.Dispose();

        if (player is not null)
        {
            player.Pause();
            player.Dispose();
        }
        item?.Dispose();

        if (hadItem)
            PlaybackStateChanged?.Invoke(this, false);
    }

    public void Seek(int positionSeconds)
    {
        AVPlayer? player;
        lock (_gate)
            player = _player;

        if (player is null)
            return;

        var position = Math.Max(0, positionSeconds);
        player.Seek(CMTime.FromSeconds(position, 1000), CMTime.Zero, CMTime.Zero);
        PositionChanged?.Invoke(this, position);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        Stop();
        lock (_gate)
            _disposed = true;
    }

    private void OnTimeObserved(int version, AVPlayerItem item, CMTime time)
    {
        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !ReferenceEquals(_item, item))
                return;
        }

        PositionChanged?.Invoke(this, Seconds(time));

        var duration = Seconds(item.Duration);
        if (duration <= 0)
            return;

        bool changed;
        lock (_gate)
        {
            changed = duration != _lastDuration;
            if (changed)
                _lastDuration = duration;
        }

        if (changed)
            DurationChanged?.Invoke(this, duration);
    }

    private void OnDidPlayToEnd(int version, AVPlayerItem item)
    {
        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !ReferenceEquals(_item, item))
                return;

            _isPlaying = false;
        }

        PlaybackStateChanged?.Invoke(this, false);
        PlaybackEnded?.Invoke(this, EventArgs.Empty);
    }

    private void OnFailedToPlay(int version, NSNotification notification, AVPlayerItem item)
    {
        lock (_gate)
        {
            if (_disposed || version != _loadVersion || !ReferenceEquals(_item, item))
                return;

            _isPlaying = false;
        }

        var error = notification.UserInfo?[AVPlayerItem.ItemFailedToPlayToEndTimeErrorKey] as NSError;
        Log.Warning("AVPlayer failed during playback: {Message}", error?.LocalizedDescription);
        PlaybackStateChanged?.Invoke(this, false);
    }

    private static int Seconds(CMTime time)
    {
        if (!time.IsNumeric || time.IsIndefinite || time.IsPositiveInfinity || time.IsNegativeInfinity)
            return 0;

        var seconds = time.Seconds;
        return double.IsFinite(seconds) && seconds > 0 ? (int)seconds : 0;
    }
}
