#nullable enable
using System;
using System.Collections.Generic;

namespace Mahjong.Unity.Table
{
    public enum V3VisualSource { None, TypedEvents, Difference }

    public static class V3VisualDispatch
    {
        public static V3VisualSource Select(bool interactionAccepted, bool baseline, bool typedIncremental,
            bool typedAcceptedNew, bool differenceAcceptedNew)
        {
            if (!interactionAccepted || baseline) return V3VisualSource.None;
            if (typedIncremental) return typedAcceptedNew ? V3VisualSource.TypedEvents : V3VisualSource.None;
            return differenceAcceptedNew ? V3VisualSource.Difference : V3VisualSource.None;
        }
    }
    /// <summary>Identifies an unambiguous authorized own discard using physical entities.</summary>
    public static class V3ConfirmedDiscard
    {
        public static ConfirmedVisibleEvent? FindPublicDraw(PlayerTableViewState previous, PlayerTableViewState current,
            IReadOnlyList<ConfirmedVisibleEvent> events)
        {
            if (previous == null || current == null || events == null ||
                !previous.Identity.IsPrivateAuthorized || !current.Identity.IsPrivateAuthorized ||
                previous.Identity.Role != PlayerTableRole.Player || current.Identity.Role != PlayerTableRole.Player ||
                previous.Identity.Seat != current.Identity.Seat || previous.Identity.Generation != current.Identity.Generation ||
                previous.Identity.BindingEpoch != current.Identity.BindingEpoch || previous.Identity.OwnerEpoch != current.Identity.OwnerEpoch ||
                previous.Identity.ConnectionEpoch != current.Identity.ConnectionEpoch ||
                !string.Equals(previous.Identity.SessionId, current.Identity.SessionId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoomId, current.Identity.RoomId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoundId, current.Identity.RoundId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.ScopeId, current.Identity.ScopeId, StringComparison.Ordinal) ||
                previous.Own?.Control == null || current.Own?.Control == null ||
                previous.Own.Control.ControlledByComputer || current.Own.Control.ControlledByComputer ||
                previous.Own.Control.ControlEpoch != current.Own.Control.ControlEpoch ||
                current.Identity.StateVersion <= previous.Identity.StateVersion) return null;
            ConfirmedVisibleEvent? match = null;
            foreach (ConfirmedVisibleEvent item in events)
            {
                if (item.Kind != ConfirmedVisibleEventKind.TileDrawn || item.Visibility != ConfirmedEventVisibility.Public ||
                    item.Seat < 0 || item.Seat > 3 || item.Seat == current.Identity.Seat ||
                    item.EventSeq <= previous.Identity.EventSeq || item.EventSeq > current.Identity.EventSeq) continue;
                PlayerSeatState? before = previous.Seat(item.Seat), after = current.Seat(item.Seat);
                if (before == null || after == null || !before.HasPublicData || !after.HasPublicData ||
                    !before.HandCount.HasValue || !after.HandCount.HasValue ||
                    after.HandCount.Value != before.HandCount.Value + 1 || before.Discards.Count != after.Discards.Count ||
                    before.Melds.Count != after.Melds.Count) continue;
                if (match != null) return null;
                match = item;
            }
            return match;
        }
        public static ConfirmedVisibleEvent? FindOwnDraw(PlayerTableViewState previous, PlayerTableViewState current,
            IReadOnlyList<ConfirmedVisibleEvent> events)
        {
            if (previous == null || current == null || events == null ||
                !previous.Identity.IsPrivateAuthorized || !current.Identity.IsPrivateAuthorized ||
                previous.Identity.Role != PlayerTableRole.Player || current.Identity.Role != PlayerTableRole.Player ||
                previous.Identity.Seat != current.Identity.Seat || previous.Identity.Generation != current.Identity.Generation ||
                previous.Identity.BindingEpoch != current.Identity.BindingEpoch || previous.Identity.OwnerEpoch != current.Identity.OwnerEpoch ||
                previous.Identity.ConnectionEpoch != current.Identity.ConnectionEpoch ||
                !string.Equals(previous.Identity.SessionId, current.Identity.SessionId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoomId, current.Identity.RoomId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoundId, current.Identity.RoundId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.ScopeId, current.Identity.ScopeId, StringComparison.Ordinal) ||
                previous.Own?.Control == null || current.Own?.Control == null ||
                previous.Own.Seat != previous.Identity.Seat || current.Own.Seat != current.Identity.Seat ||
                previous.Own.Control.ControlledByComputer || current.Own.Control.ControlledByComputer ||
                previous.Own.Control.ControlEpoch != current.Own.Control.ControlEpoch ||
                current.Identity.StateVersion <= previous.Identity.StateVersion || previous.Own.DrawnTileId.HasValue ||
                !current.Own.DrawnTileId.HasValue) return null;
            uint tile = current.Own.DrawnTileId.Value;
            var oldTiles = new HashSet<uint>();
            foreach (uint closed in previous.Own.ClosedTiles) if (!oldTiles.Add(closed) || closed == tile) return null;
            foreach (uint closed in current.Own.ClosedTiles) if (!oldTiles.Remove(closed)) return null;
            if (oldTiles.Count != 0) return null;
            ConfirmedVisibleEvent? match = null;
            foreach (ConfirmedVisibleEvent item in events)
            {
                if ((item.Kind != ConfirmedVisibleEventKind.TileDrawn && item.Kind != ConfirmedVisibleEventKind.RinshanDraw) ||
                    item.Visibility != ConfirmedEventVisibility.Private ||
                    item.OwnerSeat != current.Identity.Seat || item.Seat != current.Identity.Seat || item.TileId != tile ||
                    item.EventSeq <= previous.Identity.EventSeq || item.EventSeq > current.Identity.EventSeq) continue;
                if (match != null) return null;
                match = item;
            }
            return match;
        }
        /// <summary>Matches only a public appended discard; never inspects an opponent's concealed hand.</summary>
        public static ConfirmedVisibleEvent? FindOpponent(PlayerTableViewState previous, PlayerTableViewState current,
            IReadOnlyList<ConfirmedVisibleEvent> events)
        {
            if (previous == null || current == null || events == null ||
                !previous.Identity.IsPrivateAuthorized || !current.Identity.IsPrivateAuthorized ||
                previous.Identity.Role != PlayerTableRole.Player || current.Identity.Role != PlayerTableRole.Player ||
                previous.Identity.Seat != current.Identity.Seat || previous.Identity.Generation != current.Identity.Generation ||
                previous.Identity.BindingEpoch != current.Identity.BindingEpoch || previous.Identity.OwnerEpoch != current.Identity.OwnerEpoch ||
                previous.Identity.ConnectionEpoch != current.Identity.ConnectionEpoch ||
                !string.Equals(previous.Identity.SessionId, current.Identity.SessionId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoomId, current.Identity.RoomId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoundId, current.Identity.RoundId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.ScopeId, current.Identity.ScopeId, StringComparison.Ordinal) ||
                previous.Own?.Control == null || current.Own?.Control == null ||
                previous.Own.Control.ControlledByComputer || current.Own.Control.ControlledByComputer ||
                previous.Own.Control.ControlEpoch != current.Own.Control.ControlEpoch ||
                current.Identity.StateVersion <= previous.Identity.StateVersion) return null;
            ConfirmedVisibleEvent? match = null;
            foreach (ConfirmedVisibleEvent item in events)
            {
                if (item.Kind != ConfirmedVisibleEventKind.TileDiscarded || item.Visibility != ConfirmedEventVisibility.Public ||
                    item.Seat < 0 || item.Seat > 3 || item.Seat == current.Identity.Seat || !item.TileId.HasValue ||
                    item.EventSeq <= previous.Identity.EventSeq || item.EventSeq > current.Identity.EventSeq) continue;
                PlayerSeatState? before = previous.Seat(item.Seat), after = current.Seat(item.Seat);
                if (before == null || after == null || !before.HasPublicData || !after.HasPublicData ||
                    after.Discards.Count != before.Discards.Count + 1 ||
                    after.Discards[after.Discards.Count - 1].TileId != item.TileId.Value) continue;
                bool prefix = true;
                for (int i = 0; i < before.Discards.Count; i++)
                    if (before.Discards[i].TileId != after.Discards[i].TileId) { prefix = false; break; }
                if (!prefix) continue;
                if (match != null) return null;
                match = item;
            }
            return match;
        }
        public static ConfirmedVisibleEvent? Find(PlayerTableViewState previous, PlayerTableViewState current,
            IReadOnlyList<ConfirmedVisibleEvent> events)
        {
            if (previous == null || current == null || events == null ||
                !previous.Identity.IsPrivateAuthorized || !current.Identity.IsPrivateAuthorized ||
                previous.Identity.Role != PlayerTableRole.Player || current.Identity.Role != PlayerTableRole.Player ||
                previous.Identity.Seat != current.Identity.Seat || previous.Own == null || current.Own == null ||
                previous.Own.Seat != previous.Identity.Seat || current.Own.Seat != current.Identity.Seat ||
                previous.Identity.Generation != current.Identity.Generation ||
                previous.Identity.BindingEpoch != current.Identity.BindingEpoch ||
                previous.Identity.OwnerEpoch != current.Identity.OwnerEpoch ||
                previous.Identity.ConnectionEpoch != current.Identity.ConnectionEpoch ||
                !string.Equals(previous.Identity.SessionId, current.Identity.SessionId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoomId, current.Identity.RoomId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.RoundId, current.Identity.RoundId, StringComparison.Ordinal) ||
                !string.Equals(previous.Identity.ScopeId, current.Identity.ScopeId, StringComparison.Ordinal) ||
                previous.Own.Control == null || current.Own.Control == null ||
                previous.Own.Control.ControlledByComputer || current.Own.Control.ControlledByComputer ||
                previous.Own.Control.ControlEpoch != current.Own.Control.ControlEpoch ||
                current.Identity.StateVersion <= previous.Identity.StateVersion) return null;

            PlayerSeatState? before = previous.Seat(previous.Identity.Seat);
            PlayerSeatState? after = current.Seat(current.Identity.Seat);
            if (before == null || after == null || !before.HasPublicData || !after.HasPublicData ||
                after.Discards.Count != before.Discards.Count + 1) return null;
            uint tile = after.Discards[after.Discards.Count - 1].TileId;
            var oldTiles = new HashSet<uint>();
            foreach (uint closed in previous.Own.ClosedTiles) if (!oldTiles.Add(closed)) return null;
            if (previous.Own.DrawnTileId is uint oldDraw && !oldTiles.Add(oldDraw)) return null;
            if (!oldTiles.Remove(tile)) return null;
            foreach (uint closed in current.Own.ClosedTiles) if (!oldTiles.Remove(closed)) return null;
            if (current.Own.DrawnTileId is uint newDraw && !oldTiles.Remove(newDraw)) return null;
            if (oldTiles.Count != 0) return null;
            for (int i = 0; i < before.Discards.Count; i++)
                if (before.Discards[i].TileId != after.Discards[i].TileId) return null;

            ConfirmedVisibleEvent? match = null;
            foreach (ConfirmedVisibleEvent item in events)
            {
                if (item.Kind != ConfirmedVisibleEventKind.TileDiscarded || item.Seat != current.Identity.Seat ||
                    item.Visibility != ConfirmedEventVisibility.Public || item.TileId != tile ||
                    item.EventSeq <= previous.Identity.EventSeq || item.EventSeq > current.Identity.EventSeq) continue;
                if (match != null) return null;
                match = item;
            }
            return match;
        }
    }
}
