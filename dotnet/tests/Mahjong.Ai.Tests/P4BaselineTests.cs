using System;
using System.Linq;
using System.Threading;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P4BaselineTests
    {
        private sealed class Runner : IModelRunner
        {
            public string ModelSha256 { get; set; } = Local1300V4Encoder.ModelSha256;
            public int Calls { get; private set; }
            public int Preferred { get; set; } = -1;
            public int InvalidCall { get; set; }
            public float InvalidScore { get; set; } = float.NaN;
            public bool CorruptMask { get; set; }
            public Action<int>? OnCall { get; set; }

            public void Run(ReadOnlySpan<float> observation, ReadOnlySpan<bool> mask,
                Span<float> scores, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Calls++;
                Assert.Equal(1012 * 34, observation.Length);
                Assert.Equal(46, mask.Length);
                Assert.Equal(46, scores.Length);
                Assert.False(mask[44]);
                Assert.True(mask.IndexOf(true) >= 0);
                for (int i = 0; i < scores.Length; i++)
                    scores[i] = mask[i] ? i == Preferred ? 1f : 0f : float.NegativeInfinity;
                if (Calls == InvalidCall) scores[mask.IndexOf(!CorruptMask)] = InvalidScore;
                OnCall?.Invoke(Calls);
            }
        }

        private static SeatFrame Frame(int id) => P4DecisionCases.Make(id).Frame;
        private static CancellationToken Token => TestContext.Current.CancellationToken;

        [Theory]
        [InlineData(900, 37, 32)]
        [InlineData(901, 42, 0)]
        [InlineData(902, 42, -1)]
        [InlineData(903, 43, -1)]
        [InlineData(904, 43, -1)]
        [InlineData(905, 38, -1)]
        [InlineData(906, 39, -1)]
        [InlineData(907, 40, -1)]
        [InlineData(908, 41, -1)]
        [InlineData(909, 42, -1)]
        [InlineData(910, 42, -1)]
        [InlineData(911, 0, -1)]
        [InlineData(912, 43, -1)]
        [InlineData(913, 36, -1)]
        [InlineData(914, 42, -1)]
        public void ScoresOnlySelectedStages(int id, int first, int next)
        {
            var frame = Frame(id);
            var runner = new Runner();
            var result = Local1300V4Encoder.DiagnoseBaseline(frame, runner, Token);
            Assert.Equal(LayoutStatus.LayoutUnverified, result.Status);
            Assert.Same(frame.Observation, result.Observation);
            Assert.Same(frame.Observation.LegalActions[result.CandidateIndex], result.Action);
            Assert.Equal(first, result.Primary!.BestSlot);
            Assert.Equal(next, result.Secondary?.BestSlot ?? -1);
            Assert.Equal(next == -1 ? 1 : 2, runner.Calls);
            Assert.Equal(runner.Calls, result.ModelCalls);
            Assert.False(result.LastTurnPass);
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(frame, EncoderStage.Normal));
        }

        [Theory]
        [InlineData(-1, 0)]
        [InlineData(9, 9)]
        public void MultipleKansUseChildSlotAndBreakTiesByLowestSlot(int preferred, int slot)
        {
            var result = Local1300V4Encoder.DiagnoseBaseline(Frame(901), new Runner { Preferred = preferred }, Token);
            Assert.Equal(EncoderStage.Kan, result.Secondary!.Stage);
            Assert.Equal(2, result.Secondary.Mask.Count(x => x));
            Assert.Equal(slot, ModelTileMapping.FromTile(result.Action.Tile!.Value));
        }

        [Fact]
        public void SameDiscardSlotPrefersDrawnPhysicalCopy()
        {
            var result = Local1300V4Encoder.DiagnoseBaseline(Frame(112), new Runner { Preferred = 27 }, Token);
            Assert.Equal(13, result.CandidateIndex);
            Assert.Equal(result.Observation.MyDrawnTileId, result.Action.Tile);
        }

        [Fact]
        public void OnlyLastDiscardCanBypassAnEmptyNativeMask()
        {
            var runner = new Runner();
            Assert.Throws<NoCommonActionException>(() => Local1300V4Encoder.DiagnoseBaseline(Frame(102), runner, Token));
            var pass = Local1300V4Encoder.DiagnoseBaseline(Frame(915), runner, Token);
            Assert.True(pass.LastTurnPass);
            Assert.Equal(LegalActionKind.Pass, pass.Action.Kind);
            Assert.Equal(0, pass.ModelCalls);
            Assert.Equal(0, runner.Calls);
        }

        [Fact]
        public void IncompleteObservationAndUnknownModelNeverReachRunner()
        {
            var runner = new Runner();
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.DiagnoseBaseline(Frame(1004), runner, Token, 1));
            runner.ModelSha256 = new string('0', 64);
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.DiagnoseBaseline(Frame(902), runner, Token));
            Assert.Equal(0, runner.Calls);
        }

        [Theory]
        [InlineData(1, false, float.NaN)]
        [InlineData(1, false, float.PositiveInfinity)]
        [InlineData(1, false, float.NegativeInfinity)]
        [InlineData(1, true, 0f)]
        [InlineData(2, true, float.NaN)]
        [InlineData(2, false, float.NaN)]
        public void RejectsMalformedScoresWithoutReturningPartialDecision(int call, bool masked, float score)
        {
            var runner = new Runner { InvalidCall = call, InvalidScore = score, CorruptMask = masked };
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.DiagnoseBaseline(Frame(901), runner, Token));
            Assert.Equal(call, runner.Calls);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void CancellationCannotPublishAnAction(int cancelAt)
        {
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Token);
            var runner = new Runner { OnCall = n => { if (n == cancelAt) stop.Cancel(); } };
            if (cancelAt == 0) stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.DiagnoseBaseline(Frame(900), runner, stop.Token));
            Assert.Equal(cancelAt, runner.Calls);
        }
    }
}
