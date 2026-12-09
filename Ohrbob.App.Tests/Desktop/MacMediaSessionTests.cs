using System;
using Avalonia.Headless.NUnit;
using NUnit.Framework;
using Ohrbob.App.Desktop.Media;
using Ohrbob.App.Services.Media;

namespace Ohrbob.App.Tests.Desktop;

[TestFixture]
public class MacMediaSessionTests
{
    [AvaloniaTest]
    public void NowPlayingSession_AcceptsPlaybackUpdates()
    {
        if (!OperatingSystem.IsMacOS())
            Assert.Ignore("macOS Now Playing is only available on macOS");

        // Exercises the Objective-C bridge end to end: MediaPlayer.framework,
        // the now-playing dictionary, the runtime-created remote command
        // target and the playback state Control Center reads.
        using var session = MacMediaSession.Create();

        Assert.DoesNotThrow(() => session.Update(
            new MediaSessionInfo("The Last Train", "Morning Brief", null, true, 10, 120)));
        Assert.DoesNotThrow(() => session.Update(
            new MediaSessionInfo("The Last Train", "Morning Brief", null, false, 42, 120)));
    }
}
