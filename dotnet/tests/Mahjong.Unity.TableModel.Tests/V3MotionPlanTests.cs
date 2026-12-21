using System;
using Mahjong.Unity.UI.Prototype;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class V3PublicCallPoseTests
    {
        [Theory]
        [InlineData(1, 4, -1)] [InlineData(2, 4, -1)] [InlineData(3, 4, -1)]
        [InlineData(1, 3, 0)] [InlineData(2, 3, 0)] [InlineData(3, 3, 0)]
        public void AnonymousContributorsDoNotCrossAtAnyFrame(int seat, int count, int called)
        {
            var ends = new V3MotionPose[count];
            for (int i = 0; i < count; i++)
            {
                float x = seat == 2 ? 700 - i * 30 : 200;
                float y = seat == 2 ? 120 : 400 - i * 30;
                ends[i] = new V3MotionPose(new V3MotionPoint(x - 10, y - 10), new V3MotionPoint(x + 10, y - 10),
                    new V3MotionPoint(x + 10, y + 10), new V3MotionPoint(x - 10, y + 10));
            }
            var starts = V3PublicCallFormation.Starts(ends, called, seat, new V3MotionPoint(540, 300), 1080, 600);
            for (int frame = 0; frame <= 20; frame++)
            {
                float t = frame / 20f; t = t * t * (3 - 2 * t);
                for (int i = 0; i < count; i++) for (int j = i + 1; j < count; j++)
                {
                    if (i == called || j == called) continue;
                    float ix = (starts[i].A.X + starts[i].C.X) * .5f * (1 - t) + (ends[i].A.X + ends[i].C.X) * .5f * t;
                    float iy = (starts[i].A.Y + starts[i].C.Y) * .5f * (1 - t) + (ends[i].A.Y + ends[i].C.Y) * .5f * t;
                    float jx = (starts[j].A.X + starts[j].C.X) * .5f * (1 - t) + (ends[j].A.X + ends[j].C.X) * .5f * t;
                    float jy = (starts[j].A.Y + starts[j].C.Y) * .5f * (1 - t) + (ends[j].A.Y + ends[j].C.Y) * .5f * t;
                    float separation = (float)Math.Sqrt((ix - jx) * (ix - jx) + (iy - jy) * (iy - jy));
                    Assert.True(separation >= 10, $"seat={seat} frame={frame} slots={i}/{j} separation={separation}");
                }
            }
        }

        [Fact]
        public void OppositeOrientedCallDoesNotCollapseHalfway()
        {
            var start = new V3MotionPose(new V3MotionPoint(490, 290), new V3MotionPoint(510, 290), new V3MotionPoint(510, 310), new V3MotionPoint(490, 310));
            var end = new V3MotionPose(new V3MotionPoint(510, 310), new V3MotionPoint(490, 310), new V3MotionPoint(490, 290), new V3MotionPoint(510, 290));
            var plan = new V3MotionPlan(1, 3, 1, 0, start, end, 200, kind: V3MotionKind.Kan, meldGroup: 0, meldSlot: 0);
            var middle = plan.Sample(100).Pose;
            float width = Math.Max(Math.Max(middle.A.X, middle.B.X), Math.Max(middle.C.X, middle.D.X)) - Math.Min(Math.Min(middle.A.X, middle.B.X), Math.Min(middle.C.X, middle.D.X));
            float height = Math.Max(Math.Max(middle.A.Y, middle.B.Y), Math.Max(middle.C.Y, middle.D.Y)) - Math.Min(Math.Min(middle.A.Y, middle.B.Y), Math.Min(middle.C.Y, middle.D.Y));
            Assert.True(width > 1 && height > 1, $"call face collapsed: {width}x{height}");
            Assert.Equal(start.A.X, plan.Sample(0).Pose.A.X);
            Assert.Equal(end.A.X, plan.Sample(200).Pose.A.X);
        }
    }

    public sealed class V3OpeningTimingTests
    {
        [Theory]
        [InlineData(0)] [InlineData(1)] [InlineData(2)] [InlineData(3)]
        public void FourBatchesAndDealerExtraAreSampledWithoutChangingState(int dealer)
        {
            long[] times = { 0, 160, 240, 320, 400, 480, 565, 700 };
            int[] expected = { 0, 4, 8, 12, 13, 13, 13, 13 };
            for (int i = 0; i < times.Length; i++)
            for (int seat = 0; seat < 4; seat++)
                Assert.Equal(expected[i] + (times[i] >= 480 && seat == dealer ? 1 : 0),
                    V3OpeningTiming.VisibleCount(seat, dealer, times[i]));
            Assert.Equal(53, V3OpeningTiming.VisibleCount(0, dealer, 700) +
                V3OpeningTiming.VisibleCount(1, dealer, 700) + V3OpeningTiming.VisibleCount(2, dealer, 700) +
                V3OpeningTiming.VisibleCount(3, dealer, 700));
        }

        [Fact]
        public void SamplingIsTimeBasedAndRejectsInvalidSeatsAndSlots()
        {
            Assert.Equal(32f, V3OpeningTiming.DealOffset(0, 160));
            Assert.Equal(0f, V3OpeningTiming.DealOffset(0, 235));
            Assert.InRange(V3OpeningTiming.DealOffset(13, 520), 0.01f, 31.99f);
            Assert.Equal(0f, V3OpeningTiming.DealOffset(13, 565));
            Assert.False(V3OpeningTiming.IndicatorFaceVisible(559));
            Assert.True(V3OpeningTiming.IndicatorFaceVisible(560));
            Assert.False(V3OpeningTiming.IsComplete(699));
            Assert.True(V3OpeningTiming.IsComplete(700));
            Assert.Throws<ArgumentOutOfRangeException>(() => V3OpeningTiming.VisibleCount(4, 0, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => V3OpeningTiming.VisibleCount(0, -1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => V3OpeningTiming.DealOffset(14, 0));
        }
    }

    public sealed class V3HandTransitionTests
    {
        [Fact]
        public void ExchangePairsPhysicalEntitiesAfterDisplaySorting()
        {
            Assert.True(V3HandTransition.TryPairExchange(new uint[] { 16, 17, 20, 52 },
                new uint[] { 52, 16, 19, 20 }, 17, 19, out int outgoing, out int incoming, out int[] remaining));
            Assert.Equal(1, outgoing); Assert.Equal(2, incoming);
            Assert.Equal(new[] { 3, 0, -1, 2 }, remaining);
        }

        [Fact]
        public void ExchangeRejectsAmbiguityAndDoesNotReturnPartialSlots()
        {
            Assert.False(V3HandTransition.TryPairExchange(new uint[] { 1, 2, 3 },
                new uint[] { 1, 4, 4 }, 2, 4, out int outgoing, out int incoming, out int[] remaining));
            Assert.Equal(-1, outgoing); Assert.Equal(-1, incoming); Assert.Empty(remaining);
            Assert.False(V3HandTransition.TryPairExchange(new uint[] { 1, 1, 3 }, new uint[] { 1, 4, 3 }, 1, 4, out _, out _, out _));
            Assert.False(V3HandTransition.TryPairExchange(new uint[] { 1, 2, 3 }, new uint[] { 1, 4, 5 }, 2, 4, out _, out _, out _));
            Assert.False(V3HandTransition.TryPairExchange(new uint[] { 1, 2, 3 }, new uint[] { 1, 2, 3 }, 2, 2, out _, out _, out _));
            Assert.False(V3HandTransition.TryPairExchange(new uint[] { 1, 2, 3 }, new uint[] { 1, 136, 3 }, 2, 136, out _, out _, out _));
        }

        [Fact]
        public void ClosedKanPairsAllFourEntitiesAndRejectsDuplicates()
        {
            Assert.True(V3HandTransition.TryPairClosedKan(new uint[] { 0, 16, 17, 18, 19, 4 },
                new uint[] { 4, 0 }, new uint[] { 19, 16, 18, 17 }, out int[] group, out int[] remaining));
            Assert.Equal(new[] { 4, 1, 3, 2 }, group);
            Assert.Equal(new[] { 5, 0 }, remaining);
            Assert.False(V3HandTransition.TryPairClosedKan(new uint[] { 0, 16, 17, 18, 19, 4 },
                new uint[] { 4, 0 }, new uint[] { 19, 16, 18, 18 }, out group, out remaining));
            Assert.Empty(group); Assert.Empty(remaining);
        }

        [Fact]
        public void OpenCallPairsPhysicalTilesAndRetainsDisplayOrder()
        {
            Assert.True(V3HandTransition.TryPairOpenCall(
                new uint[] { 0, 16, 17, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 },
                new uint[] { 12, 0, 3, 4, 5, 6, 7, 8, 9, 10, 11 },
                new uint[] { 17, 18, 16 }, 18, out int[] group, out int[] remaining));
            Assert.Equal(new[] { 2, -1, 1 }, group);
            Assert.Equal(new[] { 12, 0, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, remaining);
            Assert.True(V3HandTransition.TryPairOpenCall(new uint[] { 20, 21, 22, 9 },
                new uint[] { 9 }, new uint[] { 20, 21, 23, 22 }, 23, out group, out remaining));
            Assert.Equal(new[] { 0, 1, -1, 2 }, group);
        }

        [Fact]
        public void OpenCallRejectsAmbiguousAndNonconservingInputsWithoutPartialResults()
        {
            uint[] before = { 1, 2, 3, 4 };
            uint[] after = { 3, 4 };
            Assert.False(V3HandTransition.TryPairOpenCall(before, after, new uint[] { 1, 1, 5 }, 5, out int[] group, out int[] remaining));
            Assert.Empty(group); Assert.Empty(remaining);
            Assert.False(V3HandTransition.TryPairOpenCall(before, after, new uint[] { 1, 2, 6 }, 5, out _, out _));
            Assert.False(V3HandTransition.TryPairOpenCall(before, new uint[] { 3, 3 }, new uint[] { 1, 2, 5 }, 5, out _, out _));
            Assert.False(V3HandTransition.TryPairOpenCall(before, after, new uint[] { 1, 2, 5 }, 1, out _, out _));
            Assert.False(V3HandTransition.TryPairOpenCall(before, after, new uint[] { 1, 2, 136 }, 136, out _, out _));
        }

        [Fact]
        public void PairsPhysicalEntitiesAcrossInsertionAndPostMeldGap()
        {
            Assert.True(V3HandTransition.TryPair(new uint[] { 16, 17, 20, 52 },
                new uint[] { 16, 52, 20 }, 17, out int discarded, out int[] slots));
            Assert.Equal(1, discarded);
            Assert.Equal(new[] { 0, 3, 2 }, slots);

            Assert.True(V3HandTransition.TryPair(new uint[] { 1, 2, 3 },
                new uint[] { 1, 3 }, 2, out discarded, out slots));
            Assert.Equal(1, discarded);
            Assert.Equal(new[] { 0, 2 }, slots);

            Assert.True(V3HandTransition.TryPair(new uint[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 },
                new uint[] { 0, 1, 2, 3, 5, 6, 7, 8, 9, 10 }, 4, out discarded, out slots));
            Assert.Equal(4, discarded);
            Assert.Equal(new[] { 0, 1, 2, 3, 5, 6, 7, 8, 9, 10 }, slots);
        }

        [Fact]
        public void RejectsAmbiguousOrUnrelatedProjectionsWithoutLeakingPartialMapping()
        {
            Assert.False(V3HandTransition.TryPair(new uint[] { 1, 1, 2 },
                new uint[] { 1, 2 }, 1, out int discarded, out int[] slots));
            Assert.Equal(-1, discarded);
            Assert.Empty(slots);
            Assert.False(V3HandTransition.TryPair(new uint[] { 1, 2, 3 },
                new uint[] { 1, 4 }, 2, out discarded, out slots));
            Assert.Equal(-1, discarded);
            Assert.Empty(slots);
            Assert.False(V3HandTransition.TryPair(new uint[] { 1, 2, 3 },
                new uint[] { 1, 1 }, 2, out _, out _));
            Assert.False(V3HandTransition.TryPair(new uint[] { 1, 2, 136 },
                new uint[] { 1, 2 }, 136, out _, out _));
        }
    }
    public sealed class V3MotionPlanTests
    {
        [Fact]
        public void ConfirmedTimelineOrdersActualActionKindsAndRejectsOnlyAmbiguousTarget()
        {
            var input = new[] {
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentDiscard, 8, 1, 3, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.Dora, 8, 0, -1, 1, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, 7, 1, 2, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.PublicCall, 7, 0, 1, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, 9, 0, 3, 1, 1),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, 9, 1, 3, 1, 2),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, 9, 2, 3, 2, 3),
                new V3ConfirmedAction(V3ConfirmedActionKind.OwnCall, 10, 0, 0, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.OwnDiscard, 10, 1, 0, -1, 0) };
            var ordered = V3ConfirmedTimeline.Order(input);
            Assert.Equal(7, ordered.Count);
            Assert.Equal(new[] { V3ConfirmedActionKind.PublicCall, V3ConfirmedActionKind.OpponentAddedKan, V3ConfirmedActionKind.Dora,
                V3ConfirmedActionKind.OpponentDiscard, V3ConfirmedActionKind.OpponentAddedKan, V3ConfirmedActionKind.OwnCall, V3ConfirmedActionKind.OwnDiscard }, System.Linq.Enumerable.Select(ordered, x => x.Kind));
            Assert.Equal(new ulong[] { 7, 7, 8, 8, 9, 10, 10 }, System.Linq.Enumerable.Select(ordered, x => x.Sequence));
            Assert.Equal(new uint[] { 0, 1, 0, 1, 2, 0, 1 }, System.Linq.Enumerable.Select(ordered, x => x.Ordinal));
            Assert.Equal(new[] { 1, 2, -1, 3, 3, 0, 0 }, System.Linq.Enumerable.Select(ordered, x => x.Seat));
        }
        [Fact]
        public void ConfirmedTimelineRejectsCoordinateCollisionsWithoutDroppingOtherFacts()
        {
            var actions = new[] {
                new V3ConfirmedAction(V3ConfirmedActionKind.PublicCall, 2, 0, 1, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentAddedKan, 3, 0, 2, 0, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.Dora, 3, 0, -1, 1, 0),
                new V3ConfirmedAction(V3ConfirmedActionKind.OpponentDiscard, 4, 1, 3, 0, 0) };
            var ordered = V3ConfirmedTimeline.Order(actions);
            Assert.Equal(2, ordered.Count);
            Assert.Equal(V3ConfirmedActionKind.PublicCall, ordered[0].Kind);
            Assert.Equal(V3ConfirmedActionKind.OpponentDiscard, ordered[1].Kind);
            Assert.Empty(V3ConfirmedTimeline.Order(Array.Empty<V3ConfirmedAction>()));
        }
        [Fact]
        public void DoraVisibilityWaitsForItsOwnFlipAndRestoresAfterCancellation()
        {
            Assert.True(V3ConfirmedDoraVisibility.IsVisible(0, -1, 0, 1));
            Assert.False(V3ConfirmedDoraVisibility.IsVisible(1, -1, 0, 1));
            Assert.False(V3ConfirmedDoraVisibility.IsVisible(1, 1, 79, -1));
            Assert.True(V3ConfirmedDoraVisibility.IsVisible(1, 1, 80, -1));
            Assert.True(V3ConfirmedDoraVisibility.IsVisible(1, -1, 0, -1));
        }
        [Fact]
        public void WaitingQueueAndDoraPreventLaterActionsFromStartingAhead()
        {
            Assert.True(V3ConfirmedQueueAdmission.MustWait(false, true, 0));
            Assert.True(V3ConfirmedQueueAdmission.MustWait(false, false, 1));
            Assert.True(V3ConfirmedQueueAdmission.MustWait(true, false, 0));
            Assert.False(V3ConfirmedQueueAdmission.MustWait(false, false, 0));
        }
        [Fact]
        public void ConfirmedCoordinatesOrderSequencesAndOrdinals()
        {
            Assert.True(V3ConfirmedQueueAdmission.Compare(4, 0, 5, 0) < 0);
            Assert.True(V3ConfirmedQueueAdmission.Compare(5, 1, 5, 2) < 0);
            Assert.True(V3ConfirmedQueueAdmission.Compare(5, 2, 5, 1) > 0);
            Assert.Equal(0, V3ConfirmedQueueAdmission.Compare(5, 2, 5, 2));
        }
        [Fact]
        public void BeamPairUsesDistinctEntitiesOppositeArcsAndKeepsBlindFaceHidden()
        {
            var scheduler = new V3MotionScheduler();
            var incoming = new V3MotionPlan(19, 0, 5, 0, Pose(0), Pose(100), 240, 2, -1,
                kind: V3MotionKind.BeamIn, endFace: 34);
            var outgoing = new V3MotionPlan(17, 0, 5, 0, Pose(100), Pose(0), 240, 2, 4,
                kind: V3MotionKind.BeamOut, endFace: -1);
            Assert.True(scheduler.TryAdd(incoming, 1000));
            Assert.True(scheduler.TryAddCompanion(outgoing, 1000));
            Assert.Equal(-1, incoming.Face);
            Assert.True(incoming.Sample(0).DynamicOwnsTile);
            Assert.True(incoming.Sample(120).DynamicOwnsTile);
            Assert.NotEqual(incoming.Sample(120).Pose.A.Y, outgoing.Sample(120).Pose.A.Y);
            Assert.False(incoming.Sample(240).DynamicOwnsTile);
            Assert.True(scheduler.Advance(1240));
            Assert.Empty(scheduler.Tracks);
            Assert.False(scheduler.TryAdd(incoming, 1240));
        }

        [Fact]
        public void SleeveDeliveryLiftsThenReturnsToTheActualDestination()
        {
            var plan = new V3MotionPlan(19, 0, 6, 0, Pose(0), Pose(100), 200, 1, 34, kind: V3MotionKind.SleeveDraw);
            Assert.Equal(plan.Start.A.Y, plan.Sample(0).Pose.A.Y);
            Assert.True(plan.Sample(100).Pose.A.Y < plan.Start.A.Y);
            Assert.Equal(plan.End.A.Y, plan.Sample(200).Pose.A.Y);
            Assert.False(plan.Sample(200).DynamicOwnsTile);
        }

        [Fact]
        public void SidewaysGlyphTurnsOnlyDuringTheConfirmedFlightTail()
        {
            var plan = new V3MotionPlan(4, 0, 1, 0, Pose(0), Pose(10), endSideways: true);
            Assert.True(plan.EndSideways);
            Assert.Equal(0f, plan.GlyphTurn(.35f));
            Assert.InRange(plan.GlyphTurn(.675f), .499f, .501f);
            Assert.Equal(1f, plan.GlyphTurn(1f));
            Assert.False(plan.Sample(180).DynamicOwnsTile);
        }

        [Fact]
        public void SelectionRetargetsFromTheVisiblePositionAndSettlesOnCancellation()
        {
            var motion = new V3SelectionMotion();
            motion.Retarget(2, 25, 1000, 90);
            Assert.Equal(0f, motion.Lift(2, 1000));
            Assert.Equal(12.5f, motion.Lift(2, 1045));
            motion.Retarget(5, 25, 1045, 90);
            Assert.Equal(12.5f, motion.Lift(2, 1045));
            Assert.Equal(0f, motion.Lift(5, 1045));
            Assert.Equal(6.25f, motion.Lift(2, 1090));
            Assert.Equal(12.5f, motion.Lift(5, 1090));
            motion.Retarget(-1, 25, 1090, 90);
            Assert.Equal(12.5f, motion.Lift(5, 1090));
            Assert.Equal(0f, motion.Lift(5, 1180));
            Assert.False(motion.Active(1180));
            motion.Retarget(1, 9, 1180, 0);
            Assert.Equal(9f, motion.Lift(1, 1180));
            motion.Clear();
            Assert.Equal(0f, motion.Lift(1, 1180));
        }

        [Fact]
        public void PublicDrawIsAnonymousAndFinishesAtItsOwnEndpoint()
        {
            var draw = new V3PublicDrawMotion(2, Pose(0), Pose(20), 1000, 120);
            Assert.True(draw.Active(1119));
            Assert.False(draw.Active(1120));
            Assert.Equal(10f, draw.Sample(1060).A.X);
            Assert.Equal(20f, draw.Sample(1120).A.X);
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3PublicDrawMotion(0, Pose(0), Pose(1), 0, 120));
        }
        [Fact]
        public void RiverContourIncludesExposedLeftAndRightButNotInternalWalls()
        {
            var lowerLeft = new V3MotionPoint(650, 338);
            var upperLeft = new V3MotionPoint(650, 328);
            var lowerDepth = new V3MotionPoint(649.3f, 348);
            Assert.True(V3MotionContour.ExposedRiverEdge(3, 30, 31));
            Assert.True(V3MotionContour.Visible(lowerLeft, upperLeft, lowerDepth, true));
            Assert.False(V3MotionContour.ExposedRiverEdge(3, 31, 32));
            Assert.False(V3MotionContour.ExposedRiverEdge(1, 30, 32));
            Assert.True(V3MotionContour.ExposedRiverEdge(1, 31, 32));
            Assert.False(V3MotionContour.Visible(lowerLeft, upperLeft, lowerDepth, false));
        }
        private static V3MotionPose Pose(float x) => new V3MotionPose(
            new V3MotionPoint(x, 1), new V3MotionPoint(x + 1, 2),
            new V3MotionPoint(x + 2, 3), new V3MotionPoint(x + 3, 4));

        [Fact]
        public void ConflictingPhysicalClaimsRejectBothCoordinatesButKeepIndependentFacts()
        {
            var rejected = V3ConfirmedClaims.Rejected(new[] {
                new V3ConfirmedClaim(68, 7, 0), new V3ConfirmedClaim(68, 7, 1),
                new V3ConfirmedClaim(80, 8, 0), new V3ConfirmedClaim(90, 9, 0),
                new V3ConfirmedClaim(90, 10, 0) });
            Assert.Equal(4, rejected.Count);
            Assert.Contains((7ul, 0u), rejected); Assert.Contains((7ul, 1u), rejected);
            Assert.Contains((9ul, 0u), rejected); Assert.Contains((10ul, 0u), rejected);
            Assert.DoesNotContain((8ul, 0u), rejected);
            Assert.True(V3ConfirmedClaims.IsConsequence(7, 0, 10, 7, 1, 10));
            Assert.False(V3ConfirmedClaims.IsConsequence(7, 1, 10, 7, 0, 10));
            Assert.False(V3ConfirmedClaims.IsConsequence(7, 0, 10, 8, 0, 11));
            Assert.False(V3ConfirmedClaims.IsConsequence(7, 0, 0, 8, 0, 0));
        }

        [Fact]
        public void ClaimTakesOnlyMatchingDiscardAndKeepsHandCompanionsAndCoordinate()
        {
            var scheduler = new V3MotionScheduler(4);
            Assert.True(scheduler.TryAdd(new V3MotionPlan(4, 0, 12, 0, Pose(0), Pose(100)), 1000));
            Assert.True(scheduler.TryAddCompanion(new V3MotionPlan(13, 0, 12, 0, Pose(20), Pose(40), 250, 4, 3,
                kind: V3MotionKind.HandReorder), 1000));
            Assert.False(scheduler.TryTakeDiscard(4, 1, 13, 0));
            Assert.False(scheduler.TryTakeDiscard(4, 0, 12, 0));
            Assert.Equal(2, scheduler.Tracks.Count);
            Assert.True(scheduler.TryTakeDiscard(4, 0, 13, 0));
            Assert.Single(scheduler.Tracks);
            Assert.Equal(V3MotionKind.HandReorder, scheduler.Tracks[0].Plan.Kind);
            Assert.False(scheduler.TryTakeDiscard(4, 0, 14, 0));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(5, 1, 12, 0, Pose(0), Pose(10)), 1010));
        }

        [Fact]
        public void ConsumedOwnDiscardMayFinishItsIndependentHandReorder()
        {
            var scheduler = new V3MotionScheduler(4);
            var first = new V3MotionPlan(13, 0, 12, 1, Pose(20), Pose(40), 250, 0, 3, kind: V3MotionKind.HandReorder);
            var second = new V3MotionPlan(14, 0, 12, 1, Pose(30), Pose(50), 250, 1, 3, kind: V3MotionKind.HandReorder);
            Assert.False(scheduler.TryAddCompanion(second, 1000));
            Assert.True(scheduler.TryAdd(first, 1000));
            Assert.True(scheduler.TryAddCompanion(second, 1000));
            Assert.False(scheduler.TryAddCompanion(second, 1000));
            Assert.True(scheduler.Advance(1250));
            Assert.Empty(scheduler.Tracks);
        }

        [Fact]
        public void ConfirmedDiscardCanOwnDistinctCompanionSlotsUntilTheirDelayedEndpoint()
        {
            var scheduler = new V3MotionScheduler(4);
            var discard = new V3MotionPlan(4, 0, 12, 0, Pose(0), Pose(100));
            var merge = new V3MotionPlan(13, 0, 12, 0, Pose(20), Pose(40), 250, 4, 3,
                kind: V3MotionKind.HandReorder);
            Assert.False(scheduler.TryAddCompanion(merge, 1000));
            Assert.True(scheduler.TryAdd(discard, 1000));
            Assert.False(scheduler.TryAddCompanion(merge, 1001));
            Assert.True(scheduler.TryAddCompanion(merge, 1000));
            Assert.False(scheduler.TryAddCompanion(merge, 1000));
            Assert.Equal(20, merge.Sample(80).Pose.A.X);
            Assert.Equal(30, merge.Sample(165).Pose.A.X);
            Assert.True(merge.Sample(249).DynamicOwnsTile);
            Assert.False(merge.Sample(250).DynamicOwnsTile);
            Assert.True(scheduler.Advance(1180));
            Assert.Single(scheduler.Tracks);
            Assert.True(scheduler.Advance(1250));
            Assert.Empty(scheduler.Tracks);
        }

        [Fact]
        public void RiverAndHandSlotsHaveSeparateConflictDomainsButEntitiesRemainExclusive()
        {
            var scheduler = new V3MotionScheduler();
            var river = new V3MotionPlan(4, 0, 12, 0, Pose(0), Pose(1), riverIndex: 3);
            var hand = new V3MotionPlan(5, 0, 13, 0, Pose(0), Pose(1), riverIndex: 3, kind: V3MotionKind.Draw);
            Assert.True(scheduler.TryAdd(river, 0));
            Assert.True(scheduler.TryAdd(hand, 0));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(6, 0, 14, 0, Pose(0), Pose(1), riverIndex: 3), 0));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(4, 0, 14, 0, Pose(0), Pose(1), riverIndex: 4, kind: V3MotionKind.Draw), 0));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(7, 0, 14, 0, Pose(0), Pose(1), riverIndex: 3, kind: V3MotionKind.Draw), 0));
        }

        [Fact]
        public void SamplingIsRepeatableAndHandsOffAtExactEndpoint()
        {
            var plan = new V3MotionPlan(7, 0, 42, 2, Pose(0), Pose(100));
            Assert.Equal(0, plan.Sample(-1).Progress);
            Assert.True(plan.Sample(0).DynamicOwnsTile);
            Assert.Equal(50, plan.Sample(90).Pose.A.X);
            float first = plan.Sample(45).Pose.C.X;
            plan.Sample(140);
            Assert.Equal(first, plan.Sample(45).Pose.C.X);
            Assert.True(plan.Sample(179).DynamicOwnsTile);
            Assert.False(plan.Sample(180).DynamicOwnsTile);
            Assert.Equal(100, plan.Sample(180).Pose.A.X);
            Assert.Equal(103, plan.Sample(long.MaxValue).Pose.D.X);
            Assert.Equal((uint)7, plan.TileId);
            Assert.Equal((ulong)42, plan.EventSeq);
            Assert.Equal((uint)2, plan.EventOrdinal);
        }

        [Fact]
        public void ScheduledLaterEventDoesNotCompleteAnEarlierTrackInTheCurrentFrame()
        {
            var scheduler = new V3MotionScheduler();
            var call = new V3MotionPlan(12, 1, 20, 0, Pose(0), Pose(20), 200, 0, 3, kind: V3MotionKind.Pon, meldGroup: 0, meldSlot: 0);
            var draw = new V3MotionPlan(13, 0, 20, 1, Pose(0), Pose(40), 100, 1, 3, kind: V3MotionKind.RinshanDraw);
            Assert.True(scheduler.TryAdd(call, 1000));
            Assert.True(scheduler.TrySchedule(draw, 1000, 1200));
            Assert.Equal(2, scheduler.Tracks.Count);
            Assert.True(scheduler.Tracks[0].Sample(1100).DynamicOwnsTile);
            Assert.False(scheduler.Tracks[1].HasStarted(1100));
            Assert.True(scheduler.Tracks[1].HasStarted(1200));
            Assert.Equal(0, scheduler.Tracks[1].Sample(1100).Progress);
            Assert.True(scheduler.Advance(1200));
            Assert.Single(scheduler.Tracks);
            Assert.Equal((uint)13, scheduler.Tracks[0].Plan.TileId);
            Assert.Throws<ArgumentOutOfRangeException>(() => scheduler.TrySchedule(call, 1200, 1199));
        }

        [Fact]
        public void InvalidCoordinatesAndDurationAreRejected()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3MotionPlan(136, 0, 1, 0, Pose(0), Pose(1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3MotionPlan(1, 4, 1, 0, Pose(0), Pose(1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3MotionPlan(1, 0, 0, 0, Pose(0), Pose(1)));
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3MotionPlan(1, 0, 1, 0, Pose(0), Pose(1), 0));
        }

        [Fact]
        public void ConcurrentTracksKeepDistinctEntitiesAndSlotsUntilTheirOwnEndpoint()
        {
            var scheduler = new V3MotionScheduler(2);
            var a = new V3MotionPlan(12, 0, 20, 0, Pose(0), Pose(20), 100, 5, 3);
            var b = new V3MotionPlan(13, 0, 20, 1, Pose(0), Pose(40), 200, 6, 3);
            Assert.True(scheduler.TryAdd(a, 1000));
            Assert.False(scheduler.TryAdd(a, 1000));
            Assert.True(scheduler.TryAdd(b, 1000));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(14, 0, 21, 0, Pose(0), Pose(1)), 1000));
            Assert.Equal(2, scheduler.Tracks.Count);
            Assert.NotEqual(scheduler.Tracks[0].Plan.TileId, scheduler.Tracks[1].Plan.TileId);
            Assert.True(scheduler.Tracks[0].Sample(1099).DynamicOwnsTile);
            Assert.True(scheduler.Tracks[1].Sample(1099).DynamicOwnsTile);
            Assert.True(scheduler.Advance(1100));
            Assert.Single(scheduler.Tracks);
            Assert.Equal((uint)13, scheduler.Tracks[0].Plan.TileId);
            Assert.False(scheduler.TryAdd(new V3MotionPlan(13, 0, 21, 0, Pose(0), Pose(1), riverIndex: 7), 1100));
            Assert.False(scheduler.TryAdd(new V3MotionPlan(14, 0, 21, 0, Pose(0), Pose(1), riverIndex: 6), 1100));
            Assert.True(scheduler.Advance(1200));
            Assert.Empty(scheduler.Tracks);
            Assert.False(scheduler.TryAdd(a, 1200));
            scheduler.Clear();
            Assert.True(scheduler.TryAdd(a, 1200));
        }

        [Fact]
        public void LateAdmissionRetiresExpiredTrackBeforeCapacityAndPreservesWatermark()
        {
            var s = new V3MotionScheduler(1);
            var old = new V3MotionPlan(12, 0, 100, 0, Pose(0), Pose(1), 30, 0, 3);
            var next = new V3MotionPlan(13, 0, 101, 0, Pose(0), Pose(1), 100, 1, 3);
            Assert.True(s.TryAdd(old, 1000));
            Assert.False(s.TryAdd(next, 1029));
            Assert.True(s.TryAdd(next, 1030));
            Assert.Single(s.Tracks);
            Assert.True(s.Tracks[0].Sample(1030).DynamicOwnsTile);
            s.Cancel();
            Assert.False(s.TryAdd(old, 2000));
            s.Clear();
            Assert.True(s.TryAdd(old, 2000));
            Assert.False(s.TryAdd(old, 5000));
            Assert.Empty(s.Tracks);
        }

        [Fact]
        public void MarkStylesRespectConfirmedEndpointAndUseDifferentTimings()
        {
            var removed = new V3MotionPlan(1, 0, 1, 0, Pose(0), Pose(1), marked: true, endMarked: false);
            var added = new V3MotionPlan(2, 0, 2, 0, Pose(0), Pose(1), marked: false, endMarked: true);
            var retained = new V3MotionPlan(3, 0, 3, 0, Pose(0), Pose(1), marked: true, endMarked: true);
            Assert.Equal(0, removed.StartMarkOpacity(0));
            Assert.Equal(0, removed.EndMarkOpacity(1));
            Assert.Equal(0, added.StartMarkOpacity(0));
            Assert.Equal(0, added.EndMarkOpacity(0));
            Assert.Equal(1, added.EndMarkOpacity(1));
            Assert.Equal(.75f, retained.StartMarkOpacity(.25f));
            Assert.Equal(.25f, retained.EndMarkOpacity(.25f));
        }

        [Fact]
        public void PlanRetainsTheActualDisabledStartStyle()
        {
            var plan = new V3MotionPlan(13, 0, 8, 0, Pose(0), Pose(1), startDisabled: true);
            Assert.True(plan.StartDisabled);
            Assert.True(plan.Sample(0).DynamicOwnsTile);
            Assert.False(plan.Sample(180).DynamicOwnsTile);
        }

        [Fact]
        public void RedactedKanMovesFourAnonymousPosesWithoutTileIdentities()
        {
            var starts = new[] { Pose(0), Pose(10), Pose(20), Pose(30) };
            var ends = new[] { Pose(40), Pose(50), Pose(60), Pose(70) };
            var motion = new V3AnonymousKanMotion(2, 0, 8, 1, starts, ends, 100, 200);
            starts[0] = Pose(999); ends[0] = Pose(999);
            Assert.Equal(0f, motion.Sample(0, 100).A.X);
            Assert.Equal(20f, motion.Sample(0, 200).A.X);
            Assert.Equal(40f, motion.Sample(0, 300).A.X);
            Assert.True(motion.Active(299)); Assert.False(motion.Active(300));
            Assert.Null(typeof(V3AnonymousKanMotion).GetProperty("TileId"));
            Assert.Null(typeof(V3AnonymousKanMotion).GetProperty("Face"));
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3AnonymousKanMotion(0, 0, 8, 0, starts, ends, 100, 200));
            Assert.Throws<ArgumentOutOfRangeException>(() => new V3AnonymousKanMotion(1, 0, 8, 0, new[] { Pose(0) }, ends, 100, 200));
        }

        [Fact]
        public void OpponentMeldUsesAnInwardArcWithoutMovingItsEndpoints()
        {
            var plan = new V3MotionPlan(12, 1, 9, 0, Pose(10), Pose(50), 200,
                face: 3, kind: V3MotionKind.Pon, meldGroup: 0, meldSlot: 0);
            Assert.Equal(10f, plan.Sample(0).Pose.A.X);
            var middle = plan.Sample(100).Pose;
            Assert.InRange(middle.A.X, 30.1f, 42f);
            Assert.InRange(middle.A.Y, 1.1f, 13f);
            Assert.InRange(middle.D.X, 0f, 1080f); Assert.InRange(middle.D.Y, 0f, 600f);
            Assert.Equal(50f, plan.Sample(200).Pose.A.X);
        }
    }
}
