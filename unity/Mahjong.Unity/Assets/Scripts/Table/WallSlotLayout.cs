using System;

namespace Mahjong.Unity.Table
{
    /// <summary>
    /// Geometry for a contiguous range of authorized relative wall positions.
    /// The caller supplies the range; this type never derives it from an offer.
    /// </summary>
    public static class WallSlotLayout
    {
        public const int Rows = 4;
        public const int ColumnsPerPage = 12;
        public const int SlotsPerPage = Rows * ColumnsPerPage;

        public static int PageCount(int remaining)
        {
            if (remaining < 0 || remaining > 136) throw new ArgumentOutOfRangeException(nameof(remaining));
            return Math.Max(1, (remaining + SlotsPerPage - 1) / SlotsPerPage);
        }

        public static int ClampPage(int page, int remaining)
        {
            return Math.Max(0, Math.Min(page, PageCount(remaining) - 1));
        }

        public static bool TryGetCell(int relativeSlot, int remaining, out int page, out int column, out int row)
        {
            PageCount(remaining);
            page = column = row = 0;
            if (relativeSlot < 0 || relativeSlot >= remaining) return false;
            page = relativeSlot / SlotsPerPage;
            int local = relativeSlot % SlotsPerPage;
            column = local / Rows;
            row = local % Rows;
            return true;
        }

        public static bool TryGetRelativeSlot(int page, int column, int row, int remaining, out int relativeSlot)
        {
            int pages = PageCount(remaining);
            relativeSlot = 0;
            if (page < 0 || page >= pages || column < 0 || column >= ColumnsPerPage || row < 0 || row >= Rows)
                return false;
            int value = page * SlotsPerPage + column * Rows + row;
            if (value >= remaining) return false;
            relativeSlot = value;
            return true;
        }

        /// <summary>Locate an absolute live-wall slot without compacting omitted slots.</summary>
        public static bool TryGetAbsoluteCell(int absoluteSlot, int start, int endExclusive,
            out int page, out int column, out int row)
        {
            page = column = row = 0;
            if (start < 0 || endExclusive < start || endExclusive > 122 ||
                absoluteSlot < start || absoluteSlot >= endExclusive) return false;
            return TryGetCell(absoluteSlot - start, endExclusive - start, out page, out column, out row);
        }
    }

    public static class BeamSwapPresentationPolicy
    {
        public static string BindingKey(PlayerTableViewState view)
        {
            if (view == null || view.Own?.Control == null || view.Own.Cheat?.BeamSwap == null) return string.Empty;
            PlayerTableIdentity id = view.Identity;
            return string.Join("|", id.Generation, id.SessionId, id.RoomId, id.RoundId, id.Seat,
                id.ConnectionEpoch, id.OwnerEpoch, id.BindingEpoch, view.Own.Control.ControlEpoch,
                view.Own.Cheat.BeamSwap.OfferId);
        }

        public static bool IsUsable(PlayerTableViewState? view, long now, bool suspended, bool pending, string? expectedOfferId = null)
        {
            PlayerOwnState? own = view?.Own;
            PlayerBeamSwapState? offer = own?.Cheat?.BeamSwap;
            return !suspended && !pending && view != null && view.CanSubmit &&
                view.Identity.Role == PlayerTableRole.Player && own != null &&
                own.Seat == view.Identity.Seat && own.Control != null && !own.Control.ControlledByComputer &&
                offer != null && !string.IsNullOrEmpty(offer.OfferId) &&
                string.Equals(offer.RoundId, view.Identity.RoundId, StringComparison.Ordinal) &&
                string.Equals(own.RoundId, view.Identity.RoundId, StringComparison.Ordinal) &&
                (expectedOfferId == null || string.Equals(expectedOfferId, offer.OfferId, StringComparison.Ordinal)) &&
                (!offer.HasDeadline || (offer.Countdown != null && !offer.Countdown.IsExpired(now)));
        }

        public static bool SameCandidate(PlayerBeamSwapCandidateState? a, PlayerBeamSwapCandidateState? b) =>
            a != null && b != null && a.Slot == b.Slot && a.SlotIndex == b.SlotIndex &&
            a.SlotKind == b.SlotKind && a.TileId == b.TileId &&
            string.Equals(a.CandidateId, b.CandidateId, StringComparison.Ordinal);
    }
}
