using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace Mahjong.Domain.Cheat
{
    /// <summary>Stable character IDs used by local match rules and persisted state.</summary>
    public static class PlayerCharacterIds
    {
        public const string Player = "player";
        public const string Snail = "snail", Skunk = "skunk", Owl = "owl";
        public const string Octopus = "octopus";
        public const int CurrentTraitsVersion = 1;

        public static bool IsSupported(string id) => id == Player || id == Octopus || id == Snail || id == Skunk || id == Owl;
    }
    /// <summary>Immutable, versioned match-wide seat assignments.</summary>
    public sealed class SeatCharacters : IEquatable<SeatCharacters>
    {
        private readonly ReadOnlyCollection<string> _ids;
        public SeatCharacters(IReadOnlyList<string> ids, int traitsVersion = PlayerCharacterIds.CurrentTraitsVersion)
        {
            if (ids == null) throw new ArgumentNullException(nameof(ids));
            if (ids.Count != 4) throw new ArgumentException("Exactly four seats are required.", nameof(ids));
            if (traitsVersion != PlayerCharacterIds.CurrentTraitsVersion) throw new ArgumentOutOfRangeException(nameof(traitsVersion));
            var copy = new string[4];
            for (int seat = 0; seat < 4; seat++)
            {
                if (!PlayerCharacterIds.IsSupported(ids[seat])) throw new ArgumentOutOfRangeException(nameof(ids));
                copy[seat] = ids[seat];
            }
            _ids = Array.AsReadOnly(copy);
            TraitsVersion = traitsVersion;
        }
        public IReadOnlyList<string> Ids => _ids;
        public int TraitsVersion { get; }
        public string ForSeat(int seat) => (uint)seat < 4 ? _ids[seat] : throw new ArgumentOutOfRangeException(nameof(seat));
        public int SnailSeatMask => Mask(PlayerCharacterIds.Snail);
        public int SkunkSeatMask => Mask(PlayerCharacterIds.Skunk);
        public int OwlSeatMask => Mask(PlayerCharacterIds.Owl);
        internal bool RequiresExtendedCheckpoint =>
            _ids[1] == PlayerCharacterIds.Octopus || _ids[2] == PlayerCharacterIds.Octopus || _ids[3] == PlayerCharacterIds.Octopus;
        private int Mask(string id)
        {
            int mask = 0;
            for (int seat = 0; seat < 4; seat++) if (_ids[seat] == id) mask |= 1 << seat;
            return mask;
        }
        public static SeatCharacters FromLegacy(string playerCharacterId, TileMarkState marks, int traitsVersion = PlayerCharacterIds.CurrentTraitsVersion)
        {
            if (marks == null) throw new ArgumentNullException(nameof(marks));
            if (!PlayerCharacterIds.IsSupported(playerCharacterId)) throw new ArgumentOutOfRangeException(nameof(playerCharacterId));
            var ids = new string[4];
            for (int seat = 0; seat < 4; seat++)
            {
                int bit = 1 << seat;
                ids[seat] = (marks.SnailSeatMask & bit) != 0 ? PlayerCharacterIds.Snail :
                    (marks.SkunkSeatMask & bit) != 0 ? PlayerCharacterIds.Skunk :
                    (marks.OwlSeatMask & bit) != 0 ? PlayerCharacterIds.Owl : PlayerCharacterIds.Player;
            }
            if (playerCharacterId != PlayerCharacterIds.Player) ids[0] = playerCharacterId;
            return new SeatCharacters(ids, traitsVersion);
        }
        public bool Equals(SeatCharacters? other) => other != null && TraitsVersion == other.TraitsVersion &&
            _ids[0] == other._ids[0] && _ids[1] == other._ids[1] && _ids[2] == other._ids[2] && _ids[3] == other._ids[3];
        public override bool Equals(object? obj) => obj is SeatCharacters other && Equals(other);
        public override int GetHashCode()
        {
            unchecked { int hash = TraitsVersion; for (int i = 0; i < 4; i++) hash = hash * 31 + StringComparer.Ordinal.GetHashCode(_ids[i]); return hash; }
        }
    }
    /// <summary>Deterministic, request-bound Octopus trait adjudication.</summary>
    public static class PlayerCharacterRules
    {
        public const int SleeveBloomThirdCandidatePercent = 10;

        public static bool GrantsThirdSleeveCandidate(
            string characterId,
            int traitsVersion,
            string roundId,
            int seat,
            int turnNumber,
            string requestId)
        {
            if (characterId != PlayerCharacterIds.Octopus || traitsVersion != PlayerCharacterIds.CurrentTraitsVersion)
                return false;
            if (string.IsNullOrWhiteSpace(roundId) || seat < 0 || seat > 3 || turnNumber < 0 || string.IsNullOrWhiteSpace(requestId))
                throw new ArgumentException("A character trait adjudication needs stable round, seat, turn and request identity.");

            byte[] input = Encoding.UTF8.GetBytes(roundId + "\n" + seat + "\n" + turnNumber + "\n" + requestId);
            byte[] digest;
            using (SHA256 sha = SHA256.Create()) digest = sha.ComputeHash(input);
            uint bucket = ((uint)digest[0] << 24) | ((uint)digest[1] << 16) | ((uint)digest[2] << 8) | digest[3];
            return IsSleeveBloomThirdCandidateHit((int)(bucket % 100U));
        }

        public static bool IsSleeveBloomThirdCandidateHit(int bucket) =>
            bucket >= 0 && bucket < 100 && bucket < SleeveBloomThirdCandidatePercent;
    }
}
