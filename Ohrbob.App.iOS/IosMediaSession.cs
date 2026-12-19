using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CoreGraphics;
using Foundation;
using MediaPlayer;
using Ohrbob.App.Services.Media;
using Serilog;
using UIKit;

namespace Ohrbob.App.iOS;

/// <summary>
/// Mirrors playback into iOS Now Playing (lock screen, Control Center, AirPods
/// and car controls) and translates remote commands back into media-session
/// events. Background audio itself is enabled through UIBackgroundModes=audio
/// and the Playback AVAudioSession category.
/// </summary>
public sealed class IosMediaSession : IMediaSessionService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    private readonly MPNowPlayingInfoCenter _infoCenter = MPNowPlayingInfoCenter.DefaultCenter;
    private readonly MPRemoteCommandCenter _commandCenter = MPRemoteCommandCenter.Shared;
    private readonly List<(MPRemoteCommand Command, NSObject Target)> _targets = new();

    private UIImage? _artworkImage;
    private MPMediaItemArtwork? _artwork;
    private string? _artworkUrl;
    private CancellationTokenSource? _artworkCancellation;
    private MediaSessionInfo? _lastInfo;
    private string? _loggedTitle;
    private bool _disposed;

    public IosMediaSession()
    {
        Register(_commandCenter.PlayCommand, _ =>
        {
            PlayRequested?.Invoke(this, EventArgs.Empty);
            return MPRemoteCommandHandlerStatus.Success;
        });
        Register(_commandCenter.PauseCommand, _ =>
        {
            PauseRequested?.Invoke(this, EventArgs.Empty);
            return MPRemoteCommandHandlerStatus.Success;
        });
        Register(_commandCenter.TogglePlayPauseCommand, _ =>
        {
            TogglePlayPauseRequested?.Invoke(this, EventArgs.Empty);
            return MPRemoteCommandHandlerStatus.Success;
        });
        Register(_commandCenter.NextTrackCommand, _ =>
        {
            NextRequested?.Invoke(this, EventArgs.Empty);
            return MPRemoteCommandHandlerStatus.Success;
        });
        Register(_commandCenter.PreviousTrackCommand, _ =>
        {
            PreviousRequested?.Invoke(this, EventArgs.Empty);
            return MPRemoteCommandHandlerStatus.Success;
        });

        var changePosition = _commandCenter.ChangePlaybackPositionCommand;
        Register(changePosition, e =>
        {
            if (e is MPChangePlaybackPositionCommandEvent position)
                SeekToRequested?.Invoke(this, (int)Math.Round(position.PositionTime));
            return MPRemoteCommandHandlerStatus.Success;
        });

        var skipForward = _commandCenter.SkipForwardCommand;
        skipForward.PreferredIntervals = new[] { 30.0 };
        Register(skipForward, e =>
        {
            var interval = e is MPSkipIntervalCommandEvent skip ? skip.Interval : 30;
            SeekByRequested?.Invoke(this, (int)Math.Round(interval));
            return MPRemoteCommandHandlerStatus.Success;
        });

        var skipBackward = _commandCenter.SkipBackwardCommand;
        skipBackward.PreferredIntervals = new[] { 15.0 };
        Register(skipBackward, e =>
        {
            var interval = e is MPSkipIntervalCommandEvent skip ? skip.Interval : 15;
            SeekByRequested?.Invoke(this, -(int)Math.Round(interval));
            return MPRemoteCommandHandlerStatus.Success;
        });

        Log.Debug("iOS Now Playing session installed");
    }

    public event EventHandler? PlayRequested;
    public event EventHandler? PauseRequested;
    public event EventHandler? TogglePlayPauseRequested;
    public event EventHandler? NextRequested;
    public event EventHandler? PreviousRequested;
    public event EventHandler<int>? SeekToRequested;
    public event EventHandler<int>? SeekByRequested;
    public event EventHandler<string?>? PlayFromMediaIdRequested;

    public void Update(MediaSessionInfo info)
    {
        if (_disposed)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Update(info));
            return;
        }

        _lastInfo = info;
        UpdateArtwork(info.CoverUrl);
        Apply(info);

        if (!string.Equals(info.Title, _loggedTitle, StringComparison.Ordinal))
        {
            _loggedTitle = info.Title;
            Log.Debug("iOS Now Playing: {Title} / {Artist} (playing={Playing})",
                info.Title, info.Artist, info.IsPlaying);
        }
    }

    private void Apply(MediaSessionInfo info)
    {
        if (_disposed)
            return;

        _infoCenter.NowPlaying = new MPNowPlayingInfo
        {
            Title = info.Title,
            Artist = info.Artist,
            PlaybackDuration = info.DurationSeconds,
            ElapsedPlaybackTime = Math.Max(0, info.PositionSeconds),
            DefaultPlaybackRate = 1.0,
            PlaybackRate = info.IsPlaying && !info.IsBuffering ? 1.0 : 0.0,
            MediaType = MPNowPlayingInfoMediaType.Audio,
            Artwork = _artwork,
        };
    }

    private void UpdateArtwork(string? url)
    {
        if (string.Equals(url, _artworkUrl, StringComparison.Ordinal))
            return;

        _artworkUrl = url;
        _artworkCancellation?.Cancel();
        _artworkCancellation?.Dispose();
        _artworkCancellation = null;

        if (string.IsNullOrWhiteSpace(url))
        {
            SetArtwork(null, null);
            return;
        }

        var cancellation = new CancellationTokenSource();
        _artworkCancellation = cancellation;
        _ = LoadArtworkAsync(url, cancellation.Token);
    }

    private async Task LoadArtworkAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await Http.GetByteArrayAsync(url, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_disposed || cancellationToken.IsCancellationRequested ||
                    !string.Equals(url, _artworkUrl, StringComparison.Ordinal))
                {
                    return;
                }

                using var data = NSData.FromArray(bytes);
                var image = UIImage.LoadFromData(data);
                if (image is null)
                    return;

                var artwork = new MPMediaItemArtwork(image.Size, _ => image);
                SetArtwork(image, artwork);

                if (_lastInfo is { } info)
                    Apply(info);
            });
        }
        catch (OperationCanceledException)
        {
            // A newer episode replaced this artwork request.
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not load iOS now-playing artwork");
        }
    }

    private void SetArtwork(UIImage? image, MPMediaItemArtwork? artwork)
    {
        _artwork = artwork;
        _artworkImage?.Dispose();
        _artworkImage = image;
    }

    private void Register(
        MPRemoteCommand command,
        Func<MPRemoteCommandEvent, MPRemoteCommandHandlerStatus> handler)
    {
        command.Enabled = true;
        var target = command.AddTarget(handler);
        if (target is not null)
            _targets.Add((command, target));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _artworkCancellation?.Cancel();
        _artworkCancellation?.Dispose();
        _artworkCancellation = null;

        foreach (var (command, target) in _targets)
        {
            command.RemoveTarget(target);
            target.Dispose();
        }
        _targets.Clear();

        SetArtwork(null, null);
    }
}
