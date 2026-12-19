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

    /// <summary>Finds marks due at a confirmed settlement while their owner projection still authorizes them.</summary>
    public static class V3ConfirmedMarkExpiry
    {
        public static IReadOnlyList<uint> Find(PlayerTableViewState? before, PlayerTableViewState? after, bool baseline)
        {
            var result = new List<uint>();
            if (baseline || before == null || after == null || !before.Identity.IsPrivateAuthorized || !after.Identity.IsPrivateAuthorized ||
                before.Identity.Role != PlayerTableRole.Player || after.Identity.Role != PlayerTableRole.Player ||
                before.Identity.Generation != after.Identity.Generation || before.Identity.Seat != after.Identity.Seat ||
                before.Identity.ConnectionEpoch != after.Identity.ConnectionEpoch || before.Identity.OwnerEpoch != after.Identity.OwnerEpoch ||
                before.Identity.BindingEpoch != after.Identity.BindingEpoch ||
                !string.Equals(before.Identity.SessionId, after.Identity.SessionId, StringComparison.Ordinal) ||
                !string.Equals(before.Identity.RoomId, after.Identity.RoomId, StringComparison.Ordinal) ||
                !string.Equals(before.Identity.ScopeId, after.Identity.ScopeId, StringComparison.Ordinal) ||
                !string.Equals(before.Identity.RoundId, after.Identity.RoundId, StringComparison.Ordinal) ||
                string.IsNullOrEmpty(after.Identity.RoundId) || after.Identity.StateVersion <= before.Identity.StateVersion ||
                after.Identity.EventSeq < before.Identity.EventSeq || before.Board.Phase == PlayerGamePhase.RoundEnd ||
                after.Board.Phase != PlayerGamePhase.RoundEnd ||
                !string.Equals(after.Board.SettlementRoundId, after.Identity.RoundId, StringComparison.Ordinal) ||
                before.Own?.Control == null || after.Own?.Control == null ||
                before.Own.Control.ControlledByComputer || after.Own.Control.ControlledByComputer ||
                before.Own.Control.ControlEpoch != after.Own.Control.ControlEpoch ||
                before.Own.Cheat?.TileMark == null || after.Own.Cheat?.TileMark == null) return result;

            IReadOnlyList<uint> due = FindTerminal(after);
            if (due.Count == 0) return result;
            var dueSet = new HashSet<uint>(due);
            var groups = after.Own.Cheat.TileMark.Groups;
            foreach (PlayerTileMarkGroupState group in groups)
            {
                if (group.Tiles.Count == 0 || !dueSet.Contains(group.Tiles[0].TileId)) continue;
                PlayerTileMarkGroupState? prior = null;
                foreach (PlayerTileMarkGroupState candidate in before.Own.Cheat.TileMark.Groups)
                    if (string.Equals(candidate.GroupId, group.GroupId, StringComparison.Ordinal)) { prior = candidate; break; }
                if (prior == null || prior.CreatedRoundOrdinal != group.CreatedRoundOrdinal ||
                    prior.ExpiresAfterRoundOrdinal != group.ExpiresAfterRoundOrdinal ||
                    !string.Equals(prior.CreatedRoundId, group.CreatedRoundId, StringComparison.Ordinal) || prior.Tiles.Count != group.Tiles.Count) continue;
                var old = new HashSet<uint>();
                foreach (PlayerMarkedTileState tile in prior.Tiles) old.Add(tile.TileId);
                bool same = old.Count == group.Tiles.Count;
                foreach (PlayerMarkedTileState tile in group.Tiles) same &= old.Contains(tile.TileId) && dueSet.Contains(tile.TileId);
                if (!same) continue;
                foreach (PlayerMarkedTileState tile in group.Tiles) result.Add(tile.TileId);
            }
            return result;
        }

        /// <summary>At a baseline or with animation disabled, resolve the authorized settled terminal without replay.</summary>
        public static IReadOnlyList<uint> FindTerminal(PlayerTableViewState? after)
        {
            var result = new List<uint>();
            if (after == null || !after.Identity.IsPrivateAuthorized || after.Identity.Role != PlayerTableRole.Player ||
                string.IsNullOrEmpty(after.Identity.RoundId) || after.Board.Phase != PlayerGamePhase.RoundEnd ||
                !string.Equals(after.Board.SettlementRoundId, after.Identity.RoundId, StringComparison.Ordinal) ||
                after.Own?.Control == null || after.Own.Control.ControlledByComputer || after.Own.Cheat?.TileMark == null) return result;
            var groups = after.Own.Cheat.TileMark.Groups;
            int? ordinal = after.Own.LocalWallPositions?.DealtRoundOrdinal;
            foreach (PlayerTileMarkGroupState group in groups)
            {
                if (!string.Equals(group.CreatedRoundId, after.Identity.RoundId, StringComparison.Ordinal)) continue;
                if (group.CreatedRoundOrdinal <= 0 || (ordinal.HasValue && ordinal.Value != group.CreatedRoundOrdinal)) return result;
                ordinal = group.CreatedRoundOrdinal;
            }
            if (!ordinal.HasValue) return result;
            foreach (PlayerTileMarkGroupState group in groups)
            {
                if (group.CreatedRoundOrdinal <= 0 || group.CreatedRoundOrdinal > ordinal.Value ||
                    group.ExpiresAfterRoundOrdinal < group.CreatedRoundOrdinal || group.ExpiresAfterRoundOrdinal > ordinal.Value) continue;
                foreach (PlayerMarkedTileState tile in group.Tiles) result.Add(tile.TileId);
            }
            return result;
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

        public static bool IsReservedNormalDraw(PlayerTableViewState previous, PlayerTableViewState current, ConfirmedVisibleEvent draw)
        {
            if (previous == null || current == null || draw == null || draw.Kind != ConfirmedVisibleEventKind.TileDrawn) return false;
            PlayerSleeveBloomReservationState? reservation = previous.Own?.Cheat?.SleeveBloomReservation;
            return reservation != null && !string.IsNullOrEmpty(reservation.OfferId) &&
                string.Equals(reservation.RoundId, current.Identity.RoundId, StringComparison.Ordinal) &&
                current.Own?.Cheat != null && current.Own.Cheat.SleeveBloomReservation == null &&
                draw.TileId == reservation.TileId && ReferenceEquals(FindOwnDraw(previous, current, new[] { draw }), draw);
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
