using System;
using System.Linq;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Xunit;

namespace Mahjong.Domain.Tests
{
    public sealed class OpeningShuffleRecordingTests
    {
        [Fact]
        public void LiveHostRandomCanBeReplayedExactlyWithoutChangingTileConservation()
        {
            TileId[] baseWall = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            var plans = new[] { new SeatShufflePlan(0, new ShuffleSelection(ShuffleTarget.Kokushi)) };
            var config = new ShuffleConfig(enabled: true);
            var random = new Random(20261213);
            ShuffleSynthesisResult shaped = ShuffleWallSynthesizer.ShapeAndRecord(
                "opening-record", baseWall, random.NextDouble, 0, plans, config);
            Assert.True(shaped.IsSuccess, shaped.Error?.ToString());
            Assert.Equal(TileId.Count, shaped.Wall!.WallOrder.Select(tile => tile.Value).Distinct().Count());
            Assert.Equal(shaped.ConsumedRandomCount, shaped.RandomRequests.Count);
            Assert.NotEmpty(shaped.RandomRequests);

            ShuffleTypedRandomTrace trace = ShuffleTypedRandomTrace.Create(
                "opening-replay", baseWall,
                shaped.RandomRequests.Select(draw => draw.Kind == ShuffleTypedRandomDrawKind.NextInt
                    ? ShuffleTypedRandomEvent.ForNextInt(draw.Bound, draw.Result)
                    : ShuffleTypedRandomEvent.ForNextDouble(draw.Value)).ToArray());
            ShuffleSynthesisResult replay = ShuffleWallSynthesizer.ShapeWithTypedRandomTrace(trace, 0, plans, config);
            Assert.True(replay.IsSuccess, replay.Error?.ToString());
            Assert.Equal(shaped.Wall.WallOrder, replay.Wall!.WallOrder);
        }

        [Fact]
        public void NoOpeningTargetConsumesNoHostRandom()
        {
            TileId[] baseWall = Enumerable.Range(0, TileId.Count).Select(i => new TileId(i)).ToArray();
            ShuffleSynthesisResult result = ShuffleWallSynthesizer.ShapeAndRecord(
                "opening-skip", baseWall, () => throw new InvalidOperationException("random consumed"),
                0, Array.Empty<SeatShufflePlan>(), new ShuffleConfig(enabled: true));
            Assert.True(result.IsSuccess, result.Error?.ToString());
            Assert.Equal(baseWall, result.Wall!.WallOrder);
            Assert.Empty(result.RandomRequests);
        }
    }
}
