using System;
using Mahjong.Unity.Table;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class WallSlotLayoutTests
    {
        [Theory]
        [InlineData(0, 1)]
        [InlineData(48, 1)]
        [InlineData(49, 2)]
        [InlineData(136, 3)]
        public void PagesFollowRemainingCount(int remaining, int pages)
        {
            Assert.Equal(pages, WallSlotLayout.PageCount(remaining));
            Assert.Equal(pages - 1, WallSlotLayout.ClampPage(99, remaining));
            Assert.Equal(0, WallSlotLayout.ClampPage(-1, remaining));
        }

        [Fact]
        public void CellsRoundTripAndRejectIncompleteLastColumn()
        {
            for (int i = 0; i < 51; i++)
            {
                Assert.True(WallSlotLayout.TryGetCell(i, 51, out int page, out int column, out int row));
                Assert.True(WallSlotLayout.TryGetRelativeSlot(page, column, row, 51, out int actual));
                Assert.Equal(i, actual);
            }
            Assert.False(WallSlotLayout.TryGetRelativeSlot(1, 0, 3, 51, out _));
            Assert.False(WallSlotLayout.TryGetCell(51, 51, out _, out _, out _));
            Assert.False(WallSlotLayout.TryGetRelativeSlot(0, 0, 0, 0, out _));
        }

        [Fact]
        public void AbsoluteSlotsKeepGapAfterNonzeroStart()
        {
            // An offer omits protected slot 64. Slot 65 must retain its physical cell.
            Assert.True(WallSlotLayout.TryGetAbsoluteCell(63, 60, 70, out _, out int beforeColumn, out int beforeRow));
            Assert.True(WallSlotLayout.TryGetAbsoluteCell(65, 60, 70, out _, out int afterColumn, out int afterRow));
            Assert.Equal((0, 3), (beforeColumn, beforeRow));
            Assert.Equal((1, 1), (afterColumn, afterRow));
            Assert.False(WallSlotLayout.TryGetAbsoluteCell(59, 60, 70, out _, out _, out _));
        }

        [Fact]
        public void InvalidCountsAreRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => WallSlotLayout.PageCount(-1));
            Assert.Throws<ArgumentOutOfRangeException>(() => WallSlotLayout.PageCount(137));
        }

        [Fact]
        public void FrozenOfferExpiresWithoutAnotherSnapshotAndFailsClosedDuringLifecycleAndPending()
        {
            var clock = new ManualTableClock();
            var mapper = new PlayerTableProjectionMapper(clock);
            var snapshot = P43TestData.PlayerSnapshot();
            var view = mapper.Project(P43TestData.View(snapshot));
            Assert.True(BeamSwapPresentationPolicy.IsUsable(view, clock.MonotonicMilliseconds, false, false, "beam-1"));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(view, clock.MonotonicMilliseconds, true, false, "beam-1"));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(view, clock.MonotonicMilliseconds, false, true, "beam-1"));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(view, clock.MonotonicMilliseconds, false, false, "other"));
            clock.Advance(6000);
            Assert.False(BeamSwapPresentationPolicy.IsUsable(view, clock.MonotonicMilliseconds, false, false, "beam-1"));
            snapshot.PrivateView.Control.ControlledByComputer = true;
            var takeover = new PlayerTableProjectionMapper(new ManualTableClock()).Project(P43TestData.View(snapshot));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(takeover, 0, false, false));
        }

        [Fact]
        public void CandidateIdentityIncludesKindIndexEntityAndId()
        {
            var original = new PlayerBeamSwapCandidateState(4, 19, PlayerBeamSwapSlotKind.Wall, 4, "a");
            Assert.True(BeamSwapPresentationPolicy.SameCandidate(original,
                new PlayerBeamSwapCandidateState(4, 19, PlayerBeamSwapSlotKind.Wall, 4, "a")));
            Assert.False(BeamSwapPresentationPolicy.SameCandidate(original,
                new PlayerBeamSwapCandidateState(4, 19, PlayerBeamSwapSlotKind.DeadWall, 4, "a")));
            Assert.False(BeamSwapPresentationPolicy.SameCandidate(original,
                new PlayerBeamSwapCandidateState(4, 16, PlayerBeamSwapSlotKind.Wall, 4, "a")));
            Assert.False(BeamSwapPresentationPolicy.SameCandidate(original,
                new PlayerBeamSwapCandidateState(4, 19, PlayerBeamSwapSlotKind.Wall, 4, "b")));
        }

        [Fact]
        public void ChangedBindingAndOfferDoNotReuseOldPrivateSelection()
        {
            var clock = new ManualTableClock();
            var snapshot = P43TestData.PlayerSnapshot();
            var mapper = new PlayerTableProjectionMapper(clock);
            var initial = mapper.Project(P43TestData.View(snapshot));
            Assert.True(BeamSwapPresentationPolicy.IsUsable(initial, 0, false, false, "beam-1"));
            var changedControl = mapper.Project(P43TestData.View(P43TestData.PlayerSnapshot(controlEpoch: 8)));
            Assert.NotEqual(BeamSwapPresentationPolicy.BindingKey(initial), BeamSwapPresentationPolicy.BindingKey(changedControl));
            snapshot.PrivateView.Cheat.BeamSwap.OfferId = "beam-2";
            var next = mapper.Project(P43TestData.View(snapshot));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(next, 0, false, false, "beam-1"));
            Assert.True(BeamSwapPresentationPolicy.IsUsable(next, 0, false, false, "beam-2"));
            var spectator = mapper.Project(P43TestData.View(snapshot, seat: -1, role: Mahjong.Contracts.ProtocolRole.Spectator));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(spectator, 0, false, false, "beam-2"));
            var reconnecting = mapper.Project(P43TestData.View(snapshot, state: Mahjong.Client.TableConnectionState.Reconnecting));
            Assert.False(BeamSwapPresentationPolicy.IsUsable(reconnecting, 0, false, false, "beam-2"));
            var reconnected = mapper.Project(P43TestData.View(snapshot, connectionEpoch: 2));
            Assert.NotEqual(BeamSwapPresentationPolicy.BindingKey(next), BeamSwapPresentationPolicy.BindingKey(reconnected));
        }
    }
}
