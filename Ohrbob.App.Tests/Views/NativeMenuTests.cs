using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using NUnit.Framework;
using Ohrbob.App.Models;
using Ohrbob.App.Services;
using Ohrbob.App.Tests.ViewModels;
using Ohrbob.App.ViewModels;
using Ohrbob.App.Views;

namespace Ohrbob.App.Tests.Views;

[TestFixture]
public class NativeMenuTests
{
    private sealed class EmptyHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? "";
            var body = path.EndsWith("/stream/status") ? "{}" : "[]";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            });
        }
    }

    private static NativeMenuItem Item(NativeMenu menu, string header) =>
        menu.Items.OfType<NativeMenuItem>().Single(item => item.Header == header);

    [AvaloniaTest]
    public void MainWindow_PopulatesTheMacOsMenuBar()
    {
        var window = new MainWindow { DataContext = new MainViewModel() };
        window.Show();

        var menu = NativeMenu.GetMenu(window);
        Assert.That(menu, Is.Not.Null);

        var headers = menu!.Items.OfType<NativeMenuItem>()
            .Select(item => item.Header)
            .ToArray();
        Assert.That(headers, Is.EqualTo(new[]
        {
            "File", "Edit", "Playback", "View", "Window", "Help",
        }));

        window.Close();
    }

    [AvaloniaTest]
    public void PlaybackMenu_UsesTheWindowCommandsAndShortcuts()
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        var playback = Item(NativeMenu.GetMenu(window)!, "Playback").Menu!;

        Assert.That(Item(playback, "Play/Pause").Command, Is.SameAs(vm.TogglePlayCommand));
        Assert.That(Item(playback, "Next Episode").Command, Is.SameAs(vm.SkipToNextCommand));
        Assert.That(Item(playback, "Previous Episode").Command, Is.SameAs(vm.SkipToPreviousCommand));
        Assert.That(Item(playback, "Play/Pause").Gesture,
            Is.EqualTo(new KeyGesture(Key.P, KeyModifiers.Meta)));

        window.Close();
    }

    [AvaloniaTest]
    public void PlaybackMenu_IsGreyedOutUntilAStationIsSelected()
    {
        var configPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var offlinePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "offline.json");
        var config = new ConfigService(configPath);
        var vm = new MainViewModel(config, new OhrbobClient(config, new EmptyHttpHandler()),
            null, new TestAudioPlayer(), action => action(),
            offlineState: new OfflineStateService(offlinePath));
        config.Save("https://example.com", "token");
        vm.IsConnected = true;

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            var playback = Item(NativeMenu.GetMenu(window)!, "Playback").Menu!;
            var transport = new[]
            {
                "Play/Pause", "Next Episode", "Previous Episode",
                "Back 15 Seconds", "Forward 30 Seconds", "Up Next",
            };

            foreach (var header in transport)
                Assert.That(Item(playback, header).IsEnabled, Is.False,
                    $"{header} must be greyed out on the station grid");

            vm.SelectedStation = new StationWithFeedsDto
            {
                Station = new Station { Id = "s1", Name = "One" },
            };

            foreach (var header in transport)
                Assert.That(Item(playback, header).IsEnabled, Is.True,
                    $"{header} must become available with a station");

            vm.IsConnected = false;

            foreach (var header in transport)
                Assert.That(Item(playback, header).IsEnabled, Is.False,
                    $"{header} must be greyed out after disconnecting");
        }
        finally
        {
            window.Close();
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [AvaloniaTest]
    public void FileAndHelpMenus_BindToTheViewModelsNavigationCommands()
    {
        var vm = new MainViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        var menu = NativeMenu.GetMenu(window)!;
        var file = Item(menu, "File").Menu!;
        var help = Item(menu, "Help").Menu!;

        Assert.That(Item(file, "Connect with ohrbob.org…").Command,
            Is.SameAs(vm.OpenHostedConnectPageCommand));
        Assert.That(Item(file, "Refresh Stations").Command,
            Is.SameAs(vm.RefreshAllCommand));
        Assert.That(Item(file, "Close Window").HasClickHandlers, Is.True);
        Assert.That(Item(help, "Ohrbob Website").Command,
            Is.SameAs(vm.OpenLearnMoreCommand));

        window.Close();
    }

    [AvaloniaTest]
    public void EditMenu_OffersTheStandardTextCommands()
    {
        var window = new MainWindow { DataContext = new MainViewModel() };
        window.Show();

        var edit = Item(NativeMenu.GetMenu(window)!, "Edit").Menu!;
        foreach (var header in new[] { "Undo", "Redo", "Cut", "Copy", "Paste", "Select All" })
            Assert.That(Item(edit, header).HasClickHandlers, Is.True, header);

        window.Close();
    }

    [AvaloniaTest]
    public void FileAndViewMenus_FollowTheConnectionAndNavigationState()
    {
        var configPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var vm = new MainViewModel(new ConfigService(configPath), null,
            offlineState: new OfflineStateService(
                Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "offline.json")));
        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            var menu = NativeMenu.GetMenu(window)!;
            var file = Item(menu, "File").Menu!;
            var view = Item(menu, "View").Menu!;

            Assert.That(Item(file, "Connect with ohrbob.org…").IsVisible, Is.True);
            Assert.That(Item(file, "Refresh Stations").IsVisible, Is.False);
            Assert.That(Item(file, "Disconnect").IsVisible, Is.False);
            Assert.That(Item(view, "Playlist").IsEnabled, Is.False);

            vm.IsConnected = true;
            vm.IsNowPlayingOpen = true;

            Assert.That(Item(file, "Connect with ohrbob.org…").IsVisible, Is.False);
            Assert.That(Item(file, "Refresh Stations").IsVisible, Is.True);
            Assert.That(Item(file, "Disconnect").IsVisible, Is.True);
            Assert.That(Item(view, "Playlist").IsEnabled, Is.True);
        }
        finally
        {
            window.Close();
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [AvaloniaTest]
    public void ApplicationMenu_ReplacesTheDefaultAvaloniaAboutItem()
    {
        var app = Application.Current;
        Assert.That(app, Is.Not.Null);

        var menu = NativeMenu.GetMenu(app!);
        Assert.That(menu, Is.Not.Null);

        var headers = menu!.Items.OfType<NativeMenuItem>()
            .Select(item => item.Header)
            .ToArray();
        Assert.That(headers, Does.Contain("About Ohrbob"));
        Assert.That(headers, Does.Not.Contain("About Avalonia"));
        Assert.That(Item(menu, "Station Settings…").Gesture,
            Is.EqualTo(new KeyGesture(Key.OemComma, KeyModifiers.Meta)));
    }

    [AvaloniaTest]
    public void ApplicationMenu_BindsCommandsToTheApplicationDataContext()
    {
        var app = Application.Current!;
        var previous = app.DataContext;
        var configPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        var config = new ConfigService(configPath);
        var vm = new MainViewModel(config, new OhrbobClient(config, new EmptyHttpHandler()),
            null, new TestAudioPlayer(), action => action());

        try
        {
            app.DataContext = vm;

            var menu = NativeMenu.GetMenu(app)!;
            Assert.That(Item(menu, "Station Settings…").Command,
                Is.SameAs(vm.OpenSettingsCommand));
            Assert.That(Item(menu, "Manage Profile…").Command,
                Is.SameAs(vm.OpenProfileSettingsCommand));

            Assert.That(Item(menu, "Manage Profile…").IsEnabled, Is.False);
            Assert.That(Item(menu, "Station Settings…").IsEnabled, Is.False);

            vm.IsConnected = true;

            Assert.That(Item(menu, "Manage Profile…").IsEnabled, Is.True);
            Assert.That(Item(menu, "Station Settings…").IsEnabled, Is.False,
                "settings need an active station, not just a connection");
        }
        finally
        {
            app.DataContext = previous;
            if (File.Exists(configPath)) File.Delete(configPath);
        }
    }

    [AvaloniaTest]
    public void AboutWindow_ShowsTheVersionAndTheLogo()
    {
        var vm = new MainViewModel();
        var window = new AboutWindow { DataContext = vm };
        window.Show();

        Assert.That(window.FindControl<TextBlock>("VersionText")!.Text, Is.EqualTo(vm.AppVersionLabel));
        Assert.That(window.Title, Is.EqualTo("About Ohrbob"));

        window.Close();
    }
}
