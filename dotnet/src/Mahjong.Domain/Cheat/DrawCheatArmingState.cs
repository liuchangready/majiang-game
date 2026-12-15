using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Mahjong.Domain.Cheat
{
    /// <summary>
    /// Selects how draw cheats activate in a round. Legacy rounds keep pre-paid immediate and
    /// off-turn reservation paths so persisted legacy saves/journals complete cleanly; new rounds
    /// use runtime arming and trigger atomically on actual draws.
    /// </summary>
    public enum CheatLifecycleMode : byte
    {
        Legacy = 0,
        RuntimeArming = 1
    }

    /// <summary>At most one un-triggered draw cheat armed per seat.</summary>
    public enum ArmedDrawCheatKind : byte
    {
        None = 0,
        SleeveBloom = 1,
        BeamSwap = 2
    }

    /// <summary>Stable private skip reasons when an armed cheat clears without charging.</summary>
    public static class CheatSkipReasons
    {
        public const string None = "";
        public const string InsufficientFunds = "INSUFFICIENT_FUNDS";
        public const string RiichiLocked = "RIICHI_LOCKED";
        public const string NoCandidate = "NO_CANDIDATE";
        public const string HandEmpty = "HAND_EMPTY";
        public const string TakeoverCleared = "TAKEOVER_CLEARED";
        public const string FourKansAbort = "FOUR_KANS_ABORT";
        public const string RoundEnded = "ROUND_ENDED";
        public const string ChankanRobbed = "CHANKAN_ROBBED";
    }

    /// <summary>
    /// Immutable per-seat runtime draw-cheat arming, draw-ordinal tracking, and private skip feedback.
    /// </summary>
    public sealed class DrawCheatArmingState
    {
        public static readonly DrawCheatArmingState Empty = new DrawCheatArmingState(
            new ArmedDrawCheatKind[4],
            new long[4],
            new int[4],
            new int[4],
            new[] { string.Empty, string.Empty, string.Empty, string.Empty },
            new int[4],
            0L);

        private readonly ArmedDrawCheatKind[] _armedKinds;
        private readonly long[] _armRevisions;
        private readonly int[] _drawOrdinals;
        private readonly int[] _targetDrawOrdinals;
        private readonly string[] _skipReasons;
        private readonly int[] _skipDrawOrdinals;

        private DrawCheatArmingState(
            ArmedDrawCheatKind[] armedKinds,
            long[] armRevisions,
            int[] drawOrdinals,
            int[] targetDrawOrdinals,
            string[] skipReasons,
            int[] skipDrawOrdinals,
            long version)
        {
            _armedKinds = armedKinds;
            _armRevisions = armRevisions;
            _drawOrdinals = drawOrdinals;
            _targetDrawOrdinals = targetDrawOrdinals;
            _skipReasons = skipReasons;
            _skipDrawOrdinals = skipDrawOrdinals;
            Version = version;
        }

        public long Version { get; }

        public bool IsDefault
        {
            get
            {
                if (Version != 0L)
                {
                    return false;
                }

                for (int seat = 0; seat < 4; seat++)
                {
                    if (_armedKinds[seat] != ArmedDrawCheatKind.None ||
                        _armRevisions[seat] != 0L ||
                        _drawOrdinals[seat] != 0 ||
                        _targetDrawOrdinals[seat] != 0 ||
                        !string.IsNullOrEmpty(_skipReasons[seat]) ||
                        _skipDrawOrdinals[seat] != 0)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        public ArmedDrawCheatKind ArmedKind(int seat)
        {
            CheckSeat(seat);
            return _armedKinds[seat];
        }

        public long ArmRevision(int seat)
        {
            CheckSeat(seat);
            return _armRevisions[seat];
        }

        public int DrawOrdinal(int seat)
        {
            CheckSeat(seat);
            return _drawOrdinals[seat];
        }

        public int NextDrawOrdinal(int seat)
        {
            CheckSeat(seat);
            return _drawOrdinals[seat] + 1;
        }

        public int TargetDrawOrdinal(int seat)
        {
            CheckSeat(seat);
            return _targetDrawOrdinals[seat];
        }

        public string SkipReason(int seat)
        {
            CheckSeat(seat);
            return _skipReasons[seat];
        }

        public int SkipDrawOrdinal(int seat)
        {
            CheckSeat(seat);
            return _skipDrawOrdinals[seat];
        }

        public IReadOnlyList<ArmedDrawCheatKind> ArmedKinds => Array.AsReadOnly((ArmedDrawCheatKind[])_armedKinds.Clone());

        public IReadOnlyList<long> ArmRevisions => Array.AsReadOnly((long[])_armRevisions.Clone());

        public IReadOnlyList<int> DrawOrdinals => Array.AsReadOnly((int[])_drawOrdinals.Clone());

        public IReadOnlyList<int> TargetDrawOrdinals => Array.AsReadOnly((int[])_targetDrawOrdinals.Clone());

        public IReadOnlyList<string> SkipReasons => Array.AsReadOnly((string[])_skipReasons.Clone());

        public IReadOnlyList<int> SkipDrawOrdinals => Array.AsReadOnly((int[])_skipDrawOrdinals.Clone());

        public DrawCheatArmingState WithArmed(int seat, ArmedDrawCheatKind kind)
        {
            CheckSeat(seat);
            if (!Enum.IsDefined(typeof(ArmedDrawCheatKind), kind))
            {
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown armed draw cheat kind.");
            }

            if (_armedKinds[seat] == kind &&
                (kind == ArmedDrawCheatKind.None ? _targetDrawOrdinals[seat] == 0 : _targetDrawOrdinals[seat] == _drawOrdinals[seat] + 1) &&
                string.IsNullOrEmpty(_skipReasons[seat]))
            {
                return this;
            }

            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            kinds[seat] = kind;
            revs[seat] = checked(revs[seat] + 1L);
            targets[seat] = kind == ArmedDrawCheatKind.None ? 0 : checked(draws[seat] + 1);
            skips[seat] = string.Empty;
            skipOrds[seat] = 0;

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public DrawCheatArmingState WithRecordedPlainDraw(int seat)
        {
            CheckSeat(seat);
            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            draws[seat] = checked(draws[seat] + 1);
            kinds[seat] = ArmedDrawCheatKind.None;
            targets[seat] = 0;
            skips[seat] = string.Empty;
            skipOrds[seat] = 0;

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public DrawCheatArmingState WithConsumedDraw(int seat)
        {
            CheckSeat(seat);
            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            draws[seat] = checked(draws[seat] + 1);
            kinds[seat] = ArmedDrawCheatKind.None;
            targets[seat] = 0;
            revs[seat] = checked(revs[seat] + 1L);
            skips[seat] = string.Empty;
            skipOrds[seat] = 0;

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public DrawCheatArmingState WithSkippedDraw(int seat, string reason)
        {
            CheckSeat(seat);
            if (string.IsNullOrWhiteSpace(reason))
            {
                throw new ArgumentException("Skip reason cannot be blank.", nameof(reason));
            }

            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            draws[seat] = checked(draws[seat] + 1);
            kinds[seat] = ArmedDrawCheatKind.None;
            targets[seat] = 0;
            revs[seat] = checked(revs[seat] + 1L);
            skips[seat] = reason;
            skipOrds[seat] = draws[seat];

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public DrawCheatArmingState WithClearedSeat(int seat, string reason)
        {
            CheckSeat(seat);
            if (_armedKinds[seat] == ArmedDrawCheatKind.None)
            {
                return this;
            }

            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            kinds[seat] = ArmedDrawCheatKind.None;
            targets[seat] = 0;
            revs[seat] = checked(revs[seat] + 1L);
            skips[seat] = reason ?? string.Empty;
            skipOrds[seat] = draws[seat];

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public DrawCheatArmingState WithClearedAll(string reason)
        {
            bool any = false;
            for (int seat = 0; seat < 4; seat++)
            {
                if (_armedKinds[seat] != ArmedDrawCheatKind.None)
                {
                    any = true;
                    break;
                }
            }

            if (!any)
            {
                return this;
            }

            ArmedDrawCheatKind[] kinds = (ArmedDrawCheatKind[])_armedKinds.Clone();
            long[] revs = (long[])_armRevisions.Clone();
            int[] draws = (int[])_drawOrdinals.Clone();
            int[] targets = (int[])_targetDrawOrdinals.Clone();
            string[] skips = (string[])_skipReasons.Clone();
            int[] skipOrds = (int[])_skipDrawOrdinals.Clone();

            for (int seat = 0; seat < 4; seat++)
            {
                if (kinds[seat] != ArmedDrawCheatKind.None)
                {
                    kinds[seat] = ArmedDrawCheatKind.None;
                    targets[seat] = 0;
                    revs[seat] = checked(revs[seat] + 1L);
                    skips[seat] = reason ?? string.Empty;
                    skipOrds[seat] = draws[seat];
                }
            }

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, checked(Version + 1L));
        }

        public static DrawCheatArmingState Restore(
            IReadOnlyList<ArmedDrawCheatKind> armedKinds,
            IReadOnlyList<long> armRevisions,
            IReadOnlyList<int> drawOrdinals,
            IReadOnlyList<int> targetDrawOrdinals,
            IReadOnlyList<string> skipReasons,
            IReadOnlyList<int> skipDrawOrdinals,
            long version)
        {
            if (armedKinds == null || armedKinds.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(armedKinds));
            if (armRevisions == null || armRevisions.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(armRevisions));
            if (drawOrdinals == null || drawOrdinals.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(drawOrdinals));
            if (targetDrawOrdinals == null || targetDrawOrdinals.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(targetDrawOrdinals));
            if (skipReasons == null || skipReasons.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(skipReasons));
            if (skipDrawOrdinals == null || skipDrawOrdinals.Count != 4) throw new ArgumentException("Requires 4 seats.", nameof(skipDrawOrdinals));
            if (version < 0L) throw new ArgumentOutOfRangeException(nameof(version));

            var kinds = new ArmedDrawCheatKind[4];
            var revs = new long[4];
            var draws = new int[4];
            var targets = new int[4];
            var skips = new string[4];
            var skipOrds = new int[4];

            for (int s = 0; s < 4; s++)
            {
                if (!Enum.IsDefined(typeof(ArmedDrawCheatKind), armedKinds[s]))
                {
                    throw new ArgumentOutOfRangeException(nameof(armedKinds));
                }

                if (armRevisions[s] < 0 || drawOrdinals[s] < 0 || targetDrawOrdinals[s] < 0 || skipDrawOrdinals[s] < 0)
                {
                    throw new ArgumentOutOfRangeException("Arming counters must be non-negative.");
                }

                kinds[s] = armedKinds[s];
                revs[s] = armRevisions[s];
                draws[s] = drawOrdinals[s];
                targets[s] = targetDrawOrdinals[s];
                skips[s] = skipReasons[s] ?? string.Empty;
                skipOrds[s] = skipDrawOrdinals[s];
            }

            return new DrawCheatArmingState(kinds, revs, draws, targets, skips, skipOrds, version);
        }

        private static void CheckSeat(int seat)
        {
            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat), seat, "Seat must be 0..3.");
            }
        }
    }
}
