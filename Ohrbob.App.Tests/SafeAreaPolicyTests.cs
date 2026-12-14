using Ohrbob.App.Views;

namespace Ohrbob.App.Tests;

[TestFixture]
public class SafeAreaPolicyTests
{
    [Test]
    public void Onboarding_InsetIsHandledByTheScreenItself()
    {
        Assert.That(SafeAreaPolicy.UseTopLevelAutoPadding(isConnected: false, isNowPlayingOpen: false),
            Is.False,
            "the start screen must keep its gradient full-bleed and inset its own content");
    }

    [Test]
    public void ConnectedShell_UsesTopLevelPadding()
    {
        Assert.That(SafeAreaPolicy.UseTopLevelAutoPadding(isConnected: true, isNowPlayingOpen: false),
            Is.True,
            "the station grid keeps the themed canvas behind the system bars");
    }

    [Test]
    public void NowPlaying_IsImmersive()
    {
        Assert.That(SafeAreaPolicy.UseTopLevelAutoPadding(isConnected: true, isNowPlayingOpen: true),
            Is.False,
            "the now-playing layer must reach the physical screen edges");
        Assert.That(SafeAreaPolicy.UseTopLevelAutoPadding(isConnected: false, isNowPlayingOpen: true),
            Is.False);
    }
}
