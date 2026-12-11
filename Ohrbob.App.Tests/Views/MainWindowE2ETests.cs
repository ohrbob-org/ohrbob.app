using System;
using System.IO;
using System.Threading.Tasks;
using System.Net.Http;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Layout;
using NUnit.Framework;
using Ohrbob.App.Services;
using Ohrbob.App.ViewModels;
using Ohrbob.App.Views;

namespace Ohrbob.App.Tests.Views;

[TestFixture]
public class MainWindowE2ETests
{
    private string _tempConfigPath = null!;
    private string _tempOfflinePath = null!;

    [SetUp]
    public void SetUp()
    {
        _tempConfigPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString() + ".json");
        _tempOfflinePath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "offline.json");
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var path in new[] { _tempConfigPath, _tempOfflinePath })
        {
            if (!File.Exists(path)) continue;
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }

    private class FakeHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, System.Threading.CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            var path = request.RequestUri?.AbsolutePath ?? "";
            
            if (path.EndsWith("/stream/stations"))
            {
                response.Content = new StringContent("[]", System.Text.Encoding.UTF8, "application/json");
            }
            else if (path.EndsWith("/stream/status"))
            {
                response.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            }
            else
            {
                response.Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json");
            }
            
            return Task.FromResult(response);
        }
    }

    [AvaloniaTest]
    public void MainWindow_OnLaunch_WhenNotConnected_ShowsOnboardingScreen()
    {
        var configService = new ConfigService(_tempConfigPath);
        var client = new OhrbobClient(configService, new FakeHttpMessageHandler());
        var vm = new MainViewModel(configService, client, offlineState: new OfflineStateService(_tempOfflinePath));

        var window = new MainWindow
        {
            DataContext = vm
        };

        Assert.That(vm.IsConnected, Is.False);
    }

    // macOS draws a transparent titlebar when the client area is extended, so
    // the app paints the background behind the traffic lights instead of
    // showing a separate band. Other platforms keep their native decorations.
    [AvaloniaTest]
    public void MainWindow_ExtendsContentIntoTheTitleBarOnMacOSOnly()
    {
        var window = new MainWindow();

        Assert.That(window.ExtendClientAreaToDecorationsHint, Is.EqualTo(OperatingSystem.IsMacOS()));
        Assert.That(window.WindowDecorations, Is.EqualTo(Avalonia.Controls.WindowDecorations.Full),
            "extending must keep the native traffic lights, not remove the window chrome");

        var titleBar = window.FindControl<Border>("MacTitleBar");
        Assert.That(titleBar, Is.Not.Null,
            "the extended client area needs an explicit titlebar drag surface");
        Assert.That(titleBar!.IsVisible, Is.EqualTo(OperatingSystem.IsMacOS()));
        Assert.That(WindowDecorationProperties.GetElementRole(titleBar),
            Is.EqualTo(WindowDecorationsElementRole.TitleBar),
            "the top strip must be registered as a titlebar for window dragging");
        Assert.That(titleBar.VerticalAlignment, Is.EqualTo(VerticalAlignment.Top));
    }

    [AvaloniaTest]
    public async Task MainWindow_ConnectCommand_SavesConfigAndSetsConnected()
    {
        var configService = new ConfigService(_tempConfigPath);
        var client = new OhrbobClient(configService, new FakeHttpMessageHandler());
        var vm = new MainViewModel(configService, client, offlineState: new OfflineStateService(_tempOfflinePath));

        var window = new MainWindow
        {
            DataContext = vm
        };

        vm.ServerUrlInput = "https://example.com/ohrbob";
        vm.TokenInput = "my-secret-token";

        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.That(vm.IsConnected, Is.True);
        Assert.That(configService.ServerUrl, Is.EqualTo("https://example.com/ohrbob"));
        Assert.That(configService.StreamToken, Is.EqualTo("my-secret-token"));
    }
}
