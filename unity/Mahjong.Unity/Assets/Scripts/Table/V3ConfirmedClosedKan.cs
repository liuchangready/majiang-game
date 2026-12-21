#nullable enable
using System;
using System.Collections.Generic;

namespace Mahjong.Unity.Table
{
    public static class V3ConfirmedAddedKan
    {
        public static bool TryMatch(IReadOnlyList<PlayerMeldState> before, IReadOnlyList<PlayerMeldState> after, ConfirmedVisibleEvent ev, out int group)
        {
            group = -1;
            if (after.Count < before.Count || ev.Kind != ConfirmedVisibleEventKind.KanDeclared || ev.KanType != Mahjong.Contracts.ProtocolMeldType.AddedKan || ev.Meld == null) return false;
            if (ev.Visibility != ConfirmedEventVisibility.Public || ev.Meld.Type != Mahjong.Contracts.ProtocolMeldType.AddedKan) return false;
            for (int i = 0; i < after.Count; i++)
            {
                var meld = after[i];
                if (meld.Kind != PlayerMeldKind.AddedKan || meld.IsPlaceholder || meld.TileIds.Count != 4 ||
                    meld.CalledTileId != ev.Meld.CalledTileId || meld.FromSeat != ev.Meld.FromSeat ||
                    ev.Meld.TileIds.Count != 4 || !new HashSet<uint>(meld.TileIds).SetEquals(ev.Meld.TileIds)) continue;
                var original = new HashSet<uint> { meld.TileIds[0], meld.TileIds[1], meld.TileIds[2] };
                if (original.Count != 3 || original.Contains(meld.TileIds[3])) continue;
                int oldMatches = 0;
                foreach (var old in before)
                    if (old.Kind == PlayerMeldKind.Pon && !old.IsPlaceholder && old.TileIds.Count == 3 &&
                        old.CalledTileId == meld.CalledTileId && old.FromSeat == meld.FromSeat && original.SetEquals(old.TileIds)) oldMatches++;
                if (oldMatches != 1) continue;
                if (group >= 0) { group = -1; return false; }
                group = i;
            }
            return group >= 0;
        }
    }
    public static class V3ConfirmedMeldReconciliation
    {
        public static bool PreservesOldMelds(IReadOnlyList<PlayerMeldState> before, IReadOnlyList<PlayerMeldState> after, IReadOnlyList<ConfirmedVisibleEvent> events)
        {
            var oldKeys = new HashSet<string>(StringComparer.Ordinal);
            var newKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var old in before) if (!oldKeys.Add(old.EntityKey)) return false;
            foreach (var current in after) if (!newKeys.Add(current.EntityKey)) return false;
            var usedTargets = new HashSet<int>();
            foreach (var old in before)
            {
                if (newKeys.Contains(old.EntityKey)) continue;
                int matches = 0, target = -1;
                foreach (var ev in events)
                {
                    if (!V3ConfirmedAddedKan.TryMatch(before, after, ev, out int index)) continue;
                    var candidate = after[index];
                    if (old.Kind != PlayerMeldKind.Pon || old.FromSeat != candidate.FromSeat || old.CalledTileId != candidate.CalledTileId ||
                        old.TileIds.Count != 3 || !new HashSet<uint>(old.TileIds).SetEquals(new[] { candidate.TileIds[0], candidate.TileIds[1], candidate.TileIds[2] })) continue;
                    matches++; target = index;
                }
                if (matches != 1 || !usedTargets.Add(target)) return false;
            }
            return true;
        }
    }
    /// <summary>Matches only a uniquely attributable redacted public placeholder.</summary>
    public static class V3ConfirmedClosedKan
    {
        public static bool TryMatch(IReadOnlyList<PlayerMeldState> before, IReadOnlyList<PlayerMeldState> after,
            int eventCount, out int groupIndex)
            => TryMatch(before, after, eventCount, Array.Empty<ConfirmedVisibleEvent>(), out groupIndex);

        public static bool TryMatch(IReadOnlyList<PlayerMeldState> before, IReadOnlyList<PlayerMeldState> after,
            int eventCount, IReadOnlyList<ConfirmedVisibleEvent> confirmedEvents, out int groupIndex)
        {
            groupIndex = -1;
            if (before == null) throw new ArgumentNullException(nameof(before));
            if (after == null) throw new ArgumentNullException(nameof(after));
            if (eventCount != 1 || after.Count <= before.Count) return false;
            var oldKeys = new HashSet<string>(StringComparer.Ordinal);
            var newKeys = new HashSet<string>(StringComparer.Ordinal);
            bool ValidPlaceholder(PlayerMeldState meld) => !meld.IsPlaceholder ||
                (meld.Kind == PlayerMeldKind.ClosedKan && meld.TileIds.Count == 0 && !meld.CalledTileId.HasValue && meld.FromSeat == -1);
            foreach (PlayerMeldState old in before) if (old == null || !ValidPlaceholder(old) || !oldKeys.Add(old.EntityKey)) return false;
            foreach (PlayerMeldState current in after) if (current == null || !ValidPlaceholder(current) || !newKeys.Add(current.EntityKey)) return false;
            if (!V3ConfirmedMeldReconciliation.PreservesOldMelds(before, after, confirmedEvents)) return false;
            int match = -1;
            for (int i = 0; i < after.Count; i++)
            {
                PlayerMeldState candidate = after[i];
                if (oldKeys.Contains(candidate.EntityKey) || candidate.Kind != PlayerMeldKind.ClosedKan || !candidate.IsPlaceholder) continue;
                if (candidate.TileIds.Count != 0 || candidate.CalledTileId.HasValue || candidate.FromSeat != -1 || match >= 0) return false;
                match = i;
            }
            if (match < 0) return false;
            groupIndex = match;
            return true;
        }
    }
}
