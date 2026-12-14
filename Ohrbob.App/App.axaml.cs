using System;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Ohrbob.App.Services;
using Ohrbob.App.Services.Media;
using Ohrbob.App.ViewModels;
using Ohrbob.App.Views;
using Serilog;

namespace Ohrbob.App;

public partial class App : Application
{
    private MediaSessionCoordinator? _mediaSession;
    private IDisposable? _audioFocus;

    public static MainViewModel? SharedViewModel { get; set; }

    public static MediaSessionCoordinator? SharedMediaSession { get; set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        Log.Information("Application framework initialization completed ({Lifetime})", ApplicationLifetime?.GetType().Name);
        var viewModel = SharedViewModel ??= new MainViewModel();
        Log.Information("View model constructed");

        // The application menu (App.axaml) binds to the same view model as the
        // window, so its commands and IsEnabled state stay in sync.
        DataContext = viewModel;

        if (_mediaSession == null)
        {
            AttachMediaSession(viewModel);
        }

        if (_audioFocus == null)
        {
            AttachAudioFocus(viewModel);
        }

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AttachMacOsUriActivation();
            desktop.MainWindow = new MainWindow
            {
                DataContext = viewModel,
            };
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleViewPlatform)
        {
            singleViewPlatform.MainView = new MainView
            {
                DataContext = viewModel,
            };
            Log.Information("Main view attached");
        }

        base.OnFrameworkInitializationCompleted();
        Log.Information("Application initialization finished");
    }

    private void OnAboutClick(object? sender, EventArgs e)
    {
        var about = new AboutWindow { DataContext = SharedViewModel };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } owner })
        {
            _ = about.ShowDialog(owner);
        }
        else
        {
            about.Show();
        }
    }

    /// <summary>
    /// On macOS a registered <c>ohrbob://</c> link arrives as an Apple Event
    /// rather than on <c>argv</c>, so subscribe to the platform's activatable
    /// lifetime and forward the link to <see cref="DeepLinkRouter"/>. Guarded to
    /// macOS: Linux/Windows use the argv path in the desktop head, and the
    /// mobile heads have their own delegates.
    /// </summary>
    private void AttachMacOsUriActivation()
    {
        if (!OperatingSystem.IsMacOS() ||
            this.TryGetFeature<IActivatableLifetime>() is not { } activatable)
        {
            return;
        }

        MacOsUriActivation.Subscribe(activatable);
    }

    /// <summary>
    /// Connects the view model to the platform's OS media session (Android media
    /// session/notification, Linux MPRIS), if the platform registered one.
    /// </summary>
    private void AttachMediaSession(MainViewModel viewModel)
    {
        var factory = MediaSessionHost.Factory;
        if (factory == null)
        {
            return;
        }

        try
        {
            _mediaSession = SharedMediaSession ??= new MediaSessionCoordinator(viewModel, factory());
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to attach the OS media session");
        }
    }

    /// <summary>
    /// Connects the view model to the platform's audio-focus / interruption handler
    /// (Android audio focus, so calls pause playback), if the platform registered one.
    /// </summary>
    private void AttachAudioFocus(MainViewModel viewModel)
    {
        var factory = AudioFocusHost.Factory;
        if (factory == null)
        {
            return;
        }

        try
        {
            _audioFocus = factory(viewModel);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to attach audio focus handling");
        }
    }
}
