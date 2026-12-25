using System;
using System.Linq;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P33HistoryRiichiTests
    {
        private static TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);
        private static readonly long[] Scores = { 25000, 25000, 25000, 25000 };

        private static SeatFrame Frame(bool declared, bool modified = false)
        {
            var hand = new[] { T(0),T(0,1),T(0,2),T(3),T(4,3),T(5),T(15),T(16),T(17),T(21),T(21,1),T(27),T(27,1) };
            var draw = T(32);
            var key = new DecisionKey("r", 0, "riichi");
            var events = new System.Collections.Generic.List<VisibleEvent> {
                new VisibleEvent(VisibleEventKind.Start,0,hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { T(2) }),
                new VisibleEvent(VisibleEventKind.DealerDraw,0,new[] { draw }) };
            if (modified) events.Add(new VisibleEvent(VisibleEventKind.PrivateHandDelta,0,new[] { draw,T(33) }));
            TileId actual = modified ? T(33) : draw;
            if (declared)
            {
                events.Add(new VisibleEvent(VisibleEventKind.RiichiDeclared,0,Array.Empty<TileId>()));
                events.Add(new VisibleEvent(VisibleEventKind.Discard,0,new[] { actual },tsumogiri:true));
                events.Add(new VisibleEvent(VisibleEventKind.RiichiAccepted,0,Array.Empty<TileId>()));
            }
            var held = declared ? hand : hand.Append(actual).ToArray();
            var river = declared ? new[] { new AiVisibleDiscard(0,actual,true) } : Array.Empty<AiVisibleDiscard>();
            var actions = declared ? new[] { new LegalActionOption(LegalActionKind.Pass,0) } : held.Select(t => new LegalActionOption(LegalActionKind.Discard,0,t)).ToArray();
            var o = new AiObservation("s",key,0,1,99,RoundPhase.Discard,0,1,0,0,declared ? 1 : 0,69,
                held,declared ? (TileId?)null : actual,Array.Empty<AiVisibleMeld>(),Array.Empty<AiVisibleMeld>(),river,
                new[] { T(2) },Scores,actions);
            return new SeatFrame(o,new VisibleHistory("s",key,0,1,99,RoundPhase.Discard,Scores,0,events));
        }

        [Fact]
        public void DeclarationVectorsRetainThePreDeclarationDrawValues()
        {
            var before = Local1300V4Encoder.Diagnose(Frame(false),EncoderStage.Normal,TestContext.Current.CancellationToken);
            Assert.True(Local1300V4Encoder.TryReconstructRiichiDiscardRows(Frame(true),out var keep,out var improve,TestContext.Current.CancellationToken));
            for (int t = 0; t < 34; t++)
            {
                Assert.Equal(before.ReadRow(875)[t] == 1, (keep & (1UL << t)) != 0);
                Assert.Equal(before.ReadRow(876)[t] == 1, (improve & (1UL << t)) != 0);
            }
            Assert.NotEqual(0UL,keep | improve);
        }

        [Theory]
        [InlineData(103, false)]
        [InlineData(104, true)]
        [InlineData(105, false)]
        [InlineData(114, true)]
        [InlineData(115, true)]
        public void MissedWaitIsMarkedAfterTheNextEvent(int id, bool expected)
        {
            var (frame, stage) = P33ReferenceRound.Make(id);
            var result = Local1300V4Encoder.DiagnoseWindow(frame,stage,TestContext.Current.CancellationToken);
            Assert.Equal(expected ? 1f : 0f,result.ReadRow(861)[0]);
        }
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, true)]
        public void PassedChankanBecomesFuritenOnlyAfterAnotherEvent(bool advance, bool expected)
        {
            var original = Frame(true);
            var events = original.History.Events.ToList();
            events.Add(new VisibleEvent(VisibleEventKind.ChankanWindow,1,new[] { T(27,2) }));
            if (advance) events.Add(new VisibleEvent(VisibleEventKind.Draw,2,Array.Empty<TileId>()));
            var h = new VisibleHistory("s",original.Observation.DecisionKey,0,1,99,RoundPhase.Discard,Scores,0,events);
            Assert.Equal(expected, Local1300V4Encoder.ComputeNativeFuriten(new SeatFrame(original.Observation,h),TestContext.Current.CancellationToken));
        }
        [Theory]
        [InlineData(122)]
        [InlineData(123)]
        public void CallRetainsPreviousWaits(int id)
        {
            var (frame,stage) = P33ReferenceRound.Make(id);
            var result = Local1300V4Encoder.DiagnoseWindow(frame,stage,TestContext.Current.CancellationToken);
            Assert.Equal(1f,result.ReadRow(860)[31]);
            Assert.Equal(1f,result.ReadRow(860).Sum());
            Assert.Equal(0f,result.ReadRow(861)[0]);
        }
        [Fact]
        public void CallRetainsFuritenFromAnEarlierMissedWait()
        {
            var (original,stage) = P33ReferenceRound.Make(122);
            var events = original.History.Events.ToList();
            events.Insert(2,new VisibleEvent(VisibleEventKind.Draw,1,Array.Empty<TileId>()));
            events.Insert(3,new VisibleEvent(VisibleEventKind.Discard,1,new[] { T(31,1) },tsumogiri:true));
            var h = new VisibleHistory(original.History.SessionId,original.History.DecisionKey,
                original.History.ControlEpoch,original.History.StateVersion,original.History.DeadlineMillis,
                original.History.Phase,original.History.StartingScores,original.History.StartingRiichiSticks,events);
            var result = Local1300V4Encoder.DiagnoseWindow(new SeatFrame(original.Observation,h),stage,TestContext.Current.CancellationToken);
            Assert.Equal(1f,result.ReadRow(860)[31]);
            Assert.Equal(1f,result.ReadRow(861)[0]);
        }
        [Fact]
        public void MissingDeclarationOrChangedDrawDoesNotInventVectors()
        {
            Assert.False(Local1300V4Encoder.TryReconstructRiichiDiscardRows(Frame(false),out _,out _,TestContext.Current.CancellationToken));
            Assert.False(Local1300V4Encoder.TryReconstructRiichiDiscardRows(Frame(true,true),out _,out _,TestContext.Current.CancellationToken));
        }
    }
}
