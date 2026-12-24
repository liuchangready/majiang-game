using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;

namespace Mahjong.Domain.Cheat
{
    /// <summary>Stable failure codes for tile-mark state transitions (V4 TileMarkState rules).</summary>
    public enum TileMarkError : byte
    {
        None = 0,
        NoRoundRegistered = 1,
        RoundAlreadySettled = 2,
        RoundIdMismatch = 3,
        RoundOrdinalMismatch = 4,
        PreviousRoundNotSettled = 5,
        GroupIdConflict = 6,
        GroupLimitExceeded = 7,
        TileLimitExceeded = 8,
        TileOverlap = 9,
        InvalidSeat = 10,
        InvalidKeepSeats = 11,
        InvalidRoundId = 12,
        InvalidGroupSize = 13
    }

    /// <summary>Result of a tile-mark state transition; failures carry no state and mutate nothing.</summary>
    public readonly struct TileMarkTransition
    {
        private TileMarkTransition(bool success, TileMarkState state, TileMarkError error)
        {
            Success = success;
            State = state;
            Error = error;
        }

        public bool Success { get; }

        /// <summary>Next state on success; the unchanged source state for no-op replays.</summary>
        public TileMarkState State { get; }

        public TileMarkError Error { get; }

        public static TileMarkTransition Applied(TileMarkState state) => new TileMarkTransition(true, state, TileMarkError.None);

        public static TileMarkTransition Failed(TileMarkState source, TileMarkError error) =>
            new TileMarkTransition(false, source, error);
    }

    /// <summary>
    /// One use of tile marking, containing only its still-active physical tiles.
    /// Skunk extensions can outlast the other tiles in the same group by one round.
    /// </summary>
    public sealed class TileMarkGroup : IEquatable<TileMarkGroup>
    {
        public const int Size = 3;
        public const int SnailSize = 4;
        public const int MaxTiles = 12;
        public const int MaxGroups = MaxTiles / Size;
        public const int FutureRounds = 2;
        public const int Cost = 10;

        private readonly ReadOnlyCollection<TileId> _tileIds;

        public TileMarkGroup(string groupId, int ownerSeat, IReadOnlyList<TileId> tileIds, string createdRoundId, int createdRoundOrdinal, int extendedMask = 0)
        {
            if (string.IsNullOrWhiteSpace(groupId))
            {
                throw new ArgumentException("Group id cannot be blank.", nameof(groupId));
            }

            if (ownerSeat < 0 || ownerSeat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(ownerSeat), ownerSeat, "Owner seat must be 0..3.");
            }

            if (tileIds == null || tileIds.Count < 1 || tileIds.Count > SnailSize ||
                extendedMask < 0 || extendedMask >= (1 << tileIds.Count) ||
                (tileIds.Count < Size && extendedMask != (1 << tileIds.Count) - 1) ||
                (tileIds.Count == SnailSize && extendedMask != 0))
            {
                throw new ArgumentException("Invalid tile mark size or extension mask.", nameof(tileIds));
            }

            var seen = new bool[TileId.Count];
            var copy = new TileId[tileIds.Count];
            for (int i = 0; i < copy.Length; i++)
            {
                TileId tile = tileIds[i];
                if (seen[tile.Value])
                {
                    throw new ArgumentException("Tile mark group contains duplicate tile " + tile + ".", nameof(tileIds));
                }

                seen[tile.Value] = true;
                copy[i] = tile;
            }

            if (string.IsNullOrWhiteSpace(createdRoundId))
            {
                throw new ArgumentException("Created round id cannot be blank.", nameof(createdRoundId));
            }

