using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Android.Content;
using Android.OS;
using AndroidX.Concurrent.Futures;
using AndroidX.Media3.Common;
using AndroidX.Media3.Session;
using Avalonia.Threading;
using Google.Common.Util.Concurrent;
using Java.Util;
using Ohrbob.App;
using Ohrbob.App.Models;
using Ohrbob.App.ViewModels;
using LibraryParams = AndroidX.Media3.Session.MediaLibraryService.LibraryParams;
using LibraryResult = AndroidX.Media3.Session.LibraryResult;
using MediaLibrarySession = AndroidX.Media3.Session.MediaLibraryService.MediaLibrarySession;

namespace Ohrbob.App.Android.Media;

internal sealed class Media3LibraryCallback : Java.Lang.Object, MediaLibrarySession.ICallback
{
    private bool _retryingConnection;

    public IListenableFuture? OnGetLibraryRoot(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        LibraryParams? @params)
    {
        return Future(LibraryResult.OfItem(Media3LibraryMapper.BuildRoot(), null));
    }

    public IListenableFuture? OnGetChildren(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? parentId,
        int page,
        int pageSize,
        LibraryParams? @params)
    {
        if (parentId != Media3LibraryMapper.RootId)
            return Future(LibraryResult.OfItemList(new List<MediaItem>(), null));

        var viewModel = App.SharedViewModel;
        if (viewModel is null || !HasConnection())
            return Future(LibraryResult.OfItemList(
                new List<MediaItem> { Media3LibraryMapper.BuildSetupRequired() }, null));

        if (viewModel.Stations.Count == 0)
        {
            RetryOnce(viewModel);
            return Future(LibraryResult.OfItemList(
                new List<MediaItem> { Media3LibraryMapper.BuildLoading() }, null));
        }

        var items = viewModel.Stations
            .Where(station => station.Station?.Id is not null)
            .Select(Media3LibraryMapper.BuildStation)
            .ToList();

        return Future(LibraryResult.OfItemList(items, null));
    }

    public IListenableFuture? OnGetItem(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? mediaId)
    {
        if (mediaId == Media3LibraryMapper.RootId)
            return Future(LibraryResult.OfItem(Media3LibraryMapper.BuildRoot(), null));
        if (mediaId == Media3LibraryMapper.SetupRequiredId)
            return Future(LibraryResult.OfItem(Media3LibraryMapper.BuildSetupRequired(), null));
        if (mediaId == Media3LibraryMapper.LoadingId)
            return Future(LibraryResult.OfItem(Media3LibraryMapper.BuildLoading(), null));

        var viewModel = App.SharedViewModel;
        var station = viewModel?.Stations.FirstOrDefault(s =>
            string.Equals(s.Station?.Id, mediaId, StringComparison.Ordinal));
        return Future(station is null
            ? LibraryResult.OfItem(Media3LibraryMapper.BuildLoading(), null)
            : LibraryResult.OfItem(Media3LibraryMapper.BuildStation(station), null));
    }

    public IListenableFuture? OnSetMediaItems(
        MediaSession? mediaSession,
        MediaSession.ControllerInfo? controller,
        IList<MediaItem>? mediaItems,
        int startIndex,
        long startPositionMs)
        => ResolveItems(mediaItems, setItems: true, startIndex, startPositionMs);

    public IListenableFuture? OnAddMediaItems(
        MediaSession? mediaSession,
        MediaSession.ControllerInfo? controller,
        IList<MediaItem>? mediaItems)
        => ResolveItems(mediaItems, setItems: false, 0, 0);

    public IListenableFuture? OnSearch(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? query,
        LibraryParams? @params)
        => Future(LibraryResult.OfItemList(new List<MediaItem>(), null));

    public IListenableFuture? OnGetSearchResult(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? query,
        int page,
        int pageSize,
        LibraryParams? @params)
        => Future(LibraryResult.OfItemList(new List<MediaItem>(), null));

    public IListenableFuture? OnSubscribe(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? parentId,
        LibraryParams? @params)
        => Future(LibraryResult.OfVoid(null));

    public IListenableFuture? OnUnsubscribe(
        MediaLibrarySession? session,
        MediaSession.ControllerInfo? browser,
        string? parentId)
        => Future(LibraryResult.OfVoid(null));

    public MediaSession.ConnectionResult? OnConnect(
        MediaSession? session,
        MediaSession.ControllerInfo? controller)
        => new MediaSession.ConnectionResult.AcceptedResultBuilder(session).Build();

    public IListenableFuture? OnConnectAsync(
        MediaSession? session,
        MediaSession.ControllerInfo? controller)
        => Future(OnConnect(session, controller));

    public IListenableFuture? OnCustomCommand(
        MediaSession? session,
        MediaSession.ControllerInfo? controller,
        SessionCommand? customCommand,
        Bundle? args)
        => Future(new SessionResult(SessionResult.ResultErrorNotSupported));

