using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    /// <summary>
    /// M2-01 real-provider boundary verification: proves the ordinary candidate enumeration
    /// ceiling of <see cref="LocalCandidateProvider"/> (exact maximum 38 in response windows,
    /// witnessed by hand 333m4444m6666m77m on kamicha 5m) and confirms S02/S03/S10A sample
    /// candidate shapes match live authority candidate derivation.
    /// </summary>
    public sealed class M201RealCandidateBoundaryTests
    {
        [Fact]
        public void ExhaustiveCombinatorialSweepProvesResponseCandidateCeilingIsExactly38()
        {
            int maxTotal = 0;
            for (int cm2 = 0; cm2 <= 4; cm2++)
            {
                for (int cm1 = 0; cm1 <= 4; cm1++)
                {
                    for (int c0 = 0; c0 <= 3; c0++)
                    {
                        for (int cp1 = 0; cp1 <= 4; cp1++)
                        {
                            for (int cp2 = 0; cp2 <= 4; cp2++)
                            {
                                if (cm2 + cm1 + c0 + cp1 + cp2 > 13) continue;
                                int chi = (cm2 * cm1) + (cm1 * cp1) + (cp1 * cp2);
                                int pon = c0 >= 2 ? (c0 * (c0 - 1)) / 2 : 0;
                                int openKan = c0 >= 3 ? 1 : 0;
                                int ron = 1;  // upper bound
                                int pass = 1; // always present
                                int total = ron + pon + openKan + chi + pass;
                                if (total > maxTotal) maxTotal = total;
                            }
                        }
                    }
                }
            }

            Assert.Equal(38, maxTotal);
        }

        [Fact]
        public void RealLocalCandidateProviderProducesExact38ResponseCandidatesForS10AWitness()
        {
            // Seat 0 discards 5m (16). Seat 1 holds 333m (8,9,10), 4444m (12,13,14,15), 6666m (20,21,22,23), 77m (24,25).
            int[] seat0Hand = { 16, 0, 1, 2, 36, 37, 38, 72, 73, 74, 108, 109, 110, 112 };
            int[] seat1Hand = { 8, 9, 10, 12, 13, 14, 15, 20, 21, 22, 23, 24, 25 };
            RoundStateMachine round = BuildTwoSeatRound(seat0Hand, seat1Hand);

            RoundTransition discarded = round.Execute(RoundCommand.Discard(round.RoundId, 0, new TileId(16), new[] { 1 }));
            Assert.True(discarded.IsAccepted);
            round = discarded.State!;

            IReadOnlyList<LegalActionOption> candidates = LocalCandidateProvider.DeriveResponseCandidates(
                round, 1, round.Window!, null, null);

            Assert.Equal(38, candidates.Count);
            Assert.Equal(1, candidates.Count(c => c.Kind == LegalActionKind.Ron));
            Assert.Equal(36, candidates.Count(c => c.Kind == LegalActionKind.Chi));
            Assert.Equal(1, candidates.Count(c => c.Kind == LegalActionKind.Pass));
            Assert.Equal(LegalActionKind.Ron, candidates[0].Kind);
            Assert.Equal(LegalActionKind.Pass, candidates[37].Kind);
        }

        [Fact]
        public void RealLocalCandidateProviderProducesExpectedDistinguishableCombosForS02AndS03()
        {
            // S02 response: Seat 0 discards 5m (18); Seat 1 holds 3m(8), 4m(12), 5m(16,17,19), 6m(20), 7m(24)...
            int[] seat0Hand = { 18, 0, 1, 2, 36, 37, 38, 72, 73, 74, 108, 109, 110, 112 };
            int[] seat1Hand = { 8, 12, 16, 17, 19, 20, 24, 40, 44, 48, 80, 84, 88 };
            RoundStateMachine round = BuildTwoSeatRound(seat0Hand, seat1Hand);

            RoundTransition discarded = round.Execute(RoundCommand.Discard(round.RoundId, 0, new TileId(18), new[] { 1 }));
            Assert.True(discarded.IsAccepted);
            round = discarded.State!;

            IReadOnlyList<LegalActionOption> response = LocalCandidateProvider.DeriveResponseCandidates(
                round, 1, round.Window!, null, null);
            Assert.Contains(response, o => o.Kind == LegalActionKind.Pon && o.OptionId == "pon-16-17");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Pon && o.OptionId == "pon-16-19");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Kan && o.OptionId == "open-kan-4");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Chi && o.OptionId == "chi-8-12");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Chi && o.OptionId == "chi-12-20");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Chi && o.OptionId == "chi-20-24");
            Assert.Contains(response, o => o.Kind == LegalActionKind.Pass);

            // S03 turn: Seat 0 holds 1111m(0,1,2,3), 23m(4,8), 5m(16), red-5m(19), 6m(20), 123s(36,40,44), 11p(72,73)
            int[] s03Seat0 = { 0, 1, 2, 4, 8, 16, 19, 20, 36, 40, 44, 72, 73, 3 };
            RoundStateMachine turnRound = BuildTwoSeatRound(s03Seat0, new[] { 5, 9, 12, 24, 28, 32, 37, 41, 45, 76, 80, 108, 112 });
            IReadOnlyList<LegalActionOption> turnCandidates = LocalCandidateProvider.DeriveTurnCandidates(turnRound, 0, null, null);
            Assert.Contains(turnCandidates, o => o.Kind == LegalActionKind.Riichi && o.OptionId == "riichi-16");
            Assert.Contains(turnCandidates, o => o.Kind == LegalActionKind.Riichi && o.OptionId == "riichi-19");
            Assert.Contains(turnCandidates, o => o.Kind == LegalActionKind.Kan && o.OptionId == "closed-kan-0");
        }

        private static RoundStateMachine BuildTwoSeatRound(int[] seat0Tiles, int[] seat1Tiles)
        {
            var specific = new Dictionary<int, int>();
            int[] dealerSlots = { 0, 1, 2, 3, 16, 17, 18, 19, 32, 33, 34, 35, 48, 52 };
            int[] seat1Slots = { 4, 5, 6, 7, 20, 21, 22, 23, 36, 37, 38, 39, 49 };
            for (int i = 0; i < dealerSlots.Length; i++)
            {
                specific[dealerSlots[i]] = seat0Tiles[i];
            }

            for (int i = 0; i < seat1Slots.Length; i++)
            {
                specific[seat1Slots[i]] = seat1Tiles[i];
            }

            var used = new HashSet<int>(specific.Values);
            Assert.Equal(seat0Tiles.Length + seat1Tiles.Length, used.Count);
            var remaining = new Queue<int>(Enumerable.Range(0, TileId.Count).Where(id => !used.Contains(id)));
            var order = new int[TileId.Count];
            for (int i = 0; i < TileId.Count; i++)
            {
                order[i] = specific.TryGetValue(i, out int val) ? val : remaining.Dequeue();
            }

            TilePositionMap dealt = TilePositionMap.CreateDealt(
                RecordedRandomDraw.Create("m201-boundary", order.Select(id => new TileId(id)).ToArray()), 0);
            var spec = new RoundSpec("round-m201-boundary", 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            return RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.CheatWindow);
        }
    }
}
