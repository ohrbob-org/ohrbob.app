using Android.App;
using System.Collections.Generic;
using System;
using Android.Content;
using AndroidX.Core.Content;
using AndroidX.Media3.Common;
using AndroidX.Media3.ExoPlayer;
using AndroidX.Media3.Session;
using MediaLibrarySession = AndroidX.Media3.Session.MediaLibraryService.MediaLibrarySession;
using Avalonia.Threading;
using Ohrbob.App.Services;
using Ohrbob.App.Services.Media;
using Ohrbob.App.ViewModels;

namespace Ohrbob.App.Android.Media;

/// <summary>
/// Process-wide owner of the ExoPlayer instance, the Media3 library session and
/// the shared media-session adapter. Both the app UI and Android Auto use it.
/// </summary>
internal sealed class Media3SessionHost
{
    private static readonly object Gate = new();
    private static Media3SessionHost? _instance;

    public static Media3SessionHost? Current => _instance;

    private readonly IExoPlayer _player;

    private Media3SessionHost(Context context)
    {
        var attributes = new AudioAttributes.Builder()
            .SetUsage(C.UsageMedia)
            .SetContentType(C.AudioContentTypeMusic)
            .Build();

        _player = new ExoPlayerBuilder(context)
            .SetAudioAttributes(attributes, false)
            .SetHandleAudioBecomingNoisy(true)
            .Build() ?? throw new InvalidOperationException("Could not create ExoPlayer");

        var bridge = new Media3PlayerBridge(
            _player,
            () => Dispatch(vm => vm.SkipToNextCommand.Execute(null)),
            () => Dispatch(vm => vm.SkipToPreviousCommand.Execute(null)),
            delta => Dispatch(vm => vm.PositionSeconds = Math.Max(0, vm.PositionSeconds + delta)));

        var sessionIntent = new Intent(context, typeof(MainActivity));
        sessionIntent.SetFlags(global::Android.Content.ActivityFlags.SingleTop |
                               global::Android.Content.ActivityFlags.ClearTop);
        var sessionActivity = PendingIntent.GetActivity(
            context, 0, sessionIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var session = new MediaLibrarySession.Builder(context, bridge, new Media3LibraryCallback())
            .SetSessionActivity(sessionActivity)
            .SetMediaButtonPreferences(BuildMediaButtons())
            .Build() ?? throw new InvalidOperationException("Could not create the Media3 session");

        AudioPlayer = new ExoPlayerAudioPlayer(_player)
        {
            PlaybackStarting = () => EnsureServiceStarted(context)
        };
        Session = session;
        Service = new Media3MediaSession(session, UpdateNowPlaying);
    }

    public ExoPlayerAudioPlayer AudioPlayer { get; }

    public MediaLibrarySession Session { get; }

    public Media3MediaSession Service { get; }

    public static Media3SessionHost EnsureCreated(Context context)
    {
        lock (Gate)
        {
            return _instance ??= new Media3SessionHost(context);
        }
    }

    public void EnsureServiceStarted(Context context)
    {
        try
        {
            ContextCompat.StartForegroundService(context, new Intent(context, typeof(Media3LibraryService)));
        }
        catch (Exception)
        {
            // The service is best effort; playback itself must keep working.
        }
    }

    public void UpdateNowPlaying(MediaSessionInfo info)
    {
        var current = _player.CurrentMediaItem;
        if (current is null)
            return;

        var metadataBuilder = new MediaMetadata.Builder()
            .SetTitle(new Java.Lang.String(info.Title))
            .SetArtist(new Java.Lang.String(info.Artist));

        if (!string.IsNullOrEmpty(info.CoverUrl))
            metadataBuilder.SetArtworkUri(global::Android.Net.Uri.Parse(info.CoverUrl));

        if (info.DurationSeconds > 0)
            metadataBuilder.SetDurationMs(Java.Lang.Long.ValueOf(info.DurationSeconds * 1000L));

        var metadata = metadataBuilder.Build();
        var updated = current.BuildUpon()
            ?.SetMediaMetadata(metadata)
            .Build();

        if (updated is not null)
            _player.ReplaceMediaItem(0, updated);
    }

    private static void Dispatch(Action<MainViewModel> action)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var viewModel = App.SharedViewModel;
            if (viewModel is not null)
                action(viewModel);
        });
    }

    private static IList<CommandButton> BuildMediaButtons()
    {
        return new List<CommandButton>
        {
            BuildButton(BasePlayer.InterfaceConsts.CommandSeekToPrevious,
                Resource.Drawable.ic_media_skip_previous, "Previous", CommandButton.SlotBack),
            BuildButton(BasePlayer.InterfaceConsts.CommandSeekBack,
                Resource.Drawable.ic_media_seek_back, "Seek back", CommandButton.SlotBackSecondary),
            BuildButton(BasePlayer.InterfaceConsts.CommandSeekForward,
                Resource.Drawable.ic_media_seek_forward, "Seek forward", CommandButton.SlotForwardSecondary),
            BuildButton(BasePlayer.InterfaceConsts.CommandSeekToNext,
                Resource.Drawable.ic_media_skip_next, "Next", CommandButton.SlotForward)
        };
    }

    private static CommandButton? BuildButton(int command, int iconResId, string name, int slot)
        => new CommandButton.Builder()
            .SetPlayerCommand(command)
            .SetIconResId(iconResId)
            .SetDisplayName(name)
            .SetSlots(slot)
            .Build();
}
