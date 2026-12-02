using System;
using AndroidX.Media3.Common;

namespace Ohrbob.App.Android.Media;

/// <summary>
/// Advertises the standard transport commands Media3/Android Auto expect, while
/// routing next/previous/seek to the app's server-authoritative ViewModel.
/// </summary>
internal sealed class Media3PlayerBridge : ForwardingPlayer
{
    private readonly Action _skipNext;
    private readonly Action _skipPrevious;
    private readonly Action<int> _seekBy;

    public Media3PlayerBridge(
        IPlayer player,
        Action skipNext,
        Action skipPrevious,
        Action<int> seekBy) : base(player)
    {
        _skipNext = skipNext;
        _skipPrevious = skipPrevious;
        _seekBy = seekBy;
    }

    public override PlayerCommands? AvailableCommands
    {
        get
        {
            var builder = new PlayerCommands.Builder();
            var baseCommands = base.AvailableCommands;
            if (baseCommands is not null)
                builder.AddAll(baseCommands);

            builder.Add(BasePlayer.InterfaceConsts.CommandSeekToNext);
            builder.Add(BasePlayer.InterfaceConsts.CommandSeekToPrevious);
            builder.Add(BasePlayer.InterfaceConsts.CommandSeekBack);
            builder.Add(BasePlayer.InterfaceConsts.CommandSeekForward);
            return builder.Build();
        }
    }

    public override long SeekBackIncrement => 15_000;

    public override long SeekForwardIncrement => 30_000;

    public override void SeekToNext() => _skipNext();

    public override void SeekToPrevious() => _skipPrevious();

    public override void SeekBack() => _seekBy(-15);

    public override void SeekForward() => _seekBy(30);
}
