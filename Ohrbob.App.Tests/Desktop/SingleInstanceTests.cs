using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Desktop;

namespace Ohrbob.App.Tests.Desktop;

/// <summary>
/// Exercises the single-instance gate end to end within one process: the first
/// claim becomes the primary and receives forwarded links, a later claim is
/// rejected and can forward a link to the primary. On Windows the gate is a
/// named mutex that is owned per thread, so the forwarding claim is made on a
/// pool thread — matching how a real second launch runs on its own thread.
/// </summary>
[TestFixture]
public class SingleInstanceTests
{
    private static string NewName() => "test-" + Guid.NewGuid().ToString("N");

    [Test]
    public async Task SecondClaimIsNotPrimaryAndItsMessageReachesThePrimary()
    {
        var name = NewName();
        const string uri = "ohrbob://connect?server=https%3A%2F%2Fplayer.ohrbob.org&token=abc";

        using var primary = new SingleInstance(name);
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.That(primary.TryAcquire(m => { received.TrySetResult(m); }), Is.True,
            "the first claim must become the primary");

        var forwarded = await Task.Run(() =>
        {
            using var forwarder = new SingleInstance(name);
            if (forwarder.TryAcquire(_ => { }))
            {
                return false;
            }

            forwarder.Send(uri);
            return true;
        });

        Assert.That(forwarded, Is.True, "the second claim must not become the primary");

        var completed = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.That(completed, Is.SameAs(received.Task), "the primary never received the forwarded URI");
        Assert.That(await received.Task, Is.EqualTo(uri));
    }

    [Test]
    public async Task PrimaryReceivesEveryForwardedMessage()
    {
        var name = NewName();
        using var primary = new SingleInstance(name);

        var first = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        Assert.That(primary.TryAcquire(message =>
        {
            if (System.Threading.Interlocked.Increment(ref count) == 1)
            {
                first.TrySetResult(message);
            }
            else
            {
                second.TrySetResult(message);
            }
        }), Is.True);

        await Task.Run(() =>
        {
            using var forwarder = new SingleInstance(name);
            Assert.That(forwarder.TryAcquire(_ => { }), Is.False);
            forwarder.Send("ohrbob://connect?server=a&token=1");
        });

        await Task.Run(() =>
        {
            using var forwarder = new SingleInstance(name);
            Assert.That(forwarder.TryAcquire(_ => { }), Is.False);
            forwarder.Send("ohrbob://connect?server=b&token=2");
        });

        var firstCompleted = await Task.WhenAny(first.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        var secondCompleted = await Task.WhenAny(second.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.That(firstCompleted, Is.SameAs(first.Task), "the primary never received the first forwarded URI");
        Assert.That(secondCompleted, Is.SameAs(second.Task), "the primary never received the second forwarded URI");
        Assert.That(new[] { await first.Task, await second.Task },
            Is.EquivalentTo(new[] { "ohrbob://connect?server=a&token=1", "ohrbob://connect?server=b&token=2" }));
    }

    // The gate must be atomic: however many launches race for it, exactly one
    // may become the primary — otherwise two windows appear and the forwarded
    // URL goes to whichever lost.
    [Test]
    public void ConcurrentClaimsProduceExactlyOnePrimary()
    {
        var name = NewName();
        var primaries = 0;
        var claims = new SingleInstance[8];

        System.Threading.Tasks.Parallel.For(0, claims.Length, i =>
        {
            var candidate = new SingleInstance(name);
            if (candidate.TryAcquire(_ => { }))
            {
                System.Threading.Interlocked.Increment(ref primaries);
            }

            claims[i] = candidate;
        });

        try
        {
            Assert.That(primaries, Is.EqualTo(1), "more than one launch became the primary");
        }
        finally
        {
            foreach (var claim in claims)
            {
                claim?.Dispose();
            }
        }
    }

    // A forwarder that exits must not tear down the running primary's endpoint.
    [Test]
    public async Task ForwarderDisposeDoesNotRemoveThePrimaryEndpoint()
    {
        var name = NewName();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        using var primary = new SingleInstance(name);
        Assert.That(primary.TryAcquire(m => { received.TrySetResult(m); }), Is.True);

        using (var forwarder = new SingleInstance(name))
        {
            Assert.That(forwarder.TryAcquire(_ => { }), Is.False);
        }

        // The primary must still be reachable after the forwarder disposed.
        await Task.Run(() =>
        {
            using var secondForwarder = new SingleInstance(name);
            Assert.That(secondForwarder.TryAcquire(_ => { }), Is.False);
            secondForwarder.Send("ohrbob://connect?server=still-alive&token=1");
        });

        var completed = await Task.WhenAny(received.Task, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.That(completed, Is.SameAs(received.Task), "the primary's endpoint did not survive the forwarder's disposal");
        Assert.That(await received.Task, Is.EqualTo("ohrbob://connect?server=still-alive&token=1"));
    }

    // macOS puts its temp directory under /var/folders/..., which can push the
    // socket path past sockaddr_un.sun_path. .NET then refuses to bind and the
    // launch silently becomes a second primary instead of forwarding its link,
    // so the socket path has to fit on every platform.
    [Test]
    public void SocketPathFitsThePlatformLimitAndIsActuallyBound()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The Unix single-instance channel is not used on Windows");
        }

        using var primary = new SingleInstance(NewName());
        Assert.That(primary.TryAcquire(_ => { }), Is.True);

        var path = primary.SocketPath;
        Assert.That(Encoding.UTF8.GetByteCount(path), Is.LessThanOrEqualTo(103),
            $"the socket path does not fit sockaddr_un.sun_path ('{path}')");
        Assert.That(File.Exists(path), Is.True, "the primary did not bind its Unix socket");
    }

    // A runtime directory that is too long must not degrade into a second
    // primary: the channel moves to a shorter directory instead.
    [Test]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void OverlongRuntimeDirectoryFallsBackToAShorterChannelDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Ignore("The Unix single-instance channel is not used on Windows");
        }

        var longDirectory = Path.Combine(
            Path.GetTempPath(), "ohrbob-test-" + new string('x', 64));
        Directory.CreateDirectory(
            longDirectory,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        var previous = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", longDirectory);
        try
        {
            using var primary = new SingleInstance(NewName());
            Assert.That(primary.TryAcquire(_ => { }), Is.True);

            Assert.That(primary.SocketPath, Does.Not.StartWith(longDirectory),
                "the overlong runtime directory was used anyway");
            Assert.That(Encoding.UTF8.GetByteCount(primary.SocketPath), Is.LessThanOrEqualTo(103),
                $"the fallback socket path does not fit sockaddr_un.sun_path ('{primary.SocketPath}')");
            Assert.That(File.Exists(primary.SocketPath), Is.True,
                "the primary did not bind its Unix socket in the fallback directory");
        }
        finally
        {
            Environment.SetEnvironmentVariable("XDG_RUNTIME_DIR", previous);
            try
            {
                Directory.Delete(longDirectory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover test directory is harmless.
            }
        }
    }
}
