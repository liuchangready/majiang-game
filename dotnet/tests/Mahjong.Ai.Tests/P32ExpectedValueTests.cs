using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P32ExpectedValueTests
    {
        private static EncoderDiagnostic Read(SeatFrame frame) => Local1300V4Encoder.DiagnoseExpectedValue(
            frame, EncoderStage.Normal, TestContext.Current.CancellationToken);

        private static void Near(float actual, double expected) =>
            Assert.InRange(Math.Abs(actual - expected), 0, 1e-6 + 1e-5 * Math.Abs(expected));

        private static void Broadcast(EncoderDiagnostic d, int row, double expected) =>
            Assert.All(d.ReadRow(row), value => Near(value, expected));

        [Fact]
        public void MaximumOutsAndMaximumValueCanBeDifferent()
        {
            var d = Read(P3SyntheticRound.Create(1006));
            Broadcast(d, 889, 0.0017506552);
            Broadcast(d, 890, 0.0058355173);
            Assert.Equal(1f, d.ReadRow(959).Sum());
            Assert.Equal(1f, d.ReadRow(959)[29]);
            Near(d.ReadRow(995)[3], 1);
            Near(d.ReadRow(995)[29], 0.9996299);
            Near(d.ReadRow(995)[30], 0.9996299);
            Assert.Equal(0f, d.ReadRow(995)[1]);
        }

        [Theory]
        [InlineData(0, 0.0072990875, 1, 0.8615151)]
        [InlineData(2, 0.0032720533, 0.9687062, 0.61148584)]
        [InlineData(3, 0.002573215, 0.9745828, 0.53734773)]
        [InlineData(4, 0, 0, 0)]
        [InlineData(7, 0.0007168227, 0.5214924, 0.2686686)]
        [InlineData(8, 0.0070718382, 1, 0.84680057)]
        [InlineData(11, 0.0020904602, 1, 0.5088376)]
        [InlineData(12, 0, 0, 0)]
        [InlineData(15, 0.00021741593, 1, 0.47736308)]
        public void OpenWindowUsesOneScaleForAllCutsAndTurns(int scenario, double maximum,
            double current, double later)
        {
            var d = Read(P31OpenRound.Make(scenario % 4, (scenario & 4) == 0, scenario < 8));
            Broadcast(d, 889, maximum);
            Broadcast(d, 890, maximum * 10 / 3);
            Near(d.ReadRow(995)[33], current);
            Near(d.ReadRow(999)[33], later);
            if (scenario >= 8) Broadcast(d, 959, 0);
            for (int i = 0; i < 17; i++)
            {
                var row = d.ReadRow(995 + i);
                if (scenario >= 8) Assert.Single(row.Distinct());
                if (maximum == 0 || i >= d.ForecastTurns) Assert.All(row, v => Assert.Equal(0, v));
                Assert.All(row, v => Assert.InRange(v, 0f, 1f));
            }
        }

        [Theory]
        [InlineData(true, 25000, 0.07847727, 0.88002473, 0.08130956)]
        [InlineData(false, 25000, 0.07035393, 0.95690876, 0.09341352)]
        [InlineData(false, 900, 0.04447806, 0.9566083, 0.08728693)]
        public void FirstTurnRedFiveAndRiichiBudget(bool first, long score, double maximum,
            double second, double final)
        {
            var d = Read(Dealer(first, false, score));
            Broadcast(d, 889, maximum);
            Near(d.ReadRow(995)[32], 1);
            Near(d.ReadRow(996)[32], second);
            Near(d.ReadRow(994 + d.ForecastTurns)[32], final);
        }

        [Theory]
        [InlineData(true, 0.48, 1.0)]
        [InlineData(false, 0.12, 0.4)]
        public void CompletedHandUsesOnlyCurrentPoints(bool first, double high, double low)
        {
            var d = Read(Dealer(first, true, 25000));
            Assert.Equal(CurveStatus.CompletedHand, d.ProbabilityStatus);
            Broadcast(d, 889, high);
            Broadcast(d, 890, low);
            for (int row = 891; row < 1012; row++) Broadcast(d, row, 0);
        }

        [Theory]
        [InlineData(1000, CurveStatus.HighDistance, 27)]
        [InlineData(26009, CurveStatus.NoFutureTurns, -1)]
        public void ZeroValueDoesNotInventACurve(int seed, CurveStatus status, int cut)
        {
            var d = Read(P3SyntheticRound.Create(seed));
            Assert.Equal(status, d.ProbabilityStatus);
            Broadcast(d, 889, 0);
            Broadcast(d, 890, 0);
            Assert.Equal(cut, Array.IndexOf(d.ReadRow(959).ToArray(), 1f));
            for (int row = 995; row < 1012; row++) Broadcast(d, row, 0);
        }

        [Fact]
        public void SubPointMaximumKeepsAbsoluteValueAndSuppressesRelativeCurve()
        {
            var d = Read(P3SyntheticRound.Create(26040));
            Assert.InRange(d.ReadRow(889)[0] * 100000, 0.37045f, 0.37055f);
            for (int i = 995; i < 1012; i++) Broadcast(d, i, 0);
        }

        [Fact]
        public void OnlyExplicitCompletedSearchPublishesValues()
        {
            var frame = P3SyntheticRound.Create(1004);
            var stop = TestContext.Current.CancellationToken;
            var limited = Local1300V4Encoder.DiagnoseExpectedValue(frame, EncoderStage.Normal, stop, 1);
            Assert.Equal(CurveStatus.StateLimit, limited.ProbabilityStatus);
            Assert.False(limited.WasWritten(889));
            Assert.False(limited.WasWritten(995));
            Assert.Throws<InvalidOperationException>(() => limited.ReadRow(1011));
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.DiagnoseExpectedValue(
                frame, EncoderStage.Normal, new CancellationToken(true)));
            Assert.False(Local1300V4Encoder.DiagnoseMultiStep(frame, EncoderStage.Normal, stop).WasWritten(995));
            Assert.Equal(LayoutStatus.LayoutUnverified, Read(frame).Status);
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(frame, EncoderStage.Normal));
        }

        [Fact]
        public void LateRonUsesTheTsumoEquivalentWithoutChangingSettlement()
        {
            TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);
            var hand = new[] { T(0), T(1), T(2), T(3), T(4,3), T(5), T(15), T(16), T(17),
                T(21), T(21,1), T(27), T(27,1) };
            var indicator = T(26);
            var events = new List<VisibleEvent> { new VisibleEvent(VisibleEventKind.Start, 0, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { indicator }) };
            var river = new List<AiVisibleDiscard>();
            // Keep both waits out of the river until the last opponent discards east.
            var deck = Enumerable.Range(0, 136).Where(i => i / 4 != 21 && i / 4 != 27)
                .Select(i => T(i / 4, i % 4)).Where(t => t != indicator && !hand.Contains(t))
                .Take(67).Append(T(27,2)).ToArray();
            for (int i = 0; i < deck.Length; i++)
            {
                int seat = i % 4;
                var tile = new[] { deck[i] };
                events.Add(new VisibleEvent(i == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw,
                    seat, seat == 0 ? tile : Array.Empty<TileId>()));
                events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, tile, tsumogiri: true));
                river.Add(new AiVisibleDiscard(seat, deck[i]));
            }
            var actions = new[] { new LegalActionOption(LegalActionKind.Ron, 0),
                new LegalActionOption(LegalActionKind.Pass, 0) };
            var key = new DecisionKey("p32", 0, "ron");
            var scores = new long[] { 25000, 25000, 25000, 25000 };
            var phase = RoundPhase.ResponseWindow;
            var observation = new AiObservation("s", key, 0, 1, 99, phase, 0, 1, 0, 0, 0, 2,
                hand, null, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), river,
                new[] { indicator }, scores, actions);
            var history = new VisibleHistory("s", key, 0, 1, 99, phase, scores, 0, events);
            var d = Read(new SeatFrame(observation, history));
            Assert.Equal(CurveStatus.NoFutureTurns, d.ProbabilityStatus);
            Broadcast(d, 889, 0.078);
            Broadcast(d, 890, 0.26);
            for (int row = 891; row < 1012; row++) Broadcast(d, row, 0);
        }

        private static SeatFrame Dealer(bool first, bool win, long score)
        {
            TileId T(int type, int copy = 0) => ModelTileMapping.ToTile(type, copy);
            var hand = new[] { T(0), T(0,1), T(0,2), T(3), T(4,3), T(5), T(15), T(16), T(17),
                T(21), T(21,1), T(27), T(27,1) };
            var events = new List<VisibleEvent> { new VisibleEvent(VisibleEventKind.Start, 0, hand),
                new VisibleEvent(VisibleEventKind.DoraRevealed, -1, new[] { T(2) }) };
            var discards = new List<AiVisibleDiscard>();
            if (!first)
            {
                int[] types = { 26, 28, 30, 29 };
                for (int seat = 0; seat < 4; seat++)
                {
                    var tile = new[] { T(types[seat]) };
                    events.Add(new VisibleEvent(seat == 0 ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw,
                        seat, seat == 0 ? tile : Array.Empty<TileId>()));
                    events.Add(new VisibleEvent(VisibleEventKind.Discard, seat, tile, tsumogiri: true));
                    discards.Add(new AiVisibleDiscard(seat, tile[0]));
                }
            }
            var draw = win ? T(27,2) : T(32);
            events.Add(new VisibleEvent(first ? VisibleEventKind.DealerDraw : VisibleEventKind.Draw, 0, new[] { draw }));
            var all = hand.Append(draw).ToArray();
            var actions = all.Select(t => new LegalActionOption(LegalActionKind.Discard, 0, t)).ToList();
            if (win) actions.Add(new LegalActionOption(LegalActionKind.Tsumo, 0));
            else if (score >= 1000) actions.Add(new LegalActionOption(LegalActionKind.Riichi, 0, draw));
            var key = new DecisionKey("p32", 0, "dealer");
            var scores = new long[] { score, 25000, 25000, 25000 };
            var o = new AiObservation("s", key, 0, 1, 99, RoundPhase.Discard, 0, 1, 0, 0, 0, first ? 69 : 65,
                all, draw, Array.Empty<AiVisibleMeld>(), Array.Empty<AiVisibleMeld>(), discards,
                new[] { T(2) }, scores, actions);
            return new SeatFrame(o, new VisibleHistory("s", key, 0, 1, 99, RoundPhase.Discard, scores, 0, events));
        }
    }
}
