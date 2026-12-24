#nullable enable
using System;
using System.Collections.Generic;
using Mahjong.Domain;
using Mahjong.Domain.Rules;

namespace Mahjong.Unity.UI.Prototype
{
    /// <summary>Read-only shape waits. Only the authoritative decision can enable Ron or Tsumo.</summary>
    public sealed class V3Tenpai
    {
        public readonly struct Wait
        {
            public readonly int Face;
            public readonly int Unseen;
            internal Wait(int face, int unseen) { Face = face; Unseen = unseen; }
        }

        private readonly List<Wait> _waits = new List<Wait>(13);
        private readonly List<TileId> _closed = new List<TileId>(13);
        private readonly int[] _visible = new int[34];
        private readonly bool[] _discarded = new bool[34];
        private readonly bool[] _seen = new bool[136];
        public IReadOnlyList<Wait> Waits => _waits;
        public bool Furiten { get; private set; }

        public void Clear()
        {
            Furiten = false;
            _waits.Clear();
            _closed.Clear();
            Array.Clear(_visible, 0, _visible.Length);
            Array.Clear(_discarded, 0, _discarded.Length);
            Array.Clear(_seen, 0, _seen.Length);
        }

        private void See(uint id)
        {
            if (id >= 136 || _seen[id]) return;
            _seen[id] = true;
            _visible[id / 4]++;
        }

        public void Evaluate(V3TableRenderState state)
        {
            Clear();
            if (!state.ShowTenpai || !state.HasBoardData || !state.IsPrivateAuthorized) return;
            int count = state.HandTileIds.Count;
            int total = count + (state.DrawnTileId.HasValue ? 1 : 0);
            int needed = 13 - 3 * state.Public[0].Groups.Count;
            if (needed < 1 || total < needed || total > needed + 1) return;

            // A separated draw keeps the existing waits until the player selects a discard.
            // After a call there is no separate draw, so wait for an explicit choice.
            int omit = state.TenpaiPreview ? state.Selected : state.DrawnTileId.HasValue ? count : -1;
            if (state.TenpaiPreview && (omit < 0 || omit >= total)) return;
            if (total - (omit >= 0 ? 1 : 0) != needed) return;
            for (int i = 0; i < total; i++)
            {
                uint id = i < count ? state.HandTileIds[i] : state.DrawnTileId!.Value;
                if (id >= 136 || _seen[id]) { Clear(); return; }
                See(id);
                if (i != omit) _closed.Add(new TileId((int)id));
                else if (state.TenpaiPreview) _discarded[id / 4] = true;
            }

            var waits = HandDecomposer.CalculateWaits(_closed);
            if (waits.Count == 0) return;
            foreach (uint id in state.DoraIndicatorIds) See(id);
            foreach (uint id in state.SleeveTileIds) See(id);
            for (int seat = 0; seat < 4; seat++)
            {
                var player = state.Public[seat];
                foreach (uint? id in player.RiverTileIds)
                {
                    if (!id.HasValue || id.Value >= 136) continue;
                    See(id.Value);
                    if (seat == 0) _discarded[id.Value / 4] = true;
                }
                foreach (var meld in player.Groups)
                {
                    foreach (uint? id in meld.TileIds) if (id.HasValue) See(id.Value);
                    if (meld.AddedTileId.HasValue) See(meld.AddedTileId.Value);
                    // A visible closed kan proves all four copies, even with its ends face down.
                    if (meld.Called < 0 && meld.TileIds.Length == 4 && meld.TileIds[1] is uint middle && middle < 136)
                        _visible[middle / 4] = 4;
                }
                foreach (uint id in player.KnownHandTileIds) See(id);
            }

            // Called discards can leave the river, but still count towards furiten.
            foreach (uint id in state.OwnDiscardHistory) if (id < 136) _discarded[id / 4] = true;
            Furiten = state.Furiten;
            foreach (int kind in waits)
            {
                Furiten |= _discarded[kind];
                // The domain and V3 use different suit orders. Count red fives with ordinary fives.
                if (V3FaceCatalog.TryMapTileIdToFaceIndex((uint)(kind * 4), out int face))
                    _waits.Add(new Wait(face, Math.Max(0, 4 - _visible[kind])));
            }
        }
    }
}
