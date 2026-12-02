using System.Collections.Specialized;
using Android.App;
using Android.Content.PM;
using AndroidX.Media3.Session;
using Ohrbob.App.Services.Media;
using Ohrbob.App.ViewModels;

namespace Ohrbob.App.Android.Media;

[Service(
    Exported = true,
    ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
[IntentFilter(new[]
{
    "androidx.media3.session.MediaLibraryService",
    "android.media.browse.MediaBrowserService"
})]
public sealed class Media3LibraryService : MediaLibraryService
{
    public override void OnCreate()
    {
        base.OnCreate();

        var host = Media3SessionHost.EnsureCreated(this);
        var viewModel = App.SharedViewModel ??= new MainViewModel();
        App.SharedMediaSession ??= new MediaSessionCoordinator(viewModel, host.Service);

        viewModel.Stations.CollectionChanged += OnStationsChanged;
    }

    public override MediaLibraryService.MediaLibrarySession? OnGetSessionFromMediaLibraryService(
        MediaSession.ControllerInfo? controllerInfo)
        => Media3SessionHost.EnsureCreated(this).Session;

    public override MediaSession? OnGetSession(MediaSession.ControllerInfo? controllerInfo)
        => Media3SessionHost.EnsureCreated(this).Session;

    public override void OnDestroy()
    {
        if (App.SharedViewModel is { } viewModel)
            viewModel.Stations.CollectionChanged -= OnStationsChanged;

        base.OnDestroy();
    }

    private void OnStationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        var count = App.SharedViewModel?.Stations.Count ?? 0;
        Media3SessionHost.EnsureCreated(this)
            .Session
            .NotifyChildrenChanged(Media3LibraryMapper.RootId, count, null);
    }
}
