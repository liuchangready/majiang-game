using System;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.LocalHost;

namespace Mahjong.Unity.Tests.PlayMode
{
    internal sealed class V3ControlledCallPolicy : ILocalOrdinaryPolicy
    {
        private readonly int _seat, _source; private readonly LegalActionKind _kind; private readonly bool _added, _closed; private int _selected;
        private bool _sourceSelected, _gateUsed;
        private readonly TaskCompletionSource<bool>? _gate;
        internal V3ControlledCallPolicy(int seat, RoundMeldKind kind, bool gated = false, bool humanSource = false)
        { _seat = seat; _source = V3ControlledCallFixtures.SourceSeat(seat, kind, humanSource); _added = kind == RoundMeldKind.AddedKan; _closed = kind == RoundMeldKind.ClosedKan; _kind = kind == RoundMeldKind.Chi ? LegalActionKind.Chi : kind == RoundMeldKind.Pon ? LegalActionKind.Pon : LegalActionKind.Kan; if (gated) _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); }
        internal void Release() => _gate?.TrySetResult(true);
        public Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(AiObservation observation, string? request, string? error, CancellationToken cancellationToken)
        {
            for (int i = 0; i < observation.LegalActions.Count; i++)
            {
                var action = observation.LegalActions[i];
                if (!_closed && !_sourceSelected && action.Seat == _source && action.Kind == LegalActionKind.Discard &&
                    action.Tile.HasValue && action.Tile.Value == TileId.FromTypeIndex(4, 3))
                { _sourceSelected = true; return Select(i, cancellationToken); }
                if (action.Seat != _seat) continue;
                bool desired = _added ? (_selected == 0 && action.Kind == LegalActionKind.Pon) ||
                    (_selected == 1 && action.Kind == LegalActionKind.Kan && action.OptionId != null && action.OptionId.StartsWith("added-kan-", StringComparison.Ordinal)) :
                    _selected == 0 && action.Kind == _kind;
                if (desired) { _selected++; return Select(i, cancellationToken); }
            }
            for (int i = 0; i < observation.LegalActions.Count; i++)
                if (observation.LegalActions[i].Kind == LegalActionKind.Pass) return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
            for (int i = 0; i < observation.LegalActions.Count; i++)
                if (observation.LegalActions[i].Kind == LegalActionKind.Discard) return Task.FromResult(new LocalOrdinaryPolicyResult(i, false));
            return Task.FromResult(new LocalOrdinaryPolicyResult(0, false));
        }
        private Task<LocalOrdinaryPolicyResult> Select(int index, CancellationToken cancellationToken)
        {
            if (_gate != null && !_gateUsed) { _gateUsed = true; return WaitForRelease(index, cancellationToken); }
            return Task.FromResult(new LocalOrdinaryPolicyResult(index, false));
        }
        private async Task<LocalOrdinaryPolicyResult> WaitForRelease(int index, CancellationToken cancellationToken)
        {
            using (cancellationToken.Register(() => _gate!.TrySetCanceled())) await _gate!.Task.ConfigureAwait(false);
            return new LocalOrdinaryPolicyResult(index, false);
        }
    }

    // Test-only legal initial positions. Commands after this point are adjudicated by LocalHost.
    internal static class V3ControlledCallFixtures
    {
        internal static int SourceSeat(int caller, RoundMeldKind kind, bool humanSource = false) =>
            humanSource ? 0 : kind != RoundMeldKind.Chi && kind != RoundMeldKind.ClosedKan && caller == 1 ? 3 : (caller + 3) % 4;
        internal static RoundStateMachine BuildInitial(int caller, RoundMeldKind kind, bool humanSource = false)
        {
            int dealer = kind == RoundMeldKind.ClosedKan ? caller : SourceSeat(caller, kind, humanSource);
            var positions = new TilePlacement[136]; var used = new bool[136];
            void Place(TileId tile, TilePosition position)
            {
                if (used[tile.Value]) throw new InvalidOperationException("duplicate fixture entity");
                used[tile.Value] = true; positions[tile.Value] = new TilePlacement(tile, position);
            }
            TileId called = TileId.FromTypeIndex(4, 3);
            Place(called, TilePosition.Hand(dealer, 13));
            if (kind == RoundMeldKind.AddedKan) Place(TileId.FromTypeIndex(4, 2), TilePosition.Wall(3));
            int placed = kind == RoundMeldKind.Chi ? 2 : kind == RoundMeldKind.Pon || kind == RoundMeldKind.AddedKan ? 2 : 3;
            for (int i = 0; i < placed; i++)
                Place(kind == RoundMeldKind.Chi ? TileId.FromTypeIndex(i == 0 ? 3 : 5, 0) : TileId.FromTypeIndex(4, i), TilePosition.Hand(caller, i));
            for (int seat = 0; seat < 4; seat++)
                for (int slot = seat == caller ? placed : 0; slot < 13; slot++)
                    Place(new TileId(Array.FindIndex(used, value => !value)), TilePosition.Hand(seat, slot));
            int dora = -1;
            for (int slot = 0; slot < 14; slot++)
            { int tile = Array.FindIndex(used, value => !value); Place(new TileId(tile), TilePosition.DeadWall(slot)); if (slot == 4) dora = tile; }
            int wall = 0;
            if (kind == RoundMeldKind.AddedKan)
            {
                for (; wall < 3; wall++) Place(new TileId(Array.FindIndex(used, value => !value)), TilePosition.Wall(wall));
                wall = 4;
            }
            for (int tile = 0; tile < 136; tile++) if (!used[tile]) Place(new TileId(tile), TilePosition.Wall(wall++));
            var map = TilePositionMap.FromPlacements(positions, 0, wall, 0, doraIndicators: new[] { new TileId(dora) },
                drawnTile: new DrawnTileEvidence(called, dealer, DrawSource.Wall));
            var round = RoundStateMachine.CreateDealt(new RoundSpec("v3-controlled-call", dealer, 1, 0, 0,
                new long[] { 25000, 25000, 25000, 25000 }, 0), map, RoundPhase.CheatWindow);
            return round;
        }
    }
}
