using NUnit.Framework;
using Ohrbob.App.Services;

namespace Ohrbob.App.Tests.Services;

[TestFixture]
public class EpisodeMarkerPolicyTests
{
    [Test]
    public void ResolveStartPosition_NoMarker_KeepsResumePosition()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(null, 42, 600), Is.EqualTo(42));
    }

    [Test]
    public void ResolveStartPosition_ZeroOrNegativeMarker_KeepsResumePosition()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(0, 42, 600), Is.EqualTo(42));
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(-5, 42, 600), Is.EqualTo(42));
    }

    [Test]
    public void ResolveStartPosition_ResumeBeforeEntry_SkipsToEntry()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(45, 0, 600), Is.EqualTo(45));
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(45, 10, 600), Is.EqualTo(45));
    }

    [Test]
    public void ResolveStartPosition_ResumeAfterEntry_KeepsResumePosition()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(45, 90, 600), Is.EqualTo(90));
    }

    [Test]
    public void ResolveStartPosition_FractionalEntry_DoesNotClipContent()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(45.2, 0, 600), Is.EqualTo(46));
    }

    [Test]
    public void ResolveStartPosition_EntryAtOrPastDuration_KeepsResumePosition()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(600, 0, 600), Is.EqualTo(0));
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(700, 12, 600), Is.EqualTo(12));
    }

    [Test]
    public void ResolveStartPosition_NegativeResume_ClampsToZero()
    {
        Assert.That(EpisodeMarkerPolicy.ResolveStartPosition(null, -10, 600), Is.EqualTo(0));
    }

    [Test]
    public void HasReachedEnd_NoMarker_IsFalse()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(null, 600, 600, 0), Is.False);
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(0, 600, 600, 0), Is.False);
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(-5, 600, 600, 0), Is.False);
    }

    [Test]
    public void HasReachedEnd_UnknownDuration_IsFalse()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30, 900, 0, 0), Is.False);
    }

    [Test]
    public void HasReachedEnd_BeforeEndBoundary_IsFalse()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30, 569, 600, 45), Is.False);
    }

    [Test]
    public void HasReachedEnd_AtEndBoundary_IsTrue()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30, 570, 600, 45), Is.True);
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30, 590, 600, 45), Is.True);
    }

    [Test]
    public void HasReachedEnd_FractionalOffset_TriggersAtTheRoundedBoundary()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30.5, 570, 600, 45), Is.True);
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(30.5, 569, 600, 45), Is.False);
    }

    [Test]
    public void HasReachedEnd_OffsetAtOrPastDuration_IsFalse()
    {
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(600, 600, 600, 0), Is.False);
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(700, 600, 600, 0), Is.False);
    }

    [Test]
    public void HasReachedEnd_OverlappingMarkers_IsFalse()
    {
        // The outro would start before the intro has ended; nothing sensible is
        // left to play, so the pair must be ignored rather than ending instantly.
        Assert.That(EpisodeMarkerPolicy.HasReachedEnd(300, 400, 600, 400), Is.False);
    }
}
