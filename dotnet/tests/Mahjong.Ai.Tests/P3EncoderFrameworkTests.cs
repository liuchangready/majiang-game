using System;
using System.Collections.Generic;
using System.Threading;
using Mahjong.Ai;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P3EncoderFrameworkTests
    {
        private static readonly DecisionKey Key = new DecisionKey("round", 0, "decision");
        private static TileId[] Tiles(int start, int count) { var a = new TileId[count]; for (int i = 0; i < count; i++) a[i] = new TileId(start + i); return a; }
        private static AiObservation Observation(params LegalActionOption[] actions) => new AiObservation(
            "session", Key, 2, 3, 1000, RoundPhase.Discard, 0, 1, 0, 0, 0, 69,
            Tiles(0,14), new TileId(13), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(),
            Array.Empty<AiVisibleDiscard>(), new[] { new TileId(100) }, new long[] { 25000,25000,25000,25000 }, actions);
        private static SeatFrame Frame() => new SeatFrame(Observation(new LegalActionOption(LegalActionKind.Discard, 0, new TileId(13))),
            new VisibleHistory("session", Key, 2, 3, 1000, RoundPhase.Discard, new long[] {25000,25000,25000,25000}, 0,
                new[] {new VisibleEvent(VisibleEventKind.Start, 0, Tiles(0,13)), new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] {new TileId(100)}), new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] {new TileId(13)})}));
        [Fact] public void LayoutCannotEnableInferenceAndRowsAreIndividuallyDescribed()
        {
            Assert.Equal(1012, Local1300V4Encoder.Layout.Count);
            for (int i=0;i<1012;i++) { Assert.Equal(i, Local1300V4Encoder.Layout[i].Row); Assert.Equal(LayoutStatus.LayoutUnverified, Local1300V4Encoder.Layout[i].Status); }
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(Frame(), EncoderStage.Normal));
        }
        [Fact] public void DiagnosticHandCountsAndIndicatorsArePerModelTile()
        {
            var d = Local1300V4Encoder.Diagnose(Frame(), EncoderStage.Normal, TestContext.Current.CancellationToken);
            for (int layer=0;layer<4;layer++) Assert.Equal(1f,d.ReadRow(layer)[0]);
            Assert.Equal(1f,d.ReadRow(28)[ModelTileMapping.FromTile(new TileId(100))]);
            Assert.Equal(0.25f,d.ReadRow(7)[0]);
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.Diagnose(Frame(), EncoderStage.Normal, new CancellationToken(true)));
        }
        // Synthetic black-box fixture: four each of 1m, 2m, 3m; two 4m; 8p indicator.
        [Fact] public void FrontRowsMatchSyntheticOpeningFixture()
        {
            var d=Local1300V4Encoder.Diagnose(Frame(),EncoderStage.Normal,TestContext.Current.CancellationToken);
            for (int row=0;row<35;row++)
            {
                Assert.True(d.WasWritten(row)); var values=d.ReadRow(row);
                for (int col=0;col<34;col++)
                {
                    float expected=0;
                    if (row < 4 && col < 4 && (col < 3 || row < 2)) expected=1;
                    if (row>=7 && row<=14) expected=row%2==1 ? 0.25f : 25000f/30000f;
                    if (row==15 || row==19) expected=1;
                    if ((row==25 || row==26) && col==27) expected=1;
                    if (row==28 && col==16) expected=1;
                    Assert.Equal(expected,values[col]);
                }
            }
        }
        [Fact] public void CandidateMaskIsOnlyIntersectionAndSlot44StaysOff()
        {
            var a=Observation(new LegalActionOption(LegalActionKind.Discard,0,new TileId(13)), new LegalActionOption(LegalActionKind.Riichi,0,new TileId(12)), new LegalActionOption(LegalActionKind.Pass,0));
            var normal=Local1300V4Encoder.MapCandidates(a,EncoderStage.Normal);
            Assert.Equal(ModelTileMapping.DiscardSlot(new TileId(13)),normal.SlotForCandidate(0)); Assert.Equal(37,normal.SlotForCandidate(1)); Assert.Equal(45,normal.SlotForCandidate(2));
            Assert.Throws<InvalidOperationException>(() => normal.PreferredCandidate(37));
            var native=new bool[46]; native[37]=true; native[44]=true; var mask=normal.Intersect(native); Assert.True(mask[37]); Assert.False(mask[44]); Assert.False(mask[45]);
            var riichi=Local1300V4Encoder.MapCandidates(a,EncoderStage.Riichi); Assert.Equal(-1,riichi.SlotForCandidate(0)); Assert.Equal(ModelTileMapping.DiscardSlot(new TileId(12)),riichi.SlotForCandidate(1));
            Assert.Throws<ArgumentException>(() => normal.Intersect(new bool[45]));
            Assert.Throws<InvalidOperationException>(() => normal.Intersect(new bool[46]));
        }
        [Fact] public void MultipleKanTypesRequireKanSelection()
        {
            var first=Tiles(0,4); var second=Tiles(4,4);
            var a=Observation(new LegalActionOption(LegalActionKind.Kan,0,first[0],"a",first),new LegalActionOption(LegalActionKind.Kan,0,second[0],"b",second));
            var normal=Local1300V4Encoder.MapCandidates(a,EncoderStage.Normal);
            Assert.Throws<InvalidOperationException>(()=>normal.PreferredCandidate(42));
            var secondary=Local1300V4Encoder.MapCandidates(a,EncoderStage.Kan);
            Assert.Equal(1,secondary.PreferredCandidate(ModelTileMapping.FromTile(second[0])));
            var single=Local1300V4Encoder.MapCandidates(Observation(new LegalActionOption(LegalActionKind.Kan,0,first[0],"a",first)),EncoderStage.Normal);
            Assert.Equal(0,single.PreferredCandidate(42));
        }
        [Fact] public void SameSlotPrefersActualDrawAndRejectsIncompleteKan()
        {
            var a=Observation(new LegalActionOption(LegalActionKind.Discard,0,new TileId(12)), new LegalActionOption(LegalActionKind.Discard,0,new TileId(13)));
            var map=Local1300V4Encoder.MapCandidates(a,EncoderStage.Normal);
            Assert.Equal(1,map.PreferredCandidate(ModelTileMapping.DiscardSlot(new TileId(13))));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.MapCandidates(Observation(new LegalActionOption(LegalActionKind.Kan,0,new TileId(12))), EncoderStage.Normal));
        }
        [Fact] public void LastTurnPassHasStrictExceptionConditions()
        {
            var events = new List<VisibleEvent> { new VisibleEvent(VisibleEventKind.Start, 0, Tiles(0,13)),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] {new TileId(100)}), new VisibleEvent(VisibleEventKind.DealerDraw,0,new[] {new TileId(13)}) };
            for (int i=0;i<69;i++) events.Add(new VisibleEvent(VisibleEventKind.Draw,1,Array.Empty<TileId>()));
            events.Add(new VisibleEvent(VisibleEventKind.Discard,1,new[] {new TileId(120)},tsumogiri:true));
            var o=Observation(new LegalActionOption(LegalActionKind.Pass,0));
            var frame=new SeatFrame(o,new VisibleHistory("session",Key,2,3,1000,RoundPhase.Discard,new long[]{25000,25000,25000,25000},0,events));
            var map=Local1300V4Encoder.MapCandidates(o,EncoderStage.Normal); var native=new bool[46];
            Assert.True(Local1300V4Encoder.TryLastTurnPass(frame,map,native,out int index)); Assert.Equal(0,index);
            native[45]=true; Assert.False(Local1300V4Encoder.TryLastTurnPass(frame,map,native,out _));
            Assert.Throws<InvalidOperationException>(()=>map.Intersect(new bool[46]));
        }
        [Fact] public void UnsupportedCandidateRejectsTheEntireWindowEvenInSecondaryStage()
        {
            var a=Observation(new LegalActionOption(LegalActionKind.Riichi,0,new TileId(12)),new LegalActionOption(LegalActionKind.Other,0));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.MapCandidates(a,EncoderStage.Normal));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.MapCandidates(a,EncoderStage.Riichi));
        }
    }
}
