using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P34PrivateTests
    {
        private static TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);
        private static readonly long[] Scores = { 25000, 25000, 25000, 25000 };
        private static SeatFrame Make(bool delta, bool drawn, bool chain, bool later)
        {
            var start = new[] { T(0), T(0,1), T(1), T(3), T(4), T(5), T(15), T(16), T(17), T(21), T(21,1), T(27), T(27,1) };
            var removed = drawn ? T(32) : T(4);
            var added = T(4,3);
            var final = chain ? T(33) : added;
            var opening = start.Select(t => !delta && t == removed ? final : t).ToArray();
            var draw = !delta && drawn ? final : T(32);
            var key = new DecisionKey("r",0,"private");
            var events = new List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start,0,opening),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { T(2) }),
                new VisibleEvent(VisibleEventKind.DealerDraw,0,new[] { draw }) };
            if (delta) {
                events.Add(new VisibleEvent(VisibleEventKind.PrivateHandDelta,0,new[] { removed,added }));
                if (chain) events.Add(new VisibleEvent(VisibleEventKind.PrivateHandDelta,0,new[] { added,final }));
            }
            var held = start.Where(t => t != removed).ToList();
            if (drawn) held = start.ToList(); else held.Add(T(32));
            held.Add(final);
            TileId actualDraw = drawn ? final : T(32);
            var river = new List<AiVisibleDiscard>();
            if (later) {
                events.Add(new VisibleEvent(VisibleEventKind.Discard,0,new[] { actualDraw },tsumogiri:true));
                river.Add(new AiVisibleDiscard(0,actualDraw,true)); held.Remove(actualDraw);
                events.Add(new VisibleEvent(VisibleEventKind.Draw,0,new[] { T(31) }));
                held.Add(T(31)); actualDraw = T(31);
            }
            var actions = held.Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToArray();
            var o = new AiObservation("s",key,0,1,99,RoundPhase.Discard,0,1,0,0,0,later ? 68 : 69,
                held,actualDraw,Array.Empty<AiVisibleMeld>(),Array.Empty<AiVisibleMeld>(),river,
                new[] { T(2) },Scores,actions);
            return new SeatFrame(o,new VisibleHistory("s",key,0,1,99,RoundPhase.Discard,Scores,0,events));
        }
        [Theory]
        [InlineData(true,false,false)]
        [InlineData(false,false,false)]
        [InlineData(false,true,true)]
        [InlineData(true,true,true)]
        public void ReplacementMatchesEquivalentPhysicalHistory(bool drawn, bool chain, bool later)
        {
            var a = Make(true,drawn,chain,later); var b = Make(false,drawn,chain,later);
            var token = TestContext.Current.CancellationToken;
            var prepared = Local1300V4Encoder.PrepareNativeFrame(a,token);
            Assert.Same(a.Observation,prepared.Observation);
            Assert.DoesNotContain(prepared.History.Events,e => e.Kind == VisibleEventKind.PrivateHandDelta);
            Assert.Equal(Local1300V4Encoder.DiagnoseNativeMask(b,EncoderStage.Normal,token),Local1300V4Encoder.DiagnoseNativeMask(a,EncoderStage.Normal,token));
            var x = Local1300V4Encoder.DiagnoseWindow(a,EncoderStage.Normal,token);
            var y = Local1300V4Encoder.DiagnoseWindow(b,EncoderStage.Normal,token);
            for (int row = 0; row < Local1300V4Encoder.RowCount; row++) Assert.Equal(y.ReadRow(row),x.ReadRow(row));
        }
        [Fact]
        public void ConflictingPublicTileIsRejected()
        {
            var original = Make(true, true, false, false);
            var events = original.History.Events.ToList();
            events.Insert(2, new VisibleEvent(VisibleEventKind.Discard, 1, new[] { T(4,3) }, tsumogiri:true));
            var h = original.History;
            var frame = new SeatFrame(original.Observation, new VisibleHistory(h.SessionId, h.DecisionKey,
                h.ControlEpoch, h.StateVersion, h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks, events));
            Assert.Throws<NotSupportedException>(() => Local1300V4Encoder.PrepareNativeFrame(frame, TestContext.Current.CancellationToken));
        }
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SafeReplacementCanFollowOtherSeatsDiscards(bool drawn)
        {
            var original = Make(true, drawn, false, false);
            var events = original.History.Events.ToList();
            events.Insert(2, new VisibleEvent(VisibleEventKind.Discard, 1, new[] { T(30) }, tsumogiri:true));
            var h = original.History;
            var frame = new SeatFrame(original.Observation, new VisibleHistory(h.SessionId, h.DecisionKey,
                h.ControlEpoch, h.StateVersion, h.DeadlineMillis, h.Phase, h.StartingScores, h.StartingRiichiSticks, events));
            Assert.DoesNotContain(Local1300V4Encoder.PrepareNativeFrame(frame, TestContext.Current.CancellationToken).History.Events,
                e => e.Kind == VisibleEventKind.PrivateHandDelta);
        }
        [Fact]
        public void PossibleMissedWinBeforeNonDrawReplacementIsRejected()
        {
            var start = new[] { T(0),T(0,1),T(0,2),T(3),T(4,3),T(5),T(15),T(16),T(17),T(21),T(21,1),T(27),T(27,1) };
            var key = new DecisionKey("r",0,"missed");
            var events = new[] {
                new VisibleEvent(VisibleEventKind.Start,0,start),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { T(2) }),
                new VisibleEvent(VisibleEventKind.Draw,1,Array.Empty<TileId>()),
                new VisibleEvent(VisibleEventKind.Discard,1,new[] { T(21,2) },tsumogiri:true),
                new VisibleEvent(VisibleEventKind.Draw,0,new[] { T(32) }),
                new VisibleEvent(VisibleEventKind.PrivateHandDelta,0,new[] { T(0),T(33) }) };
            var held = start.Where(t => t != T(0)).Concat(new[] { T(32),T(33) }).ToArray();
            var o = new AiObservation("s",key,0,1,99,RoundPhase.Discard,0,1,0,0,0,68,
                held,T(32),Array.Empty<AiVisibleMeld>(),Array.Empty<AiVisibleMeld>(),
                new[] { new AiVisibleDiscard(1,T(21,2),true) },new[] { T(2) },Scores,
                held.Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToArray());
            var frame = new SeatFrame(o,new VisibleHistory("s",key,0,1,99,RoundPhase.Discard,Scores,0,events));
            Assert.Throws<NotSupportedException>(() => Local1300V4Encoder.PrepareNativeFrame(frame,TestContext.Current.CancellationToken));
        }
        [Fact]
        public void CancellationIsRespected()
        {
            using var c = new System.Threading.CancellationTokenSource(); c.Cancel();
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.PrepareNativeFrame(Make(true,true,false,false),c.Token));
        }
    }
}
