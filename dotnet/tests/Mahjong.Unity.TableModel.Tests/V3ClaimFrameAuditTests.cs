using System;
using Mahjong.Unity.Tests.PlayMode;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class V3ClaimFrameAuditTests
    {
        private static V3ClaimDraw Draw(int seat, int group, bool moving, float x, ulong seq = 10) =>
            new V3ClaimDraw(42, seat, group, moving, seq, 1, x, 0);
        private static V3ClaimFrame Frame(int n, params V3ClaimDraw[] draws) => new V3ClaimFrame(n, draws);
        private static string? Audit(params V3ClaimFrame[] frames) =>
            V3ClaimFrameAudit.Check(frames, 42, 0, 1, 2, 10, 1, 1, 3, 10, 45);

        [Fact]
        public void RiverToMovingClaimToMeldKeepsOneOwnerAndMoves()
        {
            Assert.Null(Audit(Frame(0, Draw(0, -1, false, 0)), Frame(1, Draw(1, 2, true, 2)),
                Frame(2, Draw(1, 2, true, 22)), Frame(3, Draw(1, 2, false, 24))));
            Assert.Null(Audit(Frame(0), Frame(1, Draw(1, 2, true, 2)),
                Frame(2, Draw(1, 2, true, 22)), Frame(3, Draw(1, 2, false, 24))));
        }
        [Fact]
        public void DuplicateRiverAndMeldAreRejected() => Assert.Equal("duplicate", Audit(
            Frame(0, Draw(0, -1, false, 0)), Frame(1, Draw(0, -1, false, 0), Draw(1, 2, true, 2)),
            Frame(2, Draw(1, 2, true, 22)), Frame(3, Draw(1, 2, false, 24))));
        [Fact]
        public void MissingHandoffFrameIsRejected() => Assert.Equal("missing", Audit(
            Frame(0, Draw(0, -1, false, 0)), Frame(1), Frame(2, Draw(1, 2, true, 22)), Frame(3, Draw(1, 2, false, 24))));
        [Fact]
        public void OtherTileMovementCannotProveCalledTileMovement() => Assert.Equal("called-tile-not-moving", Audit(
            Frame(0, Draw(0, -1, false, 0)), Frame(1, Draw(1, 2, true, 2), new V3ClaimDraw(43, 1, 2, true, 10, 1, 0, 0)),
            Frame(2, Draw(1, 2, true, 2), new V3ClaimDraw(43, 1, 2, true, 10, 1, 100, 0)), Frame(3, Draw(1, 2, false, 2))));
        [Fact]
        public void HandoffJumpAndWrongSequenceAreRejected()
        {
            Assert.Equal("handoff-jump", Audit(Frame(0, Draw(0, -1, true, 0)), Frame(1, Draw(1, 2, true, 100)),
                Frame(2, Draw(1, 2, true, 120)), Frame(3, Draw(1, 2, false, 120))));
            Assert.Equal("wrong-event", Audit(Frame(0), Frame(1, Draw(1, 2, true, 2, 11)),
                Frame(2, Draw(1, 2, true, 22)), Frame(3, Draw(1, 2, false, 24))));
        }
        [Theory]
        [InlineData(0, 1)] [InlineData(1, 2)] [InlineData(2, 3)] [InlineData(3, 1)]
        public void InFlightDiscardTransfersFromEverySourceIncludingPlayer(int source, int caller)
        {
            var frames = new[] { Frame(0, Draw(source, -1, true, 0, 8)),
                Frame(1, Draw(caller, 2, true, 3)), Frame(2, Draw(caller, 2, true, 23)),
                Frame(3, Draw(caller, 2, false, 24)) };
            Assert.Null(V3ClaimFrameAudit.Check(frames, 42, source, caller, 2, 10, 1, 1, 3, 10, 45));
        }
        [Fact]
        public void MissingRenderedFrameCannotBeSkipped() => Assert.Equal("frame-gap", Audit(
            Frame(0, Draw(0, -1, false, 0)), Frame(1, Draw(1, 2, true, 2)), Frame(3, Draw(1, 2, false, 24))));
        [Fact]
        public void EarlyStaticTargetAndUnlandedEndAreRejected()
        {
            Assert.Equal("target-too-early", Audit(Frame(0), Frame(1, Draw(1, 2, false, 0)),
                Frame(2, Draw(1, 2, true, 20)), Frame(3, Draw(1, 2, false, 21))));
            Assert.Equal("not-landed", Audit(Frame(0), Frame(1, Draw(1, 2, true, 0)),
                Frame(2, Draw(1, 2, true, 20)), Frame(3, Draw(1, 2, true, 21))));
        }
        [Fact]
        public void ReviewSequencesRejectDisappearancePrematureTargetReturnAndTailDuplicate()
        {
            V3ClaimFrame[] Good() => new[] { Frame(0, Draw(0, -1, false, 0)), Frame(1, Draw(0, -1, false, 0)),
                Frame(2, Draw(1, 2, true, 1)), Frame(3, Draw(1, 2, true, 12)), Frame(4, Draw(1, 2, true, 22)),
                Frame(5, Draw(1, 2, false, 24)), Frame(6, Draw(1, 2, false, 24)) };
            string? Check(V3ClaimFrame[] frames) => V3ClaimFrameAudit.Check(frames, 42, 0, 1, 2, 10, 1, 2, 6, 10, 45);
            Assert.Null(Check(Good()));
            var coalesced = Good(); coalesced[0] = Frame(0); coalesced[1] = Frame(1); Assert.Null(Check(coalesced));
            var missing = Good(); missing[1] = Frame(1); Assert.NotNull(Check(missing));
            var early = Good(); early[1] = Frame(1, Draw(1, 2, false, 24)); Assert.NotNull(Check(early));
            var backwards = Good(); backwards[3] = Frame(3, Draw(0, -1, false, 0)); Assert.NotNull(Check(backwards));
            var tail = new System.Collections.Generic.List<V3ClaimFrame>(Good()) { Frame(7, Draw(0, -1, false, 0), Draw(1, 2, false, 24)) };
            Assert.NotNull(Check(tail.ToArray()));
        }
        [Fact]
        public void AnonymousMotionRequiresSameSlotAcrossDistinctFrames()
        {
            var oneFrame = new[] { new V3AnonymousMotionSample(1, 0, 0, 0), new V3AnonymousMotionSample(1, 1, 50, 0),
                new V3AnonymousMotionSample(1, 2, 100, 0), new V3AnonymousMotionSample(1, 3, 150, 0) };
            Assert.False(V3ClaimFrameAudit.FindAnonymousMovement(oneFrame, 10, out _, out _));
            var still = new System.Collections.Generic.List<V3AnonymousMotionSample>(oneFrame);
            for (int slot = 0; slot < 4; slot++) still.Add(new V3AnonymousMotionSample(2, slot, slot * 50, 0));
            Assert.False(V3ClaimFrameAudit.FindAnonymousMovement(still, 10, out _, out _));
            still.Add(new V3AnonymousMotionSample(3, 2, 122, 0));
            Assert.True(V3ClaimFrameAudit.FindAnonymousMovement(still, 10, out int first, out int second));
            Assert.Equal(still[first].Slot, still[second].Slot);
            Assert.True(still[first].Frame < still[second].Frame);
        }
    }
}