            int maxOrdinal = int.MaxValue - FutureRounds - (extendedMask == 0 ? 0 : 1);
            if (createdRoundOrdinal < 1 || createdRoundOrdinal > maxOrdinal)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(createdRoundOrdinal),
                    createdRoundOrdinal,
                    "Created round ordinal must be in 1.." + maxOrdinal + ".");
            }

            GroupId = groupId;
            OwnerSeat = ownerSeat;
            _tileIds = new ReadOnlyCollection<TileId>(copy);
            CreatedRoundId = createdRoundId;
            CreatedRoundOrdinal = createdRoundOrdinal;
            ExtendedMask = extendedMask;
            ExpiresAfterRoundOrdinal = createdRoundOrdinal + FutureRounds + (extendedMask == 0 ? 0 : 1);
        }

        public string GroupId { get; }

        public int OwnerSeat { get; }

        public IReadOnlyList<TileId> TileIds => _tileIds;

        public string CreatedRoundId { get; }

        public int CreatedRoundOrdinal { get; }

        /// <summary>Last visible dealt round, inclusive. Removed when that round settles.</summary>
        public int ExpiresAfterRoundOrdinal { get; }

        /// <summary>One bit per tile, in TileIds order. The group expires with its last tile.</summary>
        public int ExtendedMask { get; }

        public int ExpiryAt(int index) =>
            CreatedRoundOrdinal + FutureRounds + ((ExtendedMask >> index) & 1);

        internal TileMarkGroup? AfterSettlement(int ordinal)
        {
            if (ordinal >= ExpiresAfterRoundOrdinal) return null;
            if (ordinal < CreatedRoundOrdinal + FutureRounds) return this;
            var live = new List<TileId>();
            for (int i = 0; i < TileIds.Count; i++)
                if (ExpiryAt(i) > ordinal) live.Add(TileIds[i]);
            return new TileMarkGroup(GroupId, OwnerSeat, live, CreatedRoundId, CreatedRoundOrdinal,
                (1 << live.Count) - 1);
        }

        public bool Equals(TileMarkGroup? other) =>
            other != null &&
            GroupId == other.GroupId &&
            OwnerSeat == other.OwnerSeat &&
            CreatedRoundId == other.CreatedRoundId &&
            CreatedRoundOrdinal == other.CreatedRoundOrdinal &&
            ExtendedMask == other.ExtendedMask &&
            TileIdsEqual(_tileIds, other._tileIds);

        private static bool TileIdsEqual(ReadOnlyCollection<TileId> left, ReadOnlyCollection<TileId> right)
        {
            if (left.Count != right.Count)
            {
                return false;
            }

            for (int i = 0; i < left.Count; i++)
            {
                if (!left[i].Equals(right[i]))
                {
                    return false;
                }
            }

            return true;
        }

        public override bool Equals(object? obj) => obj is TileMarkGroup other && Equals(other);

        public override int GetHashCode()
        {
            int hash = GroupId.GetHashCode(StringComparison.Ordinal);
            hash = hash * 31 + OwnerSeat;
            hash = hash * 31 + CreatedRoundOrdinal;
            hash = hash * 31 + ExtendedMask;
            for (int i = 0; i < _tileIds.Count; i++)
            {
                hash = hash * 31 + _tileIds[i].Value;
            }

            return hash;
        }

        public override string ToString() =>
            GroupId + "[seat" + OwnerSeat + " n=" + _tileIds.Count + " exp<=" + ExpiresAfterRoundOrdinal + "]";
    }

    /// <summary>
    /// Immutable cross-round tile-mark state (V4 <c>TileMarkState</c>): the registry of dealt
    /// rounds plus the currently live mark groups per seat. Every mutation returns a new
    /// instance; rejected mutations return the source instance untouched.
    /// </summary>
    public sealed class TileMarkState
    {
        private readonly ReadOnlyCollection<string> _dealtRoundIds;
        private readonly ReadOnlyCollection<string> _settledRoundIds;
        private readonly ReadOnlyCollection<TileMarkGroup> _groups;

        private TileMarkState(
            long version,
            int dealtRoundOrdinal,
            string[] dealtRoundIds,
            string[] settledRoundIds,
            TileMarkGroup[] groups,
            int snailSeatMask, int skunkSeatMask, ulong skunkSeed, int owlSeatMask)
        {
            if (snailSeatMask < 0 || snailSeatMask > 15) throw new ArgumentOutOfRangeException(nameof(snailSeatMask));
            if ((uint)skunkSeatMask > 15 || (skunkSeatMask & snailSeatMask) != 0)
                throw new ArgumentOutOfRangeException(nameof(skunkSeatMask));
            if ((uint)owlSeatMask > 15 || (owlSeatMask & (snailSeatMask | skunkSeatMask)) != 0)
                throw new ArgumentOutOfRangeException(nameof(owlSeatMask));
            OwlSeatMask = owlSeatMask;
            SkunkSeatMask = skunkSeatMask;
            SkunkSeed = skunkSeatMask == 0 ? 0 : skunkSeed;
            SnailSeatMask = snailSeatMask;
            Version = version;
            DealtRoundOrdinal = dealtRoundOrdinal;
            _dealtRoundIds = new ReadOnlyCollection<string>(dealtRoundIds);
            _settledRoundIds = new ReadOnlyCollection<string>(settledRoundIds);
            _groups = new ReadOnlyCollection<TileMarkGroup>(groups);
        }

        /// <summary>One bit per seat, pinned by the host at match creation.</summary>
        // Character assignment outlives the last visible mark in the match.
        public bool HasMatchData => Groups.Count > 0 || (SnailSeatMask | SkunkSeatMask | OwlSeatMask) != 0;
        public int SnailSeatMask { get; }
        public int SkunkSeatMask { get; }
        public int OwlSeatMask { get; }
        public bool IsOwl(int seat) => (OwlSeatMask & (1 << seat)) != 0;
        public ulong SkunkSeed { get; }
        public bool IsSkunk(int seat) => (SkunkSeatMask & (1 << seat)) != 0;

        // SplitMix64 keyed by the host seed and physical tile. Retries and reordered
        // submissions in the same round cannot change an individual tile's roll.
        private static int ExtensionMask(ulong seed, TileMarkGroup group)
        {
            int mask = 0;
            for (int i = 0; i < group.TileIds.Count; i++)
            {
                ulong key = ((ulong)group.CreatedRoundOrdinal << 10) |
                    ((ulong)group.OwnerSeat << 8) | (uint)group.TileIds[i].Value;
                unchecked
                {
                    ulong z = seed + key * 0x9e3779b97f4a7c15UL;
                    z = (z ^ (z >> 30)) * 0xbf58476d1ce4e5b9UL;
                    z = (z ^ (z >> 27)) * 0x94d049bb133111ebUL;
                    mask |= (int)((z ^ (z >> 31)) & 1) << i;
                }
            }
            return mask;
        }

        public int RequiredTiles(int seat)
        {
            if ((uint)seat > 3) throw new ArgumentOutOfRangeException(nameof(seat));
            return SizeFor(SnailSeatMask, seat);
        }

        private static int SizeFor(int mask, int seat) =>
            (mask & (1 << seat)) != 0 ? TileMarkGroup.SnailSize : TileMarkGroup.Size;

        public TileMarkState(int snailSeatMask = 0, int skunkSeatMask = 0, ulong skunkSeed = 0, int owlSeatMask = 0)
            : this(0, 0, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<TileMarkGroup>(), snailSeatMask, skunkSeatMask, skunkSeed, owlSeatMask)
        {
        }

        /// <summary>
        /// Rehydrates an already validated checkpoint aggregate. It is a recovery constructor,
        /// not a command path: every group/ordinal/seat/capacity/overlap invariant is rechecked
        /// and violations throw instead of silently dropping private state.
        /// </summary>
        public static TileMarkState Restore(
            long version,
            int dealtRoundOrdinal,
            IReadOnlyList<string> dealtRoundIds,
            IReadOnlyList<string> settledRoundIds,
            IReadOnlyList<TileMarkGroup> groups,
            int snailSeatMask = 0, int skunkSeatMask = 0, ulong skunkSeed = 0, int owlSeatMask = 0)
        {
            if (version < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(version), version, "Tile mark version must be non-negative.");
            }

            if (dealtRoundOrdinal < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(dealtRoundOrdinal), dealtRoundOrdinal, "Dealt round ordinal must be non-negative.");
            }

            if (dealtRoundIds == null || settledRoundIds == null || groups == null)
            {
                throw new ArgumentNullException(nameof(dealtRoundIds));
            }

            var dealt = new string[dealtRoundIds.Count];
            var seenRounds = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < dealtRoundIds.Count; i++)
            {
                string id = dealtRoundIds[i];
                if (string.IsNullOrWhiteSpace(id) || !seenRounds.Add(id))
                {
                    throw new ArgumentException("Dealt round ids must be non-blank and unique.", nameof(dealtRoundIds));
                }

                dealt[i] = id;
            }

            var settled = new string[settledRoundIds.Count];
            var seenSettled = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < settledRoundIds.Count; i++)
            {
                string id = settledRoundIds[i];
                if (string.IsNullOrWhiteSpace(id) || !seenRounds.Contains(id) || !seenSettled.Add(id))
                {
                    throw new ArgumentException("Settled round ids must refer to a unique dealt round.", nameof(settledRoundIds));
                }

                settled[i] = id;
            }

            if (dealtRoundOrdinal != dealt.Length)
            {
                throw new ArgumentException("Dealt round ordinal must equal the dealt round id count.", nameof(dealtRoundOrdinal));
            }

            var groupCopy = new TileMarkGroup[groups.Count];
            var perSeatTiles = new int[4];
            var marked = new HashSet<int>[4];
            for (int seat = 0; seat < 4; seat++)
            {
                marked[seat] = new HashSet<int>();
            }

            for (int i = 0; i < groups.Count; i++)
            {
                TileMarkGroup group = groups[i] ?? throw new ArgumentException("Mark groups cannot contain null.", nameof(groups));
                if (group.OwnerSeat < 0 || group.OwnerSeat > 3)
                {
                    throw new ArgumentException("Mark group owner seat is invalid.", nameof(groups));
                }

                int required = SizeFor(snailSeatMask, group.OwnerSeat);
                bool skunk = (skunkSeatMask & (1 << group.OwnerSeat)) != 0;
                bool lastRound = skunk && settled.Length >= group.CreatedRoundOrdinal + TileMarkGroup.FutureRounds;
                if ((lastRound ? group.TileIds.Count > required : group.TileIds.Count != required) ||
                    group.ExtendedMask != (skunk ? ExtensionMask(skunkSeed, group) : 0) ||
                    (lastRound && group.ExtendedMask != (1 << group.TileIds.Count) - 1))
                    throw new ArgumentException("Invalid tile marks for seat or round.", nameof(groups));

                perSeatTiles[group.OwnerSeat] += group.TileIds.Count;
                if (perSeatTiles[group.OwnerSeat] > TileMarkGroup.MaxTiles)
                {
                    throw new ArgumentException("A seat cannot mark more than twelve tiles.", nameof(groups));
                }

                if (group.CreatedRoundOrdinal > dealt.Length ||
                    dealt[group.CreatedRoundOrdinal - 1] != group.CreatedRoundId ||
                    group.ExpiresAfterRoundOrdinal < dealtRoundOrdinal ||
                    (group.ExpiresAfterRoundOrdinal == dealtRoundOrdinal && settled.Length == dealtRoundOrdinal))
                {
                    throw new ArgumentException("A mark group refers to an invalid or expired dealt round.", nameof(groups));
                }

                for (int t = 0; t < group.TileIds.Count; t++)
                {
                    if (!marked[group.OwnerSeat].Add(group.TileIds[t].Value))
                    {
                        throw new ArgumentException("A seat cannot mark the same physical tile twice.", nameof(groups));
                    }
                }

                groupCopy[i] = group;
            }

            return new TileMarkState(version, dealtRoundOrdinal, dealt, settled, groupCopy, snailSeatMask, skunkSeatMask, skunkSeed, owlSeatMask);
        }

        public long Version { get; }

        /// <summary>Count of successfully dealt rounds; the current round ordinal when non-zero.</summary>
        public int DealtRoundOrdinal { get; }

        public IReadOnlyList<string> DealtRoundIds => _dealtRoundIds;

        public IReadOnlyList<string> SettledRoundIds => _settledRoundIds;

        public bool IsSettled(string roundId)
        {
            for (int i = 0; i < _settledRoundIds.Count; i++)
            {
                if (_settledRoundIds[i] == roundId)
                {
                    return true;
                }
            }

            return false;
        }

        public IReadOnlyList<TileMarkGroup> Groups => _groups;

        public IReadOnlyList<TileMarkGroup> GroupsForSeat(int seat)
        {
            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat), seat, "Seat must be 0..3.");
            }

            var matches = new List<TileMarkGroup>();
            for (int i = 0; i < _groups.Count; i++)
            {
                if (_groups[i].OwnerSeat == seat)
                {
                    matches.Add(_groups[i]);
                }
            }

            return new ReadOnlyCollection<TileMarkGroup>(matches);
        }

        /// <summary>Every currently marked tile id for the seat, group order preserved.</summary>
        public IReadOnlyList<TileId> MarkedTilesForSeat(int seat)
        {
            if (seat < 0 || seat > 3)
            {
                throw new ArgumentOutOfRangeException(nameof(seat), seat, "Seat must be 0..3.");
            }

            var tiles = new List<TileId>();
            for (int i = 0; i < _groups.Count; i++)
            {
                if (_groups[i].OwnerSeat != seat)
                {
                    continue;
                }

                for (int t = 0; t < _groups[i].TileIds.Count; t++)
                {
                    tiles.Add(_groups[i].TileIds[t]);
                }
            }

            return new ReadOnlyCollection<TileId>(tiles);
        }

        public string? CurrentRoundId =>
            _dealtRoundIds.Count == 0 ? null : _dealtRoundIds[_dealtRoundIds.Count - 1];

        /// <summary>
        /// Registers a newly dealt round. The same id replays as the unchanged instance; a new
        /// id requires the previous dealt round to be settled first and advances the ordinal.
        /// </summary>
        public TileMarkTransition RegisterDealtRound(string roundId)
        {
            if (string.IsNullOrWhiteSpace(roundId))
            {
                return TileMarkTransition.Failed(this, TileMarkError.InvalidRoundId);
            }

            if (CurrentRoundId == roundId)
            {
                return TileMarkTransition.Applied(this);
            }

            if (_dealtRoundIds.Count > 0 && !IsSettled(_dealtRoundIds[_dealtRoundIds.Count - 1]))
            {
                return TileMarkTransition.Failed(this, TileMarkError.PreviousRoundNotSettled);
            }

            var nextDealt = new string[_dealtRoundIds.Count + 1];
            for (int i = 0; i < _dealtRoundIds.Count; i++)
            {
                nextDealt[i] = _dealtRoundIds[i];
            }

            nextDealt[_dealtRoundIds.Count] = roundId;
            return TileMarkTransition.Applied(new TileMarkState(
                Version + 1,
                DealtRoundOrdinal + 1,
                nextDealt,
                SnapshotSettled(),
                SnapshotGroups(), SnailSeatMask, SkunkSeatMask, SkunkSeed, OwlSeatMask));
        }

        /// <summary>
        /// Adds a mark group for the current unsettled round. The same group id with identical
        /// content replays as the unchanged instance; a conflicting definition is rejected.
        /// Per seat at most four groups and twelve tiles, and no tile overlap within a seat;
        /// different seats may mark the same physical tile.
        /// </summary>
        public TileMarkTransition AddGroup(TileMarkGroup group)
        {
            if (group == null)
            {
                throw new ArgumentNullException(nameof(group));
            }

            string? current = CurrentRoundId;
            if (current == null)
            {
                return TileMarkTransition.Failed(this, TileMarkError.NoRoundRegistered);
            }

            if (IsSettled(current))
            {
                return TileMarkTransition.Failed(this, TileMarkError.RoundAlreadySettled);
            }

            if (group.CreatedRoundId != current)
            {
                return TileMarkTransition.Failed(this, TileMarkError.RoundIdMismatch);
            }

            if (group.CreatedRoundOrdinal != DealtRoundOrdinal)
            {
                return TileMarkTransition.Failed(this, TileMarkError.RoundOrdinalMismatch);
            }

            if (group.TileIds.Count != RequiredTiles(group.OwnerSeat))
                return TileMarkTransition.Failed(this, TileMarkError.InvalidGroupSize);

            if (IsSkunk(group.OwnerSeat))
                group = new TileMarkGroup(group.GroupId, group.OwnerSeat, group.TileIds, group.CreatedRoundId,
                    group.CreatedRoundOrdinal, ExtensionMask(SkunkSeed, group));
            else if (group.ExtendedMask != 0)
                return TileMarkTransition.Failed(this, TileMarkError.InvalidGroupSize);

            int existingIndex = IndexOfGroup(group.GroupId);
            if (existingIndex >= 0)
            {
                return _groups[existingIndex].Equals(group)
                    ? TileMarkTransition.Applied(this)
                    : TileMarkTransition.Failed(this, TileMarkError.GroupIdConflict);
            }

            int seatGroups = 0;
            int seatTiles = 0;
            var marked = new HashSet<int>();
            for (int i = 0; i < _groups.Count; i++)
            {
                TileMarkGroup existing = _groups[i];
                if (existing.OwnerSeat != group.OwnerSeat)
                {
                    continue;
                }

                seatGroups++;
                seatTiles += existing.TileIds.Count;
                for (int t = 0; t < existing.TileIds.Count; t++)
                {
                    marked.Add(existing.TileIds[t].Value);
                }
            }

            if (!IsSkunk(group.OwnerSeat) && seatGroups >= TileMarkGroup.MaxTiles / group.TileIds.Count)
            {
                return TileMarkTransition.Failed(this, TileMarkError.GroupLimitExceeded);
            }

            if (seatTiles + group.TileIds.Count > TileMarkGroup.MaxTiles)
            {
                return TileMarkTransition.Failed(this, TileMarkError.TileLimitExceeded);
            }

            for (int t = 0; t < group.TileIds.Count; t++)
            {
                if (marked.Contains(group.TileIds[t].Value))
                {
                    return TileMarkTransition.Failed(this, TileMarkError.TileOverlap);
                }
            }

            var nextGroups = new TileMarkGroup[_groups.Count + 1];
            for (int i = 0; i < _groups.Count; i++)
            {
                nextGroups[i] = _groups[i];
            }

            nextGroups[_groups.Count] = group;
            return TileMarkTransition.Applied(new TileMarkState(
                Version + 1,
                DealtRoundOrdinal,
                SnapshotDealt(),
                SnapshotSettled(),
                nextGroups, SnailSeatMask, SkunkSeatMask, SkunkSeed, OwlSeatMask));
        }

        /// <summary>
        /// Settles the current dealt round and drops every group whose expiry window has
        /// closed (<c>ExpiresAfterRoundOrdinal &lt;= DealtRoundOrdinal</c>). Settling an
        /// already settled id replays as the unchanged instance.
        /// </summary>
        public TileMarkTransition CompleteRound(string roundId)
        {
            if (string.IsNullOrWhiteSpace(roundId))
            {
                return TileMarkTransition.Failed(this, TileMarkError.InvalidRoundId);
            }

            if (IsSettled(roundId))
            {
                return TileMarkTransition.Applied(this);
            }

            if (CurrentRoundId != roundId)
            {
                return TileMarkTransition.Failed(this, TileMarkError.RoundIdMismatch);
            }

            var nextSettled = new string[_settledRoundIds.Count + 1];
            for (int i = 0; i < _settledRoundIds.Count; i++)
            {
                nextSettled[i] = _settledRoundIds[i];
            }

            nextSettled[_settledRoundIds.Count] = roundId;

            int survivors = 0;
            var nextGroups = new TileMarkGroup[_groups.Count];
            for (int i = 0; i < _groups.Count; i++)
            {
                var live = _groups[i].AfterSettlement(DealtRoundOrdinal);
                if (live != null) nextGroups[survivors++] = live;
            }

            Array.Resize(ref nextGroups, survivors);
            return TileMarkTransition.Applied(new TileMarkState(
                Version + 1,
                DealtRoundOrdinal,
                SnapshotDealt(),
                nextSettled,
                nextGroups, SnailSeatMask, SkunkSeatMask, SkunkSeed, OwlSeatMask));
        }

        /// <summary>Clears every group of one seat; rounds and settlement history are untouched.</summary>
        public TileMarkTransition ClearSeat(int seat)
        {
            if (seat < 0 || seat > 3)
            {
                return TileMarkTransition.Failed(this, TileMarkError.InvalidSeat);
            }

            return ClearExcept(new[] { seat } , invert: true);
        }

        /// <summary>
        /// Keeps only groups owned by <paramref name="keepSeats"/> (see-through settlement);
        /// an empty set clears everything. No change returns the same instance so multiple
        /// concurrent see-through settlements stay deterministic.
        /// </summary>
        public TileMarkTransition ClearExcept(IReadOnlyCollection<int> keepSeats)
        {
            return ClearExcept(keepSeats, invert: false);
        }

        /// <summary>Apply only confirmed see-through declarations before exposing the new deal.</summary>
        public TileMarkTransition ApplySeeThrough(IReadOnlyCollection<int> seats)
        {
            if (seats == null) throw new ArgumentNullException(nameof(seats));
            var distinct = new HashSet<int>();
            foreach (int seat in seats)
            {
                if (seat < 0 || seat > 3) return TileMarkTransition.Failed(this, TileMarkError.InvalidKeepSeats);
                distinct.Add(seat);
            }
            if (distinct.Count == 0) return TileMarkTransition.Applied(this);
            return distinct.Count == 1 ? ClearExcept(distinct) : ClearAll();
        }

        public TileMarkTransition ClearAll()
        {
            if (_groups.Count == 0)
            {
                return TileMarkTransition.Applied(this);
            }

            return TileMarkTransition.Applied(new TileMarkState(
                Version + 1,
                DealtRoundOrdinal,
                SnapshotDealt(),
                SnapshotSettled(),
                Array.Empty<TileMarkGroup>(), SnailSeatMask, SkunkSeatMask, SkunkSeed, OwlSeatMask));
        }

        private TileMarkTransition ClearExcept(IReadOnlyCollection<int> seats, bool invert)
        {
            if (seats == null)
            {
                throw new ArgumentNullException(nameof(seats));
            }

            var keep = new bool[4];
            foreach (int seat in seats)
            {
                if (seat < 0 || seat > 3)
                {
                    return TileMarkTransition.Failed(this, TileMarkError.InvalidSeat);
                }

                keep[seat] = true;
            }

            int survivors = 0;
            var nextGroups = new TileMarkGroup[_groups.Count];
            for (int i = 0; i < _groups.Count; i++)
            {
                bool ownerKept = keep[_groups[i].OwnerSeat];
                if (invert ? !ownerKept : ownerKept)
                {
                    nextGroups[survivors++] = _groups[i];
                }
            }

            if (survivors == _groups.Count)
            {
                return TileMarkTransition.Applied(this);
            }

            Array.Resize(ref nextGroups, survivors);
            return TileMarkTransition.Applied(new TileMarkState(
                Version + 1,
                DealtRoundOrdinal,
                SnapshotDealt(),
                SnapshotSettled(),
                nextGroups, SnailSeatMask, SkunkSeatMask, SkunkSeed, OwlSeatMask));
        }

        private int IndexOfGroup(string groupId)
        {
            for (int i = 0; i < _groups.Count; i++)
            {
                if (_groups[i].GroupId == groupId)
                {
                    return i;
                }
            }

            return -1;
        }

        private string[] SnapshotDealt()
        {
            var copy = new string[_dealtRoundIds.Count];
            for (int i = 0; i < _dealtRoundIds.Count; i++)
            {
                copy[i] = _dealtRoundIds[i];
            }

            return copy;
        }

        private string[] SnapshotSettled()
        {
            var copy = new string[_settledRoundIds.Count];
            for (int i = 0; i < _settledRoundIds.Count; i++)
            {
                copy[i] = _settledRoundIds[i];
            }

            return copy;
        }

        private TileMarkGroup[] SnapshotGroups()
        {
            var copy = new TileMarkGroup[_groups.Count];
            for (int i = 0; i < _groups.Count; i++)
            {
                copy[i] = _groups[i];
            }

            return copy;
        }
    }
}