    public IListenableFuture? OnCustomCommand(
        MediaSession? session,
        MediaSession.ControllerInfo? controller,
        SessionCommand? customCommand,
        Bundle? args,
        MediaSession.IProgressReporter? progressReporter)
        => Future(new SessionResult(SessionResult.ResultErrorNotSupported));

    public void OnDisconnected(MediaSession? session, MediaSession.ControllerInfo? controller)
    {
    }

    public bool OnMediaButtonEvent(
        MediaSession? session,
        MediaSession.ControllerInfo? controllerInfo,
        Intent? intent)
        => false;

    public IListenableFuture? OnPlaybackResumption(
        MediaSession? mediaSession,
        MediaSession.ControllerInfo? controller)
        => FutureForItems(Array.Empty<MediaItem>());

    public IListenableFuture? OnPlaybackResumption(
        MediaSession? mediaSession,
        MediaSession.ControllerInfo? controller,
        bool isForPlayback)
        => FutureForItems(Array.Empty<MediaItem>());

    public int OnPlayerCommandRequest(
        MediaSession? session,
        MediaSession.ControllerInfo? controller,
        int playerCommand)
        => SessionResult.ResultSuccess;

    public void OnPlayerInteractionFinished(
        MediaSession? session,
        MediaSession.ControllerInfo? controllerInfo,
        PlayerCommands? playerCommands)
    {
    }

    public void OnPostConnect(MediaSession? session, MediaSession.ControllerInfo? controller)
    {
    }

    public IListenableFuture? OnSetRating(
        MediaSession? session,
        MediaSession.ControllerInfo? controller,
        Rating? rating)
        => Future(new SessionResult(SessionResult.ResultErrorNotSupported));

    public IListenableFuture? OnSetRating(
        MediaSession? session,
        MediaSession.ControllerInfo? controller,
        string? mediaId,
        Rating? rating)
        => Future(new SessionResult(SessionResult.ResultErrorNotSupported));

    private IListenableFuture ResolveItems(
        IList<MediaItem>? mediaItems, bool setItems, int startIndex, long startPositionMs)
    {
        var future = ResolvableFuture.Create()!;
        _ = ResolveItemsAsync(mediaItems, future, setItems, startIndex, startPositionMs);
        return future;
    }

    private async Task ResolveItemsAsync(
        IList<MediaItem>? mediaItems,
        ResolvableFuture future,
        bool setItems,
        int startIndex,
        long startPositionMs)
    {
        try
        {
            var resolved = new List<MediaItem>();
            var resolvedStartIndex = startIndex;
            var resolvedStartPositionMs = startPositionMs;
            if (mediaItems is not null)
            {
                foreach (var item in mediaItems)
                {
                    var mediaId = item.MediaId;
                    var viewModel = App.SharedViewModel;
                    if (!string.IsNullOrEmpty(mediaId) && viewModel is not null)
                    {
                        var request = await Dispatcher.UIThread.InvokeAsync(
                            () => viewModel.OpenStationForExternalPlaybackAsync(mediaId));
                        if (request is not null)
                        {
                            resolved.Add(Media3LibraryMapper.BuildStream(request));
                            resolvedStartIndex = 0;
                            resolvedStartPositionMs = request.PositionSeconds * 1000L;
                            Media3SessionHost.Current?.AudioPlayer.AdoptExternalItem(request.StreamUri);
                            continue;
                        }
                    }

                    resolved.Add(item);
                }
            }

            if (setItems)
            {
                future.Set(new MediaSession.MediaItemsWithStartPosition(
                    resolved,
                    resolved.Count == 0 ? 0 : resolvedStartIndex,
                    resolvedStartPositionMs));
            }
            else
            {
                future.Set(ToJavaList(resolved));
            }
        }
        catch (Exception)
        {
            if (setItems)
                future.Set(new MediaSession.MediaItemsWithStartPosition(new List<MediaItem>(), 0, 0));
            else
                future.Set(new Java.Util.ArrayList());
        }
    }

    private static Java.Util.ArrayList ToJavaList(IEnumerable<MediaItem> items)
    {
        var list = new Java.Util.ArrayList();
        foreach (var item in items)
            list.Add(item);
        return list;
    }

    private void RetryOnce(MainViewModel viewModel)
    {
        if (_retryingConnection || string.IsNullOrWhiteSpace(viewModel.ConnectionErrorMessage))
            return;

        _retryingConnection = true;
        _ = viewModel.RetryConnectionAsync();
    }

    private static bool HasConnection()
    {
        var config = new Ohrbob.App.Services.ConfigService();
        return !string.IsNullOrEmpty(config.ServerUrl) && !string.IsNullOrEmpty(config.StreamToken);
    }

    private static IListenableFuture Future(Java.Lang.Object? value)
    {
        var future = ResolvableFuture.Create()!;
        future.Set(value);
        return future;
    }

    private static IListenableFuture FutureForItems(IEnumerable<MediaItem> items)
    {
        var list = new Java.Util.ArrayList();
        foreach (var item in items)
            list.Add(item);
        return Future(list);
    }
}
