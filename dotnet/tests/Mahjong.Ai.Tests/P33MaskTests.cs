using System;
using System.Linq;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P33MaskTests
    {
        [Fact]
        public void SelfDrawMaskUsesHandRatherThanHostDiscardSubset()
        {
            var original = P3SyntheticRound.Create(1000);
            var x = original.Observation;
            var single = new[] { new LegalActionOption(LegalActionKind.Discard, x.Seat, x.MyHandTileIds[0]) };
            var o = new AiObservation(x.SessionId, x.DecisionKey, x.ControlEpoch, x.StateVersion, x.DecisionDeadlineMillis,
                x.Phase, x.DealerSeat, x.RoundWind, x.RoundNumber, x.HonbaSticks, x.RiichiSticks, x.RemainingWallCount,
                x.MyHandTileIds, x.MyDrawnTileId, x.MyMelds, x.VisibleMelds, x.VisibleDiscards, x.VisibleDoraIndicators, x.Scores, single);
            var frame = new SeatFrame(o, original.History);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            for (int i = 0; i < 37; i++)
                Assert.Equal(x.MyHandTileIds.Any(t => ModelTileMapping.DiscardSlot(t) == i), mask[i]);
            Assert.False(mask[43]);
            Assert.False(mask[45]);
            var map = Local1300V4Encoder.MapCandidates(o, EncoderStage.Normal);
            Assert.Single(map.Intersect(mask), v => v);
        }

        [Fact]
        public void CancellationIsHonored()
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.DiagnoseNativeMask(P3SyntheticRound.Create(1000), EncoderStage.Normal, source.Token));
        }

        [Theory]
        [InlineData(103, 43)]
        [InlineData(108, 38)]
        [InlineData(109, 42)]
        [InlineData(113, 41)]
        public void ResponseUsesNativePossibilitiesEvenWhenHostOmitsThem(int id, int slot)
        {
            var (frame, stage) = P33ReferenceRound.Make(id);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(frame, stage, TestContext.Current.CancellationToken);
            Assert.True(mask[slot]);
            Assert.True(mask[45]);
            var offered = Local1300V4Encoder.MapCandidates(frame.Observation, stage).Intersect(mask);
            Assert.False(offered[slot]);
            Assert.True(offered[45]);
        }

        [Fact]
        public void ChankanOffersRonAndPassWithoutMelds()
        {
            var (frame, _) = P33ReferenceRound.Make(103);
            var events = frame.History.Events.ToList();
            var cut = events[events.Count - 1];
            events[events.Count - 1] = new VisibleEvent(VisibleEventKind.ChankanWindow, cut.Seat, cut.Tiles);
            var h = frame.History;
            var history = new VisibleHistory(h.SessionId, h.DecisionKey, h.ControlEpoch, h.StateVersion,
                h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks, events);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(new SeatFrame(frame.Observation, history), EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.True(mask[43]);
            Assert.True(mask[45]);
            for (int i = 38; i <= 42; i++) Assert.False(mask[i]);
        }

        [Fact]
        public void RedFiveAndRiichiStageUseDistinctDiscardSlots()
        {
            var (normal, _) = P33ReferenceRound.Make(100);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(normal, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.True(mask[34]);
            Assert.False(mask[4]);
            Assert.True(mask[37]);
            var (child, stage) = P33ReferenceRound.Make(101);
            var riichi = Local1300V4Encoder.DiagnoseNativeMask(child, stage, TestContext.Current.CancellationToken);
            Assert.True(riichi[32]);
            for (int i = 37; i < 46; i++) Assert.False(riichi[i]);
        }

        [Fact]
        public void MultipleKansUseTypeSlotsInTheChildWindow()
        {
            var (normal, _) = P33ReferenceRound.Make(106);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(normal, EncoderStage.Normal, TestContext.Current.CancellationToken);
            Assert.True(mask[42]);
            var (child, stage) = P33ReferenceRound.Make(107);
            var kan = Local1300V4Encoder.DiagnoseNativeMask(child, stage, TestContext.Current.CancellationToken);
            Assert.True(kan[0]);
            Assert.True(kan[9]);
            Assert.Equal(2, kan.Count(v => v));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PonDiscardUsesRemainingHand(bool valuePon)
        {
            var frame = P31OpenRound.Make(0, valuePon, true);
            var mask = Local1300V4Encoder.DiagnoseNativeMask(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
            for (int i = 0; i < 37; i++) Assert.Equal(frame.Observation.MyHandTileIds.Any(t => ModelTileMapping.DiscardSlot(t) == i), mask[i]);
            for (int i = 37; i < 46; i++) Assert.False(mask[i]);
        }
    }
}
