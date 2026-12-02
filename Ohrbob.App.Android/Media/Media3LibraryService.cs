using Android.App;
using Android.Content.PM;
using AndroidX.Media3.Session;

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
    public override MediaLibraryService.MediaLibrarySession? OnGetSessionFromMediaLibraryService(MediaSession.ControllerInfo? controllerInfo)
        => Media3SessionHost.EnsureCreated(this).Session;

    public override MediaSession? OnGetSession(MediaSession.ControllerInfo? controllerInfo)
        => Media3SessionHost.EnsureCreated(this).Session;
}
