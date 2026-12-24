using System;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Mahjong.Client;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    public sealed class OpeningShuffleLocalHostTests
    {
        [Fact]
        public async Task FreshOpeningOriginIsSingleUseAndColdRecoveryIsNotFresh()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            ITableChannel first = await harness.OpenChannelAsync(ct);
            var origin = Assert.IsAssignableFrom<ILocalFreshOpeningSource>(first);
            Assert.True(origin.TryConsumeFreshOpening(out ulong version, out ulong sequence));
            Assert.Equal(0UL, version);
            Assert.Equal(0UL, sequence);
            Assert.False(origin.TryConsumeFreshOpening(out _, out _));
            Assert.True(origin.IsInitialOpeningConnection);
            await first.CloseAsync(new TableChannelCloseReason("ORIGIN_TEST_TRANSIENT", false), ct);
            Assert.False(origin.IsInitialOpeningConnection);
            await first.CloseAsync(new TableChannelCloseReason("ORIGIN_TEST_DONE", true), ct);

            ITableChannel recovered = await harness.OpenChannelAsync(ct);
            var recoveryOrigin = Assert.IsAssignableFrom<ILocalFreshOpeningSource>(recovered);
            Assert.False(recoveryOrigin.TryConsumeFreshOpening(out _, out _));
            Assert.False(recoveryOrigin.TryConsumeFreshOpening(out _, out _));
            await recovered.CloseAsync(new TableChannelCloseReason("ORIGIN_TEST_RECOVERED", true), ct);
        }

        [Fact]
        public void PreparationReturnsAuthorityRejectionReasonsWithoutAcceptingInvalidChoices()
        {
            var clock = new ManualClock();
            var preparation = new LocalOpeningPreparation(clock, 42);
            Assert.Equal(LocalOpeningSubmitResult.InvalidTarget, preparation.SubmitHuman((ShuffleTarget)255, false));
            Assert.Equal(3, preparation.ReadyCount);
            Assert.Equal(LocalOpeningSubmitResult.Accepted, preparation.SubmitHuman(null, false));
            Assert.Equal(LocalOpeningSubmitResult.AlreadySubmitted, preparation.SubmitHuman(null, false));
            preparation.FinalizeSelections();
            Assert.Equal(LocalOpeningSubmitResult.Frozen, preparation.SubmitHuman(null, false));

            var expired = new LocalOpeningPreparation(clock, 42);
            clock.MonotonicMillis += 10_000;
            Assert.Equal(LocalOpeningSubmitResult.Expired, expired.SubmitHuman(null, false));
            Assert.Equal(3, expired.ReadyCount);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AnimalClubComputerOpeningUsesTheRoleBudget(bool enabled)
        {
            int targets = 0;
            for (int seed = 0; seed < 1000; seed++)
            {
                var prep = new LocalOpeningPreparation(new ManualClock(), seed, enabled);
                Assert.True(prep.TrySubmitHuman(null, false));
                var plans = prep.FinalizeSelections();
                for (int seat = 1; seat <= 3; seat++)
                {
                    Assert.False(plans[seat]!.SeeThrough);
                    if (plans[seat]!.Target.HasValue) targets++;
                    Assert.Equal(plans[seat]!.Target.HasValue ? 30 : 0, plans[seat]!.Cost());
                }
            }
            if (enabled) Assert.InRange(targets, 500, 700);
            else Assert.Equal(0, targets);
        }

        [Fact]
        public void FourSeatPreparationEndsEarlyOrAtTenSecondDeadline()
        {
            var earlyClock = new ManualClock();
            var early = new LocalOpeningPreparation(earlyClock, 42);
            Assert.Equal(3, early.ReadyCount);
            Assert.Equal(10_000L, early.RemainingMilliseconds);
            Assert.False(early.CanFinalize);
            Assert.True(early.TrySubmitHuman(ShuffleTarget.Kokushi, seeThrough: true));
            Assert.Equal(4, early.ReadyCount);
            Assert.True(early.CanFinalize);
            Assert.Equal(40, early.FinalizeSelections()[0]!.Cost());
            Assert.False(early.TrySubmitHuman(null, false));

            var timeoutClock = new ManualClock();
            var timeout = new LocalOpeningPreparation(timeoutClock, 42);
            timeoutClock.MonotonicMillis += 10_000L;
            Assert.Equal(0L, timeout.RemainingMilliseconds);
            Assert.True(timeout.CanFinalize);
            Assert.Null(timeout.FinalizeSelections()[0]);
            Assert.False(timeout.TrySubmitHuman(ShuffleTarget.Daisuushii, false));
        }

        [Fact]
        public void SeeThroughSuppressesOtherTargetsButChargesEveryOriginalChoice()
        {
            var environment = new DeterministicEnvironment().Create();
            var options = new LocalTableHostOptions
            {
                RoomId = "four-seat-opening",
                Environment = environment,
                OpeningSelections = new ShuffleSelection?[]
                {
                    new ShuffleSelection(ShuffleTarget.Daisuushii),
                    new ShuffleSelection(null, seeThrough: true),
                    new ShuffleSelection(ShuffleTarget.ChinitsuMan),
                    null
                }
            };
            RoundStateMachine resolved = new LocalSnapshotFacts(environment, environment.ResolveClock(), options)
                .CreateInitialRound(options);
            var baselineEnvironment = new DeterministicEnvironment().Create();
            var baselineOptions = new LocalTableHostOptions
            {
                RoomId = options.RoomId,
                Environment = baselineEnvironment
            };
            RoundStateMachine baseline = new LocalSnapshotFacts(
                baselineEnvironment, baselineEnvironment.ResolveClock(), baselineOptions)
                .CreateInitialRound(baselineOptions);
            Assert.Equal(
                Enumerable.Range(0, TileId.Count).Select(i => baseline.Tiles.PositionOf(new TileId(i))),
                Enumerable.Range(0, TileId.Count).Select(i => resolved.Tiles.PositionOf(new TileId(i))));
            var ledger = LocalSnapshotFacts.CreateInitialCheatState(options).Ledger;
            Assert.Equal(new[] { 90, 110, 90, 120 }, ledger.Balances);
            Assert.Equal(3, ledger.Entries.Count);
        }

        [Theory]
        [InlineData(ShuffleTarget.Kokushi)]
        [InlineData(ShuffleTarget.ChinitsuMan)]
        [InlineData(ShuffleTarget.Daisangen)]
        [InlineData(ShuffleTarget.Daisuushii)]
        [InlineData(ShuffleTarget.ChinitsuSou)]
        [InlineData(ShuffleTarget.ChinitsuPin)]
        public void EveryUiTargetCreatesOneValidDealtRound(ShuffleTarget target)
        {
            var environment = new DeterministicEnvironment().Create();
            var options = new LocalTableHostOptions
            {
                RoomId = "target-round-" + target,
                OpeningShuffleTarget = target,
                Environment = environment
            };
            RoundStateMachine round = new LocalSnapshotFacts(environment, environment.ResolveClock(), options)
                .CreateInitialRound(options);
            Assert.True(TilePositionMap.Validate(round.Tiles).IsValid);
            Assert.Equal(90, LocalSnapshotFacts.CreateInitialCheatState(options).Ledger.BalanceOf(0));
        }

        [Fact]
        public async Task SelectedOpeningShuffleShapesOneConservedRoundAndChargesOnceAcrossRecovery()
        {
            await using var harness = new P41Harness();
            harness.Options.AutoPlay = false;
            harness.Options.OpeningShuffleTarget = ShuffleTarget.Daisuushii;
            var baselineEnvironment = new DeterministicEnvironment().Create();
            var baselineOptions = new LocalTableHostOptions
            {
                RoomId = harness.Options.RoomId,
                Environment = baselineEnvironment
            };
            RoundStateMachine unshaped = new LocalSnapshotFacts(
                baselineEnvironment, baselineEnvironment.ResolveClock(), baselineOptions)
                .CreateInitialRound(baselineOptions);
            RoundStateMachine first;
            await using (LocalTableRuntime runtime = await LocalTableRuntime.OpenAsync(
                harness.Options, TestContext.Current.CancellationToken))
            {
                first = runtime.ActorForTest.GetRoundStateForHost();
                Assert.True(TilePositionMap.Validate(first.Tiles).IsValid);
                Assert.NotEqual(
                    unshaped.Tiles.TilesInZone(TileZone.Hand, 0).Select(tile => tile.Value).OrderBy(value => value),
                    first.Tiles.TilesInZone(TileZone.Hand, 0).Select(tile => tile.Value).OrderBy(value => value));
                Assert.NotEqual(
                    ShuffleSlots.Draws(0, 0, ShuffleSlots.DefaultPlannedDraws)
                        .Select(slot => unshaped.Tiles.TileAt(TilePosition.Wall(slot)).Value),
                    ShuffleSlots.Draws(0, 0, ShuffleSlots.DefaultPlannedDraws)
                        .Select(slot => first.Tiles.TileAt(TilePosition.Wall(slot)).Value));
                var ledger = runtime.ActorForTest.GetCheatLedgerForHost();
                Assert.Equal(new[] { 90, 120, 120, 120 }, ledger.Balances);
                Assert.Single(ledger.Entries);
                Assert.Equal(-30, ledger.Entries[0].Amount);
                Assert.Equal("TOUTIANHUANRI", ledger.Entries[0].Reason);
            }

            // The selected target belongs to the one-time creation request; the save
            // contains the resulting wall and charge, so recovery needs no new target.
            harness.Options.OpeningShuffleTarget = null;
            harness.Clock.UtcNowMs += 500L;
            harness.Clock.MonotonicMillis += 500L;
            await using LocalTableRuntime reopened = await LocalTableRuntime.OpenAsync(
                harness.Options, TestContext.Current.CancellationToken);
            RoundStateMachine restored = reopened.ActorForTest.GetRoundStateForHost();
            Assert.True(TilePositionMap.Validate(restored.Tiles).IsValid);
            Assert.Equal(
                Enumerable.Range(0, TileId.Count).Select(i => first.Tiles.PositionOf(new TileId(i))),
                Enumerable.Range(0, TileId.Count).Select(i => restored.Tiles.PositionOf(new TileId(i))));
            var recoveredLedger = reopened.ActorForTest.GetCheatLedgerForHost();
            Assert.Equal(new[] { 90, 120, 120, 120 }, recoveredLedger.Balances);
            Assert.Single(recoveredLedger.Entries);
        }

        [Fact]
        public void InvalidOpeningTargetIsRejectedBeforeCreatingRound()
        {
            var options = new LocalTableHostOptions
            {
                SaveDirectory = System.IO.Path.GetTempPath(),
                RoomId = "opening-target-invalid",
                OwnerInstanceId = "opening-target-test",
                OpeningShuffleTarget = (ShuffleTarget)255
            };
            Assert.Throws<LocalTableException>(() => options.Validate());
        }
    }
}
