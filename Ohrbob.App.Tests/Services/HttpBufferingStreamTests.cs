using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class HttpBufferingStreamTests
{
    private string _path = string.Empty;

    [SetUp]
    public void SetUp() => _path = Path.GetTempFileName();

    [TearDown]
    public void TearDown()
    {
        try { File.Delete(_path); } catch { }
    }

    [Test]
    public void Read_ReturnsAvailableBytes()
    {
        var bytes = new byte[] { 1, 2, 3, 4 };
        File.WriteAllBytes(_path, bytes);
        using var stream = new HttpBufferingStream(_path, bytes.Length);
        var buffer = new byte[8];

        var read = stream.Read(buffer, 0, buffer.Length);

        Assert.That(read, Is.EqualTo(4));
        Assert.That(buffer[..4], Is.EqualTo(bytes));
    }

    [Test]
    public void Read_WhenStalled_ReturnsZeroAndInvokesCallbackOnce()
    {
        var stalled = 0;
        using var stream = new HttpBufferingStream(
            _path, contentLength: 10, stallTimeout: TimeSpan.FromMilliseconds(100), onStalled: () => stalled++);
        var watch = Stopwatch.StartNew();

        var read = stream.Read(new byte[8], 0, 8);

        Assert.That(read, Is.Zero);
        Assert.That(stalled, Is.EqualTo(1));
        Assert.That(watch.ElapsedMilliseconds, Is.GreaterThanOrEqualTo(80));
    }

    [Test]
    public void Read_WhenDownloadCompletes_ReturnsZeroWithoutStall()
    {
        var stalled = 0;
        using var stream = new HttpBufferingStream(
            _path, contentLength: 10, stallTimeout: TimeSpan.FromMilliseconds(100), onStalled: () => stalled++);
        stream.MarkComplete();

        var read = stream.Read(new byte[8], 0, 8);

        Assert.That(read, Is.Zero);
        Assert.That(stalled, Is.Zero);
    }

    [Test]
    public async Task Read_WhenDataArrivesBeforeTimeout_DoesNotStall()
    {
        var stalled = 0;
        using var stream = new HttpBufferingStream(
            _path, contentLength: 4, stallTimeout: TimeSpan.FromSeconds(2), onStalled: () => stalled++);

        var readTask = Task.Run(() => stream.Read(new byte[8], 0, 8));
        await Task.Delay(50);
        File.WriteAllBytes(_path, new byte[] { 9, 8, 7, 6 });

        var read = await readTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(read, Is.EqualTo(4));
        Assert.That(stalled, Is.Zero);
    }

    [Test]
    public async Task Abort_UnblocksRead()
    {
        using var stream = new HttpBufferingStream(
            _path, contentLength: 4, stallTimeout: TimeSpan.FromSeconds(10));
        var watch = Stopwatch.StartNew();

        var readTask = Task.Run(() => stream.Read(new byte[8], 0, 8));
        await Task.Delay(50);
        stream.Abort();

        var read = await readTask.WaitAsync(TimeSpan.FromSeconds(2));

        Assert.That(read, Is.Zero);
        Assert.That(watch.ElapsedMilliseconds, Is.LessThan(1000));
    }
}
