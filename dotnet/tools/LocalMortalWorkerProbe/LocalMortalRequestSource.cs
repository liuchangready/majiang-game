using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>Trusted authority-side projection. It never exports another seat's hand or draw.</summary>
    internal sealed class LocalMortalRequestSource : ITableAiRequestSource
    {
        private static readonly string[] Winds = { "E", "S", "W", "N" };
        private static readonly string[] Honors = { "E", "S", "W", "N", "P", "F", "C" };
        private const string Suits = "mps";
        private readonly string _roundId;
        private readonly TileId[][]? _openingHands;
        private readonly TileId? _dealerDraw;
        private readonly TileId? _initialDora;
        private readonly long[] _scores;
        private readonly int _sticks;

        internal LocalMortalRequestSource(RoundStateMachine initial, TileId? storedDealerDraw = null)
        {
            _roundId = initial.RoundId;
            _scores = initial.Spec.Scores.ToArray();
            _sticks = initial.Spec.RiichiSticks;
            if (initial.Version == 0 && initial.Events.Count == 0 && initial.Tiles.DoraIndicators.Count == 1 &&
                initial.Tiles.DrawnTile.HasValue && initial.Tiles.DrawnTile.Value.Seat == initial.DealerSeat)
            {
                TileId dealerDraw = initial.Tiles.DrawnTile.Value.Tile;
                var hands = new TileId[4][];
                for (int seat = 0; seat < 4; seat++)
                {
                    var tiles = initial.Tiles.TilesInZone(TileZone.Hand, seat).ToList();
                    if (seat == initial.DealerSeat && !tiles.Remove(dealerDraw)) return;
                    if (tiles.Count != 13) return;
                    hands[seat] = tiles.ToArray();
                }
                _dealerDraw = dealerDraw;
                _initialDora = initial.Tiles.DoraIndicators[0];
                _openingHands = hands;
                return;
            }

            if (!storedDealerDraw.HasValue || initial.Tiles.DoraIndicators.Count == 0 ||
                initial.Events.Any(e => e.Type == RoundEventType.CheatApplied && !IsNonMovingCheat(e.Detail))) return;
            var owned = Enumerable.Range(0, 4)
                .Select(seat => new HashSet<TileId>(initial.Tiles.TilesInZone(TileZone.Hand, seat))).ToArray();
            foreach (RoundEvent e in initial.Events)
                if (e.Type == RoundEventType.TileDiscarded && e.Tile.HasValue && e.Seat >= 0 && e.Seat < 4)
                    owned[e.Seat].Add(e.Tile.Value);
            foreach (RoundMeld meld in initial.Melds)
                foreach (TileId tile in meld.Tiles)
                    if (meld.Kind == RoundMeldKind.ClosedKan || tile != meld.CalledTile)
                        owned[meld.Seat].Add(tile);
            foreach (RoundEvent e in initial.Events)
                if ((e.Type == RoundEventType.TileDrawn || e.Type == RoundEventType.RinshanDrawn) &&
                    (!e.Tile.HasValue || e.Seat < 0 || e.Seat > 3 || !owned[e.Seat].Remove(e.Tile.Value))) return;
            if (!owned[initial.DealerSeat].Remove(storedDealerDraw.Value)) return;
            if (owned.Any(hand => hand.Count != 13) || owned.SelectMany(hand => hand).Distinct().Count() != 52 ||
                owned.Any(hand => hand.Contains(storedDealerDraw.Value))) return;
            _dealerDraw = storedDealerDraw.Value;
            _initialDora = initial.Tiles.DoraIndicators[0];
            _openingHands = owned.Select(hand => hand.OrderBy(tile => tile.Value).ToArray()).ToArray();
        }

        public string Capture(RoundStateMachine round, AiObservation view)
        {
            if (round.RoundId != _roundId || view.RoundId != _roundId)
                throw new TableAiRequestCaptureException("IDENTITY_MISMATCH");
            // These accepted operations only create marks, offers, or off-turn reservations;
            // they do not move a hand tile. A reservation's later physical delivery emits a
            // normal TileDrawn event. Never expose any of their private candidate details.
            // Immediate choices can replace a drawn/hand tile without a matching public draw,
            // so those histories remain unsupported until that change can be represented.
            if (!TryLiveSleeveReplacement(round, out int replacedDrawOrdinal, out TileId replacement))
                throw new TableAiRequestCaptureException("CHEAT_HISTORY");
            if (_openingHands == null || !_dealerDraw.HasValue || !_initialDora.HasValue)
                throw new TableAiRequestCaptureException("OPENING_UNAVAILABLE");

            var events = new List<string>();
            var hands = new string[4];
            for (int seat = 0; seat < 4; seat++)
                hands[seat] = seat == view.Seat ? Strings(_openingHands[seat].Select(Name)) : Strings(Enumerable.Repeat("?", 13));
            events.Add("{\"type\":\"start_kyoku\",\"bakaze\":" + Q(Winds[view.RoundWind - 1]) +
                ",\"dora_marker\":" + Q(Name(_initialDora.Value)) + ",\"kyoku\":" + (view.RoundNumber + 1) +
                ",\"honba\":" + view.HonbaSticks + ",\"kyotaku\":" + _sticks + ",\"oya\":" + view.DealerSeat +
                ",\"scores\":[" + string.Join(",", _scores.Select(x => x.ToString(CultureInfo.InvariantCulture))) +
                "],\"tehais\":[" + string.Join(",", hands) + "]}");
            TileId firstDraw = replacedDrawOrdinal == -2 ? replacement : _dealerDraw.Value;
            events.Add(Draw(view.DealerSeat, view.Seat == view.DealerSeat ? Name(firstDraw) : "?"));
            var lastDraw = new TileId?[4];
            lastDraw[view.DealerSeat] = firstDraw;
            int reach = -1;
            bool reachDiscarded = false;
            var kanUpgrades = new HashSet<TileId>();
            var pons = new List<(RoundMeld Meld, TileId[] Original)>();
            var delayedDora = new List<string>();
            foreach (RoundEvent e in round.Events)
            {
                if (e.Type == RoundEventType.DoraRevealed)
                {
                    if (!e.Tile.HasValue) throw Unsupported();
                    if (e.Tile.Value != _initialDora.Value) delayedDora.Add("{\"type\":\"dora\",\"dora_marker\":" + Q(Name(e.Tile.Value)) + "}");
                    continue;
                }
                if (e.Type != RoundEventType.TileDrawn && e.Type != RoundEventType.RinshanDrawn &&
                    e.Type != RoundEventType.TileDiscarded && e.Type != RoundEventType.ChiDeclared &&
                    e.Type != RoundEventType.PonDeclared && e.Type != RoundEventType.KanDeclared &&
                    e.Type != RoundEventType.ChankanWindowOpened && e.Type != RoundEventType.RiichiDeclared)
                {
                    if (e.Type != RoundEventType.RoundStarted && e.Type != RoundEventType.TilesDealt &&
                        e.Type != RoundEventType.ResponseWindowOpened && e.Type != RoundEventType.ResponseClaimed &&
                        e.Type != RoundEventType.CheatApplied)
                        throw Unsupported();
                    continue;
                }
                if (e.Seat < 0 || e.Seat > 3 || !e.Tile.HasValue) throw Unsupported();
                if (reach >= 0 && reachDiscarded)
                {
                    events.Add("{\"type\":\"reach_accepted\",\"actor\":" + reach + "}");
                    reach = -1;
                    reachDiscarded = false;
                }
                events.AddRange(delayedDora);
                delayedDora.Clear();
                int actor = e.Seat;
                TileId tile = e.Tile.Value;
                switch (e.Type)
                {
                    case RoundEventType.TileDrawn:
                    case RoundEventType.RinshanDrawn:
                        if (e.Ordinal == replacedDrawOrdinal) tile = replacement;
                        lastDraw[actor] = tile;
                        events.Add(Draw(actor, actor == view.Seat ? Name(tile) : "?"));
                        break;
                    case RoundEventType.RiichiDeclared:
                        if (reach != -1) throw Unsupported();
                        reach = actor;
                        events.Add("{\"type\":\"reach\",\"actor\":" + actor + "}");
                        break;
                    case RoundEventType.TileDiscarded:
                        events.Add("{\"type\":\"dahai\",\"actor\":" + actor + ",\"pai\":" + Q(Name(tile)) +
                            ",\"tsumogiri\":" + (lastDraw[actor] == tile ? "true" : "false") + "}");
                        lastDraw[actor] = null;
                        if (reach == actor) reachDiscarded = true;
                        break;
                    case RoundEventType.ChiDeclared:
                    case RoundEventType.PonDeclared:
                    {
                        RoundMeld meld = round.Melds.Single(m => m.Seat == actor && m.CalledTile == tile &&
                            (e.Type == RoundEventType.ChiDeclared ? m.Kind == RoundMeldKind.Chi :
                                m.Kind == RoundMeldKind.Pon || m.Kind == RoundMeldKind.AddedKan));
                        RoundEvent? upgrade = round.Events.SingleOrDefault(x => x.Type == RoundEventType.KanDeclared &&
                            x.Detail == "ADDED_KAN" && x.Seat == actor && x.Ordinal > e.Ordinal && x.Tile.HasValue && meld.Tiles.Contains(x.Tile.Value));
                        TileId[] original = upgrade?.Tile.HasValue == true
                            ? meld.Tiles.Where(t => t != upgrade.Tile.Value).ToArray()
                            : meld.Tiles.ToArray();
                        if (original.Length != 3) throw Unsupported();
                        bool isPon = e.Type == RoundEventType.PonDeclared;
                        if (isPon) pons.Add((meld, original));
                        events.Add(Call(isPon ? "pon" : "chi", actor, meld.FromSeat, tile, original.Where(t => t != tile)));
                        break;
                    }
                    case RoundEventType.ChankanWindowOpened:
                    case RoundEventType.KanDeclared when e.Detail == "ADDED_KAN":
                        if (kanUpgrades.Add(tile))
                        {
                            var original = pons.Single(x => x.Meld.Seat == actor && x.Meld.CalledTile.TypeIndex == tile.TypeIndex).Original;
                            events.Add("{\"type\":\"kakan\",\"actor\":" + actor + ",\"pai\":" + Q(Name(tile)) +
                                ",\"consumed\":" + Strings(original.Select(Name)) + "}");
                        }
                        break;
                    case RoundEventType.KanDeclared:
                    {
                        RoundMeld meld = round.Melds.Single(m => m.Seat == actor &&
                            (m.Kind == RoundMeldKind.ClosedKan || m.Kind == RoundMeldKind.OpenKan) && m.Tiles.Contains(tile));
                        if (meld.Kind == RoundMeldKind.ClosedKan)
                            events.Add("{\"type\":\"ankan\",\"actor\":" + actor + ",\"consumed\":" + Strings(meld.Tiles.Select(Name)) + "}");
                        else
                            events.Add(Call("daiminkan", actor, meld.FromSeat, tile, meld.Tiles.Where(t => t != tile)));
                        break;
                    }
                }
            }
            var options = new List<(int Primary, int Secondary, int Index, int Preferred)>();
            for (int i = 0; i < view.LegalActions.Count; i++) options.Add(Encode(view.LegalActions[i], i, view, round.Window));
            int[] own = new int[34];
            bool[] red = new bool[3];
            foreach (TileId tile in view.MyHandTileIds)
            {
                int type = Type(tile);
                own[type]++;
                if (tile.IsRedFive) red[type / 9] = true;
            }
            string optionsJson = string.Join(",", options.OrderByDescending(x => x.Preferred).Select(x =>
                "{\"primary\":" + x.Primary + ",\"secondary\":" + x.Secondary + ",\"index\":" + x.Index +
                ",\"preferred\":" + x.Preferred + "}"));
            return "{\"seat\":" + view.Seat + ",\"events\":[" + string.Join(",", events) + "],\"options\":[" + optionsJson +
                "],\"own\":[" + string.Join(",", own) + "],\"red\":[" + string.Join(",", red.Select(x => x ? "true" : "false")) + "]}";
        }

        private static (int Primary, int Secondary, int Index, int Preferred) Encode(LegalActionOption action, int index, AiObservation view, RoundResponseWindow? window)
        {
            int priority = action.Tile.HasValue && action.Tile == view.MyDrawnTileId ? 1 : 0;
            int red = action.Tiles.Any(t => t.IsRedFive && (window == null || t != window.TargetTile)) ? 1 : 0;
            switch (action.Kind)
            {
                case LegalActionKind.Draw: return (-1, -1, index, 0);
                case LegalActionKind.Discard when action.Tile.HasValue: return (Discard(action.Tile.Value), -1, index, priority);
                case LegalActionKind.Riichi when action.Tile.HasValue: return (37, Discard(action.Tile.Value), index, priority);
                case LegalActionKind.Chi when window != null: return (38 + window.TargetTile.Rank - action.Tiles.Min(t => t.Rank), -1, index, red);
                case LegalActionKind.Pon: return (41, -1, index, red);
                case LegalActionKind.Kan when action.Tile.HasValue || action.Tiles.Count > 0: return (42, Type(action.Tile ?? action.Tiles[0]), index, red);
                case LegalActionKind.Tsumo:
                case LegalActionKind.Ron: return (43, -1, index, 0);
                case LegalActionKind.Pass: return (45, -1, index, 0);
                default: throw new TableAiRequestCaptureException("UNSUPPORTED_CANDIDATE");
            }
        }

        private static TableAiRequestCaptureException Unsupported() => new TableAiRequestCaptureException("UNSUPPORTED_HISTORY");
        private static bool TryLiveSleeveReplacement(RoundStateMachine round, out int drawOrdinal, out TileId replacement)
        {
            drawOrdinal = -1;
            replacement = default;
            RoundEvent[] moving = round.Events.Where(e => e.Type == RoundEventType.CheatApplied && !IsNonMovingCheat(e.Detail)).ToArray();
            if (moving.Length == 0) return true;
            if (moving.Length != 1 || moving[0].Detail != "SubmitSleeveBloomChoice:OK" ||
                !round.Tiles.DrawnTile.HasValue || round.Tiles.DrawnTile.Value.Seat != moving[0].Seat ||
                round.Events.Any(e => e.Ordinal > moving[0].Ordinal && e.Seat == moving[0].Seat &&
                    (e.Type == RoundEventType.TileDiscarded || e.Type == RoundEventType.TileDrawn ||
                     e.Type == RoundEventType.RinshanDrawn || e.Type == RoundEventType.ChiDeclared ||
                     e.Type == RoundEventType.PonDeclared || e.Type == RoundEventType.KanDeclared))) return false;
            RoundEvent? priorDraw = round.Events.LastOrDefault(e => e.Ordinal < moving[0].Ordinal && e.Seat == moving[0].Seat &&
                (e.Type == RoundEventType.TileDrawn || e.Type == RoundEventType.RinshanDrawn));
            if (priorDraw == null && moving[0].Seat != round.DealerSeat) return false;
            drawOrdinal = priorDraw?.Ordinal ?? -2;
            replacement = round.Tiles.DrawnTile.Value.Tile;
            return true;
        }
        private static bool IsNonMovingCheat(string? detail) =>
            detail == "SubmitTileMark:OK" ||
            detail == "SubmitSleeveBloom:OK" ||
            detail == "SubmitSleeveBloomOffTurn:OK" ||
            detail == "SubmitSleeveBloomOffTurnChoice:OK" ||
            detail == "SubmitBeamSwap:OK" ||
            detail == "ArmDrawCheat:OK";
        private static int Type(TileId tile) => tile.Suit == TileSuit.Sou ? tile.TypeIndex + 9 : tile.Suit == TileSuit.Pin ? tile.TypeIndex - 9 : tile.TypeIndex;
        private static int Discard(TileId tile) => tile.IsRedFive ? 34 + Type(tile) / 9 : Type(tile);
        private static string Name(TileId tile) => tile.IsHonor ? Honors[Type(tile) - 27] :
            tile.Rank.ToString(CultureInfo.InvariantCulture) + Suits[Type(tile) / 9] + (tile.IsRedFive ? "r" : "");
        private static string Q(string value) => "\"" + value + "\"";
        private static string Strings(IEnumerable<string> values) => "[" + string.Join(",", values.Select(Q)) + "]";
        private static string Draw(int actor, string tile) => "{\"type\":\"tsumo\",\"actor\":" + actor + ",\"pai\":" + Q(tile) + "}";
        private static string Call(string type, int actor, int target, TileId tile, IEnumerable<TileId> consumed) =>
            "{\"type\":" + Q(type) + ",\"actor\":" + actor + ",\"target\":" + target + ",\"pai\":" + Q(Name(tile)) +
            ",\"consumed\":" + Strings(consumed.Select(Name)) + "}";
    }
}
