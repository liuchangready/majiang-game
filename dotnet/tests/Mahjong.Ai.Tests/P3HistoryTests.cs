using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P3HistoryTests
    {
        private static TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);
        private static readonly long[] Scores = { 25000, 25000, 25000, 25000 };
        private static EncoderDiagnostic Read(SeatFrame frame, EncoderStage stage = EncoderStage.Normal) =>
            Local1300V4Encoder.Diagnose(frame, stage, TestContext.Current.CancellationToken);

        // Independent V4 black-box digests over 958 rows. Event generator is
        // deterministic and the test uses only C#, including on a clean machine.
        [Theory]
        [InlineData(37000, "087fa82883426673ec1e397b8c86059508b0f91e3bd2e6391368fed7f948ca3b")]
        [InlineData(37001, "e4e9ff1f5da97c4a4cc7f462bc4e97cc7ac896f5a04f2430751bb66ff03ac3bb")]
        [InlineData(37002, "8b7d6f7b9574c1c0dac368039396651eb73767c603b47fdeb9467cd77299d15e")]
        [InlineData(37003, "a976e34321811bfb6c092d476d2642ac3e0b41d758d9073221b2b0d91fef398f")]
        [InlineData(37016, "e7ca09d356c028053cff790cc80bd361cbc39db24ec0a893cfc7a85d34c0a939")]
        [InlineData(37023, "b1e0185b8e5764d1f611d492807104626701b8194895b9f6c76b6b9a89553214")]
        [InlineData(37028, "bbb5ddcbddb6deeaca5191d5f30e8e6af4ea6f6836d6b5f811e2d9309cd128df")]
        [InlineData(37047, "8458af959642b1f1f81c7745c8eca813c0d1c15824813997643a7b3afa85f062")]
        public void SyntheticWindowMatchesReference(int seed, string expected)
        {
            var d = Read(P3SyntheticRound.Create(seed));
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            for (int row = 0; row <= 960; row++)
            {
                if (row is 889 or 890 or 959) continue;
                foreach (float value in d.ReadRow(row))
                    writer.Write((int)Math.Round(value * 100000d, MidpointRounding.ToEven));
            }
            Assert.Equal(958 * 34 * 4, stream.Length);
            Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant());
        }

        [Fact]
        public void IdentityAndCallerCopiesCannotInfluenceDiagnostics()
        {
            var first = Read(P3SyntheticRound.Create(1003, "a"));
            var other = Read(P3SyntheticRound.Create(1003, "b"));
            for (int row = 0; row < 1012; row++)
            {
                Assert.Equal(first.WasWritten(row), other.WasWritten(row));
                if (first.WasWritten(row)) Assert.Equal(first.ReadRow(row), other.ReadRow(row));
            }
            Assert.False(first.WasWritten(889));
            Assert.Throws<InvalidOperationException>(() => first.ReadRow(889));
            Assert.Throws<InvalidOperationException>(() => first.ReadRow(995));
            Assert.Equal(0f, first.ReadRow(893)[0]); // a fourth 1m is not a distinct pair
            Assert.Equal(1f, first.ReadRow(893)[1]);
        }

        [Fact]
        public void ClosedKanFeatureDoesNotAuthorizeAnAbsentCandidate()
        {
            var f = P3SyntheticRound.Create(26045);
            Assert.Equal(1f, Read(f).ReadRow(885)[17]);
            var slots = Local1300V4Encoder.MapCandidates(f.Observation, EncoderStage.Normal);
            Assert.Throws<InvalidOperationException>(() => slots.PreferredCandidate(42));
            Assert.Throws<InvalidOperationException>(() => Read(f, EncoderStage.Kan));
        }

        [Fact]
        public void CallsUseTheActualLastDiscardEvenWhenTheRiverIsGroupedBySeat()
        {
            var called = T(3);
            var regular = T(4);
            var red = T(4,3);
            var hand = new[] { regular, red, T(5), T(1), T(2), T(3,1), T(3,2), T(9), T(10), T(11), T(12), T(13), T(14) };
            var key = new DecisionKey("response", 1, "chi");
            var river = new[] { new AiVisibleDiscard(0, called), new AiVisibleDiscard(3, T(17)) };
            var candidates = new[] {
                new LegalActionOption(LegalActionKind.Chi, 1, called, "low", new[] { called, regular, T(5) }),
                new LegalActionOption(LegalActionKind.Chi, 1, called, "low-red", new[] { called, red, T(5) }),
                new LegalActionOption(LegalActionKind.Chi, 1, called, "mid", new[] { called, regular, T(2) }),
                new LegalActionOption(LegalActionKind.Chi, 1, called, "high", new[] { called, T(1), T(2) }),
                new LegalActionOption(LegalActionKind.Pon, 1, called, "pon", new[] { called, T(3,1), T(3,2) }),
                new LegalActionOption(LegalActionKind.Pass, 1) };
            AiObservation View(TileId target) => new AiObservation("s", key, 0, 1, 99, RoundPhase.ResponseWindow,
                3, 1, 0, 0, 0, 68, hand, null, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), river,
                new[] { T(15) }, Scores, candidates, new BasicAiContext(1,false,target,Array.Empty<BasicCandidateFacts>()));
            var map = Local1300V4Encoder.MapCandidates(View(called), EncoderStage.Normal);
            Assert.Equal(new[] { 38, 38, 39, 40, 41, 45 }, Enumerable.Range(0,6).Select(map.SlotForCandidate));
            Assert.Equal(1,map.PreferredCandidate(38));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.MapCandidates(View(T(17)), EncoderStage.Normal));
        }

        [Fact]
        public void RejectsAnIndicatorThatIsAbsentFromTheHistory()
        {
            var f = Ready();
            var history = new VisibleHistory("s", f.Observation.DecisionKey, 0, 1, 99, RoundPhase.Discard,
                Scores, 0, f.History.Events.Where(e => e.Kind != VisibleEventKind.DoraRevealed).ToArray());
            Assert.Throws<ArgumentException>(() => Read(new SeatFrame(f.Observation, history)));
        }

        [Fact]
        public void OneAwayCurveUsesTheChangingUnseenCount()
        {
            var d = Read(P3SyntheticRound.Create(1004));
            Assert.Equal(0.7070863f, d.ReadRow(961)[1], 5);
            Assert.Equal(0.8198238f, d.ReadRow(961)[16], 5);
            Assert.Equal(0f, d.ReadRow(977)[1]);
            Assert.False(d.WasWritten(978));
        }

        private static SeatFrame Ready()
        {
            var hand = new[] { T(0),T(0,1),T(0,2),T(3),T(4,3),T(5),T(15),T(16),T(17),T(21),T(21,1),T(27),T(27,1) };
            var draw = T(32);
            var key = new DecisionKey("r", 0, "ready");
            var events = new[] { new VisibleEvent(VisibleEventKind.Start, 0, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { T(2) }),
                new VisibleEvent(VisibleEventKind.DealerDraw, 0, new[] { draw }) };
            var all = hand.Append(draw).ToArray();
            var actions = all.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t))
                .Append(new LegalActionOption(LegalActionKind.Riichi, 0, draw)).ToArray();
            var o = new AiObservation("s", key, 0, 1, 99, RoundPhase.Discard, 0, 1, 0, 0, 0, 69,
                all, draw, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleDiscard>(),
                new[] { T(2) }, Scores, actions);
            return new SeatFrame(o, new VisibleHistory("s", key, 0, 1, 99, RoundPhase.Discard, Scores, 0, events));
        }

        [Fact]
        public void RiichiChildAndReadyCurveUseTheUnmodifiedParent()
        {
            var f = Ready();
            var child = Read(f, EncoderStage.Riichi);
            var parent = Read(f);
            Assert.Equal(1f, parent.ReadRow(879)[0]);
            Assert.Equal(0f, child.ReadRow(879)[0]);
            Assert.Equal(1f, child.ReadRow(878)[0]);
            Assert.Equal(0f, child.ReadRow(869)[0]);
            Assert.Equal(1f, child.ReadRow(874).Sum());
            Assert.Equal(1f, child.ReadRow(874)[32]);
            Assert.Equal(1f, child.ReadRow(877)[32]);
            Assert.Equal(1f, parent.ReadRow(860)[21]);
            Assert.Equal(1f, parent.ReadRow(860)[27]);
            Assert.Equal(1f, parent.ReadRow(959)[32]);
            Assert.Equal(0.45875168f, parent.ReadRow(978)[32], 6);
            Assert.Equal(0.03809524f, parent.ReadRow(994)[32], 6);
            Assert.Equal(3, f.History.Events.Count);
        }

        [Fact]
        public void PonSkipAndLateDoraRetainEventTimeFacts()
        {
            var hand = Enumerable.Range(0,13).Select(i => T(i)).ToArray();
            var called = T(21);
            var pon = new[] { called, T(21,1), T(21,2) };
            var closed = Enumerable.Range(0,4).Select(i => T(18,i)).ToArray();
            var empties = Array.Empty<TileId>();
            var a = T(14);
            var b = T(31);
            var events = new[] {
                new VisibleEvent(VisibleEventKind.Start,0,hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { T(26) }),
                new VisibleEvent(VisibleEventKind.DealerDraw,0,new[] { called }),
                new VisibleEvent(VisibleEventKind.Discard,0,new[] { called },tsumogiri:true),
                new VisibleEvent(VisibleEventKind.Pon,2,pon,0),
                new VisibleEvent(VisibleEventKind.Discard,2,new[] { a }),
                new VisibleEvent(VisibleEventKind.Draw,3,empties),
                new VisibleEvent(VisibleEventKind.ClosedKan,3,closed),
                new VisibleEvent(VisibleEventKind.DoraRevealed,-1,new[] { T(13,3) }),
                new VisibleEvent(VisibleEventKind.RinshanDraw,3,empties),
                new VisibleEvent(VisibleEventKind.RiichiDeclared,3,empties),
                new VisibleEvent(VisibleEventKind.Discard,3,new[] { b },tsumogiri:false),
                new VisibleEvent(VisibleEventKind.RiichiAccepted,3,empties),
                new VisibleEvent(VisibleEventKind.Draw,0,new[] { T(17) }) };
            var melds = new[] { new AiVisibleMeld(2,pon), new AiVisibleMeld(3,closed) };
            var key = new DecisionKey("r",0,"window");
            var o = new AiObservation("s",key,0,1,99,RoundPhase.Discard,0,1,0,0,1,66,
                hand.Append(T(17)).ToArray(), T(17),Array.Empty<AiVisibleMeld>(),melds,
                new[] { new AiVisibleDiscard(2,a),new AiVisibleDiscard(3,b,true) },
                new[] { T(26),T(13,3) },new long[] {25000,25000,25000,24000},
                new[] { new LegalActionOption(LegalActionKind.Discard,0,T(17)) });
            var d = Read(new SeatFrame(o,new VisibleHistory("s",key,0,1,99,RoundPhase.Discard,Scores,0,events)));
            Assert.Equal(1f,d.ReadRow(36)[21]);
            Assert.Equal(0f,d.ReadRow(135).Sum());
            Assert.Equal(1f,d.ReadRow(327)[21]);
            Assert.Equal(1f,d.ReadRow(328)[21]);
            Assert.Equal(1f,d.ReadRow(330)[14]);
            Assert.Equal(0f,d.ReadRow(332).Sum());
            Assert.Equal(1f,d.ReadRow(524)[18]);
            Assert.Equal(1f,d.ReadRow(834)[18]);
            Assert.Equal(1f,d.ReadRow(851)[31]);
            Assert.Equal(1f,d.ReadRow(856)[0]);
            Assert.Equal(1f,d.ReadRow(859)[0]);
            Assert.Equal(0.75f,d.ReadRow(835)[21]);
            Assert.Equal(66f/69,d.ReadRow(717)[0]);
        }
    }
}
