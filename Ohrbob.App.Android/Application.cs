using Android.App;
using Android.Runtime;
using Avalonia;
using Avalonia.Android;
using Ohrbob.App.Android.Media;
using Ohrbob.App.Android.Services;
using Ohrbob.App.Services;
using Ohrbob.App.Services.Media;

namespace Ohrbob.App.Android
{
    [Application]
    public class Application : AvaloniaAndroidApplication<App>
    {
        protected Application(nint javaReference, JniHandleOwnership transfer) : base(javaReference, transfer)
        {
        }

        public override void OnCreate()
        {
            Ohrbob.App.Services.QrScannerProvider.Current = new AndroidQrScanner(this);
            NetworkMonitorProvider.Current = new AndroidNetworkMonitor(this);

            // Register the Android media session before Avalonia builds the app.
            // base.OnCreate() runs Avalonia's initialization, which constructs the
            // app and wires up whatever MediaSessionHost.Factory returns — so the
            // factory must be set first, otherwise the media session is never
            // created and nothing shows on the lock screen / in notifications.
            // Android Auto may already have created the session while starting the
            // media library service; reuse it so both sides share one session.
            var media3 = Media3SessionHost.EnsureCreated(this);
            AudioPlayerHost.Factory = () => media3.AudioPlayer;
            MediaSessionHost.Factory = () => media3.Service;

            // Audio focus lets Android interrupt playback for incoming calls.
            AudioFocusHost.Factory = viewModel => new Media.AndroidAudioFocus(this, viewModel);

            base.OnCreate();
        }

        protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        {
            return base.CustomizeAppBuilder(builder)
            .WithInterFont();
        }
    }
}

