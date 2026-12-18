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
    /// <summary>Identifies only an unambiguous, authorized own drawn tile discarded into the public river.</summary>
    public static class V3ConfirmedDiscard
    {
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
                current.Identity.StateVersion <= previous.Identity.StateVersion ||
                !previous.Own.DrawnTileId.HasValue) return null;

            uint tile = previous.Own.DrawnTileId.Value;
            if (current.Own.DrawnTileId == tile) return null;
            foreach (uint closed in current.Own.ClosedTiles) if (closed == tile) return null;
            PlayerSeatState? before = previous.Seat(previous.Identity.Seat);
            PlayerSeatState? after = current.Seat(current.Identity.Seat);
            if (before == null || after == null || !before.HasPublicData || !after.HasPublicData ||
                after.Discards.Count != before.Discards.Count + 1 ||
                after.Discards[after.Discards.Count - 1].TileId != tile) return null;
            for (int i = 0; i < before.Discards.Count; i++)
                if (before.Discards[i].TileId != after.Discards[i].TileId) return null;

            ConfirmedVisibleEvent? match = null;
            foreach (ConfirmedVisibleEvent item in events)
            {
                if (item.Kind != ConfirmedVisibleEventKind.TileDiscarded || item.Seat != current.Identity.Seat ||
                    item.Visibility != ConfirmedEventVisibility.Public || item.TileId != tile ||
                    item.EventSeq <= previous.Identity.EventSeq) continue;
                if (match != null) return null;
                match = item;
            }
            return match;
        }
    }
}
