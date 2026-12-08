using System;

namespace Ohrbob.App.Services;

/// <summary>
/// Applies a feed's entry/end markers to an episode's timeline. The entry
/// marker is seconds from the beginning; the end marker is seconds before the
/// end of the recording.
/// </summary>
internal static class EpisodeMarkerPolicy
{
    /// <summary>
    /// The position playback should start or resume at: the entry marker when
    /// the saved position is still inside the intro, otherwise the saved
    /// position unchanged.
    /// </summary>
    public static int ResolveStartPosition(double? startSeconds, int resumeSeconds, int durationSeconds)
    {
        var resume = Math.Max(0, resumeSeconds);
        if (startSeconds is not { } start || !double.IsFinite(start) || start <= 0)
            return resume;

        var entry = (int)Math.Ceiling(start);
        if (durationSeconds > 0 && entry >= durationSeconds)
            return resume;

        return Math.Max(resume, entry);
    }

    /// <summary>
    /// True when playback has reached the start of the outro and should move on
    /// to the next episode.
    /// </summary>
    public static bool HasReachedEnd(
        double? endOffsetSeconds,
        int positionSeconds,
        int durationSeconds,
        double? startSeconds = null)
    {
        if (endOffsetSeconds is not { } offset || !double.IsFinite(offset) || offset <= 0)
            return false;
        if (durationSeconds <= 0)
            return false;

        var endPosition = durationSeconds - offset;
        if (endPosition <= 0)
            return false;

        // Overlapping markers leave no playable content; ignore the pair rather
        // than ending every episode the moment it starts.
        if (startSeconds is { } start && double.IsFinite(start) && endPosition <= start)
            return false;

        return positionSeconds >= endPosition;
    }
}
