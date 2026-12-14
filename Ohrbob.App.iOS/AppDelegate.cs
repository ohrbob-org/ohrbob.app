using System;
using AVFoundation;
using Foundation;
using UIKit;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.iOS;
using Avalonia.Media;
using Ohrbob.App.Services;
using Serilog;

namespace Ohrbob.App.iOS;

// The UIApplicationDelegate for the application. This class is responsible for launching the 
// User Interface of the application, as well as listening (and optionally responding) to 
// application events from iOS.
[Register("AppDelegate")]
#pragma warning disable CA1711 // Identifiers should not have incorrect suffix
public partial class AppDelegate : AvaloniaAppDelegate<App>
#pragma warning restore CA1711 // Identifiers should not have incorrect suffix
{
    public AppDelegate()
    {
        Log.Information("AppDelegate created");
#pragma warning disable IL2026, IL2059 // Native is internal to SoundFlow but must be initialized eagerly.
        // SoundFlow registers its DllImport resolver in this static constructor.
        // Mono AOT does not run it before the first P/Invoke on device, so run it
        // explicitly before any playback can touch the native library.
        var soundFlowNative = typeof(SoundFlow.Backends.MiniAudio.MiniAudioEngine).Assembly
            .GetType("SoundFlow.Backends.MiniAudio.Native", throwOnError: true)!;
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(soundFlowNative.TypeHandle);
#pragma warning restore IL2026, IL2059
        ConfigureAudioSession();
        NetworkMonitorProvider.Current = new AppleNetworkMonitor();
        QrScannerProvider.Current = new IosQrScanner();

        // Avalonia funnels deep links from both the app-delegate callback
        // (`application:openURL:options:`) and the iOS 13+ scene callback
        // (`scene:openURLContexts:`) into this single event, so subscribing
        // here covers cold and warm starts without needing the (non-virtual)
        // OpenUrl override on AvaloniaAppDelegate.
        ((IAvaloniaAppDelegate)this).Activated += OnActivated;
    }

    /// <summary>
    /// The default audio session category is silenced by the ring switch and
    /// does not keep playback alive in the background. Playback is a media
    /// app, so opt into the Playback category and activate the session.
    /// </summary>
    private static void ConfigureAudioSession()
    {
        try
        {
            var session = AVAudioSession.SharedInstance();
            var error = session.SetCategory(AVAudioSessionCategory.Playback);
            if (error is not null)
                Log.Warning("Could not set audio session category: {Message}", error.LocalizedDescription);

            error = session.SetActive(true);
            if (error is not null)
                Log.Warning("Could not activate audio session: {Message}", error.LocalizedDescription);
            else
                Log.Information("Audio session configured for playback");
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not configure audio session");
        }
    }

    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
    {
        return base.CustomizeAppBuilder(builder)
            .WithInterFont();
    }

    private static void OnActivated(object? sender, ActivatedEventArgs e)
    {
        if (e is ProtocolActivatedEventArgs { Uri: { } uri })
        {
            // ohrbob://... arrives as an absolute URI. On a cold start the view
            // model may not have subscribed to DeepLinkRouter yet; the router
            // holds the URI as pending until it does.
            DeepLinkRouter.Publish(uri.AbsoluteUri);
        }
    }
}
