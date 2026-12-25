using System;
using System.Linq;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P31CurveTests
    {
        private static EncoderDiagnostic Read(SeatFrame frame) => Local1300V4Encoder.DiagnoseMultiStep(
            frame, EncoderStage.Normal, TestContext.Current.CancellationToken);

        [Theory]
        [InlineData(true,  0, 1.0,        0.6635535)]
        [InlineData(true,  1, 0.87533677, 0.30817294)]
        [InlineData(true,  2, 0.7669095,  0.20843273)]
        [InlineData(false, 0, 1.0,        0.6428945)]
        [InlineData(false, 1, 0.836041,   0.266087)]
        [InlineData(false, 2, 0.732060,   0.181434)]
        public void EastPonMatchesIndependentWindow(bool beforeDiscard, int distance, double ready, double win)
        {
            var f = P31OpenRound.Make(distance, true, beforeDiscard);
            var d = Read(f);
            Assert.Equal(LayoutStatus.LayoutUnverified, d.Status);
            Assert.Equal(beforeDiscard ? 17 : 16, d.ForecastTurns);
            Assert.InRange(Math.Abs(d.ReadRow(961)[33] - ready), 0, 0.000002);
            Assert.InRange(Math.Abs(d.ReadRow(978)[33] - win), 0, 0.000002);
            if (!beforeDiscard)
            {
                for (int r = 961; r < 995; r++)
                    Assert.Single(d.ReadRow(r).Distinct());
            }
            for (int i = 0; i < 17; i++)
            {
                if (i >= d.ForecastTurns - distance) Assert.Equal(0f, d.ReadRow(978 + i)[33]);
                if (distance != 0 && i > d.ForecastTurns - distance) Assert.Equal(0f, d.ReadRow(961 + i)[33]);
            }
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        public void OpenHandCanReachTenpaiWithoutBeingAbleToWin(int distance)
        {
            var noYaku = Read(P31OpenRound.Make(distance, false, true));
            var east = Read(P31OpenRound.Make(distance, true, true));
            Assert.True(east.ReadRow(978)[33] > 0);
            for (int i = 0; i < 17; i++)
            {
                Assert.Equal(east.ReadRow(961 + i)[33], noYaku.ReadRow(961 + i)[33]);
                Assert.Equal(0f, noYaku.ReadRow(978 + i)[33]);
            }
        }

        [Theory]
        [InlineData(1004, 1, 0.7070863, 0.119848)]
        [InlineData(1005, 4, 0.51010233, 0.12263339)]
        [InlineData(1007, 0, 0.2200791, 0.020982446)]
        [InlineData(1014, 8, 0.1704233, 0.008517636)]
        [InlineData(1015, 5, 0.0820097, 0.0025091728)]
        [InlineData(1006, 0, 0.260002, 0.038096)]
        public void ClosedMultiStepMatchesIndependentWindow(int seed, int cut, double ready, double win)
        {
            var d = Read(P3SyntheticRound.Create(seed));
            Assert.InRange(Math.Abs(d.ReadRow(961)[cut] - ready), 0, 0.000002);
            Assert.InRange(Math.Abs(d.ReadRow(978)[cut] - win), 0, 0.000002);
        }

        [Theory]
        [InlineData(3)]
        [InlineData(7)]
        [InlineData(11)]
        [InlineData(15)]
        public void ThreeAwayIsBoundedAndKeepsAllProbabilityRows(int scenario)
        {
            var f = P31OpenRound.Make(3, (scenario & 4) == 0, scenario < 8);
            var d = Read(f);
            Assert.Equal(CurveStatus.ChoiceSensitive, d.ProbabilityStatus);
            Assert.True(d.ReadRow(978)[33] > 0);
            for (int i = 0; i < 17; i++)
            {
                var ready = d.ReadRow(961 + i);
                var win = d.ReadRow(978 + i);
                for (int t = 0; t < 34; t++)
                {
                    Assert.InRange(ready[t], 0f, 1f);
                    Assert.InRange(win[t], 0f, ready[t]);
                    if (i + 3 >= d.ForecastTurns) Assert.Equal(0f, win[t]);
                    if (i + 3 > d.ForecastTurns) Assert.Equal(0f, ready[t]);
                }
            }
            Assert.False(d.WasWritten(995));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(f, EncoderStage.Normal));
        }

        [Theory]
        [InlineData(3, 0.6866643, 0.1768607, 0.097646214)]
        [InlineData(6, 0.6789486, 0.03813183, 0.022565514)]
        [InlineData(7, 0.58118576, 0.02492116, 0.012839183)]
        [InlineData(11, 0.6499783, 0.15346065, 0.07876251)]
        [InlineData(14, 0.6341759, 0.022633089, 0.012730254)]
        [InlineData(15, 0.53811014, 0.014494399, 0.006919089)]
        public void OpenContinuationChoiceMatchesReference(int scenario, double ready, double win, double later)
        {
            var d = Read(P31OpenRound.Make(scenario % 4, (scenario & 4) == 0, scenario < 8));
            Assert.InRange(Math.Abs(d.ReadRow(961)[33] - ready), 0, 0.000002);
            Assert.InRange(Math.Abs(d.ReadRow(978)[33] - win), 0, 0.000002);
            Assert.InRange(Math.Abs(d.ReadRow(982)[33] - later), 0, 0.000002);
        }

        [Fact]
        public void EndOfDrawHorizonHasNoFutureProbability()
        {
            var d = Read(P3SyntheticRound.Create(26009));
            Assert.Equal(CurveStatus.NoFutureTurns, d.ProbabilityStatus);
            for (int row = 961; row < 995; row++)
                Assert.All(d.ReadRow(row), value => Assert.Equal(0f, value));
        }

        [Fact]
        public void ResourceLimitPreservesTheOriginalDiagnosticAndNeverFakesAZero()
        {
            var f = P3SyntheticRound.Create(1004);
            var limited = Local1300V4Encoder.DiagnoseMultiStep(f, EncoderStage.Normal,
                TestContext.Current.CancellationToken, maxStates: 1);
            Assert.Equal(CurveStatus.StateLimit, limited.ProbabilityStatus);
            Assert.True(limited.WasWritten(961));
            Assert.False(limited.WasWritten(978));
            Assert.Throws<InvalidOperationException>(() => limited.ReadRow(978));
            Assert.Throws<OperationCanceledException>(() =>
                Local1300V4Encoder.DiagnoseMultiStep(f, EncoderStage.Normal, new CancellationToken(true)));
        }

        [Fact]
        public void OptimizedTargetMasksMatchTheEnumeratedModelIncludingSpecialHands()
        {
            var stop = TestContext.Current.CancellationToken;
            void Check(SeatFrame f)
            {
                var fast = new ForecastShapes(f, stop);
                var exhaustive = new HandAnalyzer.ModelShape(f, stop);
                int[] counts = new SeatTileCounts(f).Closed;
                int baseline = exhaustive.AfterCut(-1);
                Assert.Equal(baseline, fast.Distance(counts));
                ulong cuts = fast.PreservingCuts(counts);
                for (int t = 0; t < 34; t++)
                {
                    if (counts[t] == 0) continue;
                    int after = exhaustive.AfterCut(t);
                    Assert.Equal(after == baseline, (cuts & (1UL << t)) != 0);
                    counts[t]--;
                    Assert.Equal(after, fast.Distance(counts));
                    Assert.Equal(exhaustive.Improving(t, after), fast.Improving(counts));
                    counts[t]++;
                }
            }
            for (int i = 1000; i < 1016; i++) Check(P3SyntheticRound.Create(i));
            for (int d = 0; d < 4; d++) Check(P31OpenRound.Make(d, true, true));
        }
    }
}
