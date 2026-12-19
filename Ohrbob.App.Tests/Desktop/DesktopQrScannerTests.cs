using System.Threading;
using System.Threading.Tasks;
using Avalonia.Headless.NUnit;
using Avalonia.Threading;
using NUnit.Framework;
using Ohrbob.App.Desktop;

namespace Ohrbob.App.Tests.Desktop;

[TestFixture]
public class DesktopQrScannerTests
{
    private sealed class FakeCameraAccess : ICameraAccess
    {
        private readonly Task<bool> _result;

        public FakeCameraAccess(Task<bool> result) => _result = result;

        public int Calls { get; private set; }

        public Task<bool> EnsureAccessAsync(CancellationToken cancellationToken = default)
        {
            Calls++;
            return _result;
        }
    }

    [AvaloniaTest]
    public void DeniedCameraAccess_ShowsPermissionMessage_WithoutOpeningTheCamera()
    {
        var access = new FakeCameraAccess(Task.FromResult(false));
        var window = new QrScannerWindow(access);

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.That(access.Calls, Is.EqualTo(1));
        Assert.That(window.StatusText, Is.EqualTo(
            "Camera access is denied. Allow camera access in System Settings."));

        window.Close();
    }

    [AvaloniaTest]
    public async Task PendingCameraAccess_ShowsWaitingMessage_UntilPermissionIsAnswered()
    {
        var permission = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var access = new FakeCameraAccess(permission.Task);
        var window = new QrScannerWindow(access);

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.That(access.Calls, Is.EqualTo(1));
        Assert.That(window.StatusText, Is.EqualTo("Waiting for camera permission…"));

        permission.SetResult(false);
        await permission.Task;
        Dispatcher.UIThread.RunJobs();

        Assert.That(window.StatusText, Is.EqualTo(
            "Camera access is denied. Allow camera access in System Settings."));

        window.Close();
    }
}
