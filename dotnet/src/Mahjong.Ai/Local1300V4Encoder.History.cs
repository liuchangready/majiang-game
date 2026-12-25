using System;
using System.Collections.Generic;
using Mahjong.Domain;
using Mahjong.Domain.Rules;

namespace Mahjong.Ai
{
    public static partial class Local1300V4Encoder
    {
        // Slot positions are relative to the viewer. An opening dealer offset and
        // a call that skips a player both consume positions without a discard.
        private sealed class RiverEntry
        {
            internal TileId Tile;
            internal bool FromHand, Declaration, Dora;
            internal VisibleEvent? Call;
            internal readonly List<int> Kans = new List<int>();
        }

        private sealed class SeatRiver
        {
            internal readonly List<RiverEntry?> Positions = new List<RiverEntry?>();
            internal readonly List<List<TileId>> Open = new List<List<TileId>>();
            internal readonly List<int> Closed = new List<int>();
            internal RiverEntry Pending = new RiverEntry();
            internal bool Declared, Accepted;
            internal RiverEntry? LastHandCut, Declaration;
        }

        internal static int NextDora(int indicator)
        {
            if (indicator < 27) return indicator % 9 == 8 ? indicator - 8 : indicator + 1;
            return indicator == 30 ? 27 : indicator == 33 ? 31 : indicator + 1;
        }

        private static void WriteTileFlags(FeatureWriter w, int row, RiverEntry? cut)
        {
            if (cut == null) return;
            w.Set(row, ModelTileMapping.FromTile(cut.Tile), 1);
            if (cut.Tile.IsRedFive) w.Broadcast(row + 1, 1);
            if (cut.Dora) w.Broadcast(row + 2, 1);
        }

        private static void WritePosition(FeatureWriter w, int row, RiverEntry entry, bool self)
        {
            if (!self && entry.Call is VisibleEvent call)
            {
                int a = ModelTileMapping.FromTile(call.Tiles[1]), b = ModelTileMapping.FromTile(call.Tiles[2]);
                w.Set(row, Math.Min(a, b), 1);
                w.Set(row + 1, Math.Max(a, b), 1);
            }
            int kanRow = self ? row : row + 2;
            foreach (int type in entry.Kans) w.Set(kanRow, type, 1);
            WriteTileFlags(w, kanRow + 1, entry);
            if (!self && entry.FromHand) w.Broadcast(row + 6, 1);
            if (!self && entry.Declaration) w.Broadcast(row + 7, 1);
        }

        private static void WriteRiver(FeatureWriter w, int seat, SeatRiver river, int turns)
        {
            bool self = seat == 0;
            int start = self ? 35 : 132 + 195 * (seat - 1);
            int width = self ? 4 : 8;
            int tail = start + width * 24;
            var copies = new int[34];
            for (int i = 0; i < river.Positions.Count; i++)
            {
                RiverEntry? cut = river.Positions[i];
                if (cut == null) continue;
                int reverse = river.Positions.Count - i - 1;
                if (i < 6) WritePosition(w, start + width * i, cut, self);
                if (reverse < 18) WritePosition(w, start + width * (6 + reverse), cut, self);
                int t = ModelTileMapping.FromTile(cut.Tile);
                float recency = (float)Math.Exp(-0.2 * (turns - i - 1));
                w.Set(tail, t, recency);
                if (!self && cut.FromHand) w.Set(tail + 1, t, recency);
                if (!self && cut.Declaration) w.Set(tail + 2, t, recency);
                w.Set(723 + seat * 7 + copies[t]++, t, 1);
                if (cut.Tile.IsRedFive) w.Broadcast(727 + seat * 7 + t / 9, 1);
            }
            for (int i = 0; i < river.Open.Count; i++)
            {
                int row = 751 + seat * 20 + i * 5;
                var counts = new int[34];
                foreach (TileId tile in river.Open[i])
                {
                    int t = ModelTileMapping.FromTile(tile);
                    w.Set(row + counts[t]++, t, 1);
                    if (tile.IsRedFive) w.Broadcast(row + 4, 1);
                }
            }
            foreach (int t in river.Closed) w.Set(831 + seat, t, 1);
            if (self) return;
            WriteTileFlags(w, 836 + (seat - 1) * 3, river.LastHandCut);
            WriteTileFlags(w, 845 + (seat - 1) * 3, river.Declaration);
            if (river.Declared) w.Broadcast(853 + seat, 1);
            if (river.Accepted) w.Broadcast(856 + seat, 1);
        }

        static partial void WriteHistory(SeatFrame frame, EncoderStage stage, FeatureWriter writer)
        {
            for (int row = 35; row <= 888; row++) writer.MarkRow(row);
            var o = frame.Observation;
            var rivers = new[] { new SeatRiver(), new SeatRiver(), new SeatRiver(), new SeatRiver() };
            int[] bonus = new int[34];
            int draws = 0, indicators = 0;
            int dealer = ModelTileMapping.RelativeSeat(o.Seat, o.DealerSeat);
            for (int s = 0; s < dealer; s++) rivers[s].Positions.Add(null);
            RiverEntry? response = null;
            var known = new HashSet<TileId>(o.MyHandTileIds);
            var melds = new List<Meld>();
            foreach (VisibleEvent e in frame.History.Events)
            {
                writer.Stop.ThrowIfCancellationRequested();
                if (e.Kind == VisibleEventKind.DoraRevealed)
                {
                    if (indicators >= o.VisibleDoraIndicators.Count || e.Tiles[0] != o.VisibleDoraIndicators[indicators])
                        throw new ArgumentException("Dora history does not match the observation.");
                    indicators++;
                    bonus[NextDora(ModelTileMapping.FromTile(e.Tiles[0]))]++;
                    known.Add(e.Tiles[0]);
                    continue;
                }
                int seat = ModelTileMapping.RelativeSeat(o.Seat, e.Seat);
                var r = rivers[seat];
                switch (e.Kind)
                {
                    case VisibleEventKind.DealerDraw:
                    case VisibleEventKind.Draw:
                    case VisibleEventKind.RinshanDraw:
                        draws++;
                        response = null;
                        break;
                    case VisibleEventKind.RiichiDeclared:
                        r.Declared = true;
                        break;
                    case VisibleEventKind.RiichiAccepted:
                        r.Accepted = true;
                        break;
                    case VisibleEventKind.Discard:
                        var cut = r.Pending;
                        if (!e.Tsumogiri.HasValue && cut.Call == null)
                            throw new ArgumentException("Missing hand-discard evidence.");
                        cut.Tile = e.Tiles[0];
                        known.Add(cut.Tile);
                        cut.Dora = bonus[ModelTileMapping.FromTile(cut.Tile)] > 0;
                        cut.FromHand = e.Tsumogiri != true;
                        if (cut.FromHand) r.LastHandCut = cut;
                        if (r.Declared && !r.Accepted)
                        {
                            cut.Declaration = true;
                            r.Declaration = cut;
                        }
                        r.Positions.Add(cut);
                        r.Pending = new RiverEntry();
                        response = seat == 0 ? null : cut;
                        break;
                    case VisibleEventKind.ChankanWindow:
                        known.Add(e.Tiles[0]);
                        response = new RiverEntry { Tile = e.Tiles[0], Dora = bonus[ModelTileMapping.FromTile(e.Tiles[0])] > 0 };
                        break;
                    case VisibleEventKind.Chi:
                    case VisibleEventKind.Pon:
                    case VisibleEventKind.OpenKan:
                    case VisibleEventKind.ClosedKan:
                    case VisibleEventKind.AddedKan:
                        response = null;
                        foreach (var tile in e.Tiles) known.Add(tile);
                        if (e.Kind == VisibleEventKind.Pon || e.Kind == VisibleEventKind.OpenKan)
                        {
                            int skipped = (ModelTileMapping.RelativeSeat(o.Seat, e.SourceSeat!.Value) + 1) % 4;
                            while (skipped != seat)
                            {
                                rivers[skipped].Positions.Add(null);
                                skipped = (skipped + 1) % 4;
                            }
                        }
                        RecordMeld(r, e, seat == 0 ? melds : null);
                        break;
                    case VisibleEventKind.Start:
                    case VisibleEventKind.PrivateHandDelta:
                        // Counts are taken from the confirmed post-change hand.
                        break;
                    default:
                        throw new ArgumentException("Unknown visible history event.");
                }
            }
            if (draws > 70 || indicators != o.VisibleDoraIndicators.Count)
                throw new ArgumentException("Invalid public draw or indicator count.");
            int turns = 0;
            foreach (var river in rivers) turns = Math.Max(turns, river.Positions.Count);
            int Value(TileId t) => bonus[ModelTileMapping.FromTile(t)] + (t.IsRedFive ? 1 : 0);
            int unseen = 3 + indicators * 4;
            var visible = new int[34];
            foreach (TileId t in known)
            {
                unseen -= Value(t);
                visible[ModelTileMapping.FromTile(t)]++;
            }
            for (int s = 0; s < 4; s++)
            {
                WriteRiver(writer, s, rivers[s], turns);
                int owned = 0;
                if (s == 0) foreach (TileId t in o.MyHandTileIds) owned += Value(t);
                foreach (var group in o.VisibleMelds)
                    if (ModelTileMapping.RelativeSeat(o.Seat, group.Seat) == s)
                        foreach (TileId t in group.Tiles) owned += Value(t);
                writer.Broadcast(718 + s, Math.Min(owned / 12f, 1));
            }
            writer.Broadcast(717, Math.Min((70 - draws) / 69f, 1));
            writer.Broadcast(722, unseen / 23f);
            for (int t = 0; t < 34; t++)
            {
                if (visible[t] != frame.VisibleCounts[t]) throw new ArgumentException("Incomplete public tile history.");
                writer.Set(835, t, visible[t] / 4f);
            }
            var shape = new HandAnalyzer.ModelShape(frame, writer.Stop);
            WriteDecision(frame, stage, writer, rivers[0], melds, response, shape);
            WriteForecast(frame, shape, writer, draws);
        }

        private static void RecordMeld(SeatRiver r, VisibleEvent e, List<Meld>? mine)
        {
            int type = ModelTileMapping.FromTile(e.Tiles[0]);
            if (e.Kind == VisibleEventKind.Chi || e.Kind == VisibleEventKind.Pon) r.Pending.Call = e;
            else r.Pending.Kans.Add(type);
            if (e.Kind == VisibleEventKind.AddedKan)
            {
                var pon = r.Open.Find(g => g.Count == 3 && g[0].SameType(g[1]) && g[0].SameType(e.Tiles[0]));
                if (pon == null) throw new ArgumentException("Added kan without an earlier pon.");
                pon.Add(e.Tiles[0]);
                if (mine != null)
                {
                    int i = mine.FindIndex(m => m.Type == MeldType.Pon && m.CalledTile.SameType(e.Tiles[0]));
                    mine[i] = new Meld(MeldType.AddedKan, pon, mine[i].FromPlayer, mine[i].CalledTile);
                }
                return;
            }
            if (e.Kind == VisibleEventKind.ClosedKan) r.Closed.Add(type);
            else r.Open.Add(new List<TileId>(e.Tiles));
            if (r.Open.Count + r.Closed.Count > 4) throw new ArgumentException("Too many melds.");
            MeldType kind = e.Kind switch
            {
                VisibleEventKind.Chi => MeldType.Chi,
                VisibleEventKind.Pon => MeldType.Pon,
                VisibleEventKind.OpenKan => MeldType.OpenKan,
                _ => MeldType.ClosedKan
            };
            mine?.Add(new Meld(kind, e.Tiles, e.SourceSeat ?? e.Seat, e.Tiles[0]));
        }

        private static void WriteDecision(SeatFrame frame, EncoderStage stage, FeatureWriter w,
            SeatRiver self, List<Meld> melds, RiverEntry? response, HandAnalyzer.ModelShape shape)
        {
            var o = frame.Observation;
            if (melds.Count != o.MyMelds.Count) throw new ArgumentException("Meld history mismatch.");
            if (self.Accepted) w.Broadcast(869, 1);
            if (stage == EncoderStage.Kan) w.Broadcast(870, 1);
            if ((self.Declared || stage == EncoderStage.Riichi) &&
                (!w.NativeWindow || o.MyHandTileIds.Count + 3 * melds.Count == 14)) w.Broadcast(878, 1);

            bool canRespond = false;
            if (!w.NativeWindow) foreach (var action in o.LegalActions)
            {
                if (stage == EncoderStage.Riichi)
                {
                    if (action.Kind == LegalActionKind.Riichi) w.Set(874, ModelTileMapping.FromTile(action.Tile!.Value), 1);
                    continue;
                }
                switch (action.Kind)
                {
                    case LegalActionKind.Discard:
                        w.Set(874, ModelTileMapping.FromTile(action.Tile!.Value), 1);
                        break;
                    case LegalActionKind.Riichi:
                        w.Broadcast(879, 1);
                        break;
                    case LegalActionKind.Chi:
                        w.Broadcast(880 + NormalSlot(o, action) - 38, 1);
                        canRespond = true;
                        break;
                    case LegalActionKind.Pon:
                        w.Broadcast(883, 1);
                        canRespond = true;
                        break;
                    case LegalActionKind.Kan:
                        if (o.BasicContext == null || !o.BasicContext.TryGetFacts(action, out var facts))
                            throw new ArgumentException("Missing kan kind.");
                        if (facts.KanKind == BasicKanKind.Open)
                        {
                            w.Broadcast(884, 1);
                            canRespond = true;
                        }
                        else w.Set(facts.KanKind == BasicKanKind.Closed ? 885 : 886, ModelTileMapping.FromTile(action.Tile!.Value), 1);
                        break;
                    case LegalActionKind.Ron:
                    case LegalActionKind.Tsumo:
                        w.Broadcast(887, 1);
                        canRespond |= action.Kind == LegalActionKind.Ron;
                        break;
                    case LegalActionKind.Other:
                        if (o.BasicContext != null && o.BasicContext.TryGetFacts(action, out var extra) && extra.IsAbortiveDraw)
                            w.Broadcast(888, 1);
                        break;
                }
            }
            if (canRespond) WriteTileFlags(w, 871, response);
            // A feature describes the model's possibility, independently of
            // whether the host offered this action. Never append host candidates.
            if (stage != EncoderStage.Riichi && !self.Declared && o.MyDrawnTileId.HasValue &&
                o.RemainingWallCount > 0)
            {
                int kans = 0;
                foreach (var group in o.VisibleMelds) if (group.Tiles.Count == 4) kans++;
                if (kans < 4)
                {
                    var copies = new int[34];
                    foreach (var tile in o.MyHandTileIds)
                    {
                        int type = ModelTileMapping.FromTile(tile);
                        if (++copies[type] == 4) w.Set(885, type, 1);
                    }
                    foreach (Meld m in melds)
                        if (m.Type == MeldType.Pon && copies[ModelTileMapping.FromTile(m.CalledTile)] == 1)
                            w.Set(886, ModelTileMapping.FromTile(m.CalledTile), 1);
                }
            }
            int drawn = o.MyDrawnTileId.HasValue ? ModelTileMapping.FromTile(o.MyDrawnTileId.Value) : -1;
            int before = shape.AfterCut(drawn);
            if (w.NativeWindow && drawn < 0 && before == -1) before = 0;
            if (before < 0 || before > 6) throw new ArgumentException("Invalid pre-draw distance.");
            w.Broadcast(862 + before, 1);
            bool callAvailable = false, oldFuriten = false;
            ulong oldWaits = 0;
            bool postCall = w.NativeWindow && TryNativePostCallWaits(frame, w.Stop, out callAvailable, out oldWaits, out oldFuriten);
            if (postCall)
            {
                if (!callAvailable) { w.Unavailable(860); w.Unavailable(861); }
                else
                {
                    for (int t = 0; t < 34; t++) if ((oldWaits & (1UL << t)) != 0) w.Set(860, t, 1);
                    if (oldFuriten) w.Broadcast(861, 1);
                }
            }
            if (before == 0 && !postCall)
            {
                ulong waits = shape.Waits(drawn);
                for (int t = 0; t < 34; t++) if ((waits & (1UL << t)) != 0) w.Set(860, t, 1);
                if (w.NativeWindow)
                {
                    if (ComputeNativeFuriten(frame, w.Stop)) w.Broadcast(861, 1);
                }
                else foreach (var cut in self.Positions)
                    if (cut != null && (waits & (1UL << ModelTileMapping.FromTile(cut.Tile))) != 0)
                        w.Broadcast(861, 1);
            }
            if (o.MyHandTileIds.Count + 3 * melds.Count != 14) return;
            // The reference retains declaration-time cut vectors after acceptance.
            // The native window replays the declaration hand when available.
            if (self.Accepted)
            {
                if (w.NativeWindow && TryReconstructRiichiDiscardRows(frame, out ulong keep, out ulong improve, w.Stop))
                {
                    for (int t = 0; t < 34; t++)
                    {
                        if ((keep & (1UL << t)) != 0) w.Set(875, t, 1);
                        if ((improve & (1UL << t)) != 0) w.Set(876, t, 1);
                    }
                }
                else { w.Unavailable(875); w.Unavailable(876); }
            }
            var visited = new bool[34];
            bool complete = shape.AfterCut(-1) == -1;
            if (w.NativeWindow) WriteNativeTenpaiCuts(frame, w, shape, melds, self, complete, drawn);
            foreach (var tile in o.MyHandTileIds)
            {
                int t = ModelTileMapping.FromTile(tile);
                if (visited[t]) continue;
                visited[t] = true;
                int after = shape.AfterCut(t);
                if (!self.Accepted && after == before) w.Set(875, t, 1);
                if (!self.Accepted && after < before) w.Set(876, t, 1);
                if (!w.NativeWindow && after == 0 && !complete && (!self.Accepted || drawn == t) && HasRonYaku(o, melds, tile, shape.Waits(t))) w.Set(877, t, 1);
            }
        }

        private static bool HasRonYaku(AiObservation o, List<Meld> melds, TileId cut, ulong waits)
        {
            var hand = new List<TileId>(o.MyHandTileIds);
            hand.Remove(cut);
            int seatWind = 1 + ModelTileMapping.RelativeSeat(o.DealerSeat, o.Seat);
            var occupied = new HashSet<TileId>(hand);
            foreach (var meld in melds) occupied.UnionWith(meld.Tiles);
            for (int t = 0; t < 34; t++)
            {
                if ((waits & (1UL << t)) == 0) continue;
                for (int copy = 0; copy < 4; copy++)
                {
                    TileId win = ModelTileMapping.ToTile(t, copy);
                    if (occupied.Contains(win)) continue;
                    var candidate = new PlayerHand(hand, melds, win);
                    var context = new WinContext(win, false, candidate.IsClosed, seatWind, o.RoundWind);
                    var result = YakuEvaluator.Evaluate(candidate, context);
                    if (result.IsYakuman || result.TotalHan > 0) return true;
                    break;
                }
            }
            return false;
        }

        static partial void DescribeHistory(LayoutBuilder layout)
        {
            void Rows(int row, int count, string id, string axes, string source, string transform,
                string bounds = "0 or 1", string evidence = "RIVER / CALL / REACH")
                => layout.Define(row, count, id, axes, source, transform, bounds, "all", evidence);
            for (int seat = 0; seat < 4; seat++)
            {
                int start = seat == 0 ? 35 : 132 + 195 * (seat - 1);
                int width = seat == 0 ? 4 : 8;
                string prefix = "river." + seat + ".";
                for (int i = 0; i < 24; i++)
                {
                    int row = start + i * width;
                    string turn = i < 6 ? "first." + i : "reverse." + (i - 6);
                    string id = prefix + turn + ".";
                    if (seat != 0)
                    {
                        Rows(row, 2, id + "consumed", "ascending model type", "chi/pon", "one hot per consumed tile");
                        row += 2;
                    }
                    Rows(row, 1, id + "kan", "type", "kan before discard", "multi hot");
                    Rows(row + 1, 1, id + "tile", "type", "discard", "one hot");
                    Rows(row + 2, 2, id + "bonus", "red/dora broadcast", "discard at event time", "boolean");
                    if (seat != 0) Rows(row + 4, 2, id + "flags", "hand cut/declaration broadcast", "discard", "boolean");
                }
                Rows(start + width * 24, seat == 0 ? 1 : 3, prefix + "recency", "all/hand/declaration by type",
                    "latest matching discard", "exp(-0.2 * aligned turn age)", "[0,1]");
                Rows(723 + 7 * seat, 4, prefix + "count", "layers by type", "all discards", "cumulative count");
                Rows(727 + 7 * seat, 3, prefix + "red", "suit broadcast", "all discards", "red five seen");
                for (int i = 0; i < 4; i++)
                {
                    int row = 751 + seat * 20 + 5 * i;
                    string name = "meld." + seat + "." + i;
                    Rows(row, 4, name + ".count", "layers by type", "open groups in call order", "cumulative count");
                    Rows(row + 4, 1, name + ".red", "broadcast", "open group", "red five present");
                }
                Rows(831 + seat, 1, "closedKan." + seat, "type", "closed kans", "multi hot");
            }
            Rows(717, 1, "wall", "broadcast", "draw events", "min(1,(70-draws)/69)", "[0,1]");
            Rows(718, 4, "dora.owned", "relative seat broadcast", "visible held tiles", "min(1,bonus/12)", "[0,1]");
            Rows(722, 1, "dora.unseen", "broadcast", "unique visible tiles", "(3+4*indicatorCount-seenBonus)/23", "[0,1]");
            Rows(835, 1, "visible", "type", "unique visible tiles", "count/4", "[0,1]");
            Rows(836, 9, "lastHandCut", "relative opponents x type/red/dora", "discard history", "one hot + two broadcast flags");
            Rows(845, 9, "declarationCut", "relative opponents x type/red/dora", "riichi discard", "one hot + two broadcast flags");
            Rows(854, 6, "opponentRiichi", "declared/accepted x relative opponents", "riichi events", "broadcast");
            Rows(860, 1, "waits", "type", "pre-draw hand", "structural completion", evidence: "READY");
            Rows(861, 1, "furiten", "broadcast", "waits and visible event sequence", "legacy: own river; native: same-cycle and accepted-riichi history", evidence: "READY");
            Rows(862, 7, "shanten", "distance broadcast", "pre-draw hand", "one hot, distinct pairs", evidence: "READY");
            Rows(869, 1, "ownAccepted", "broadcast", "riichi acceptance", "boolean");
            Rows(870, 1, "kanStage", "broadcast", "stage", "kan child only", evidence: "KAN");
            Rows(871, 3, "response", "type/red/dora", "current target", "one hot + two broadcast flags");
            Rows(874, 1, "discards", "type", "stage candidates or native discard mask", "multi hot", evidence: "READY");
            Rows(875, 2, "distanceChange", "equal/improved by type", "all cuts and declaration-time hand", "compare to pre-draw distance; native reconstructs accepted-riichi vectors when evidenced", evidence: "READY");
            Rows(877, 1, "damaten", "type", "nonwinning hand", "native window checks furiten, visible copies, accepted riichi and ron yaku", evidence: "READY");
            Rows(878, 2, "ownRiichi", "declared/available broadcast", "stage and candidates", "boolean");
            Rows(880, 5, "calls", "chi low/mid/high, pon, open kan", "host candidates or native calls", "broadcast", evidence: "CALL");
            Rows(885, 2, "kanTypes", "closed/added by type", "typed candidates", "multi hot", evidence: "KAN");
            Rows(887, 2, "terminal", "win/nine terminals broadcast", "typed candidates or native terminal actions", "raw bit 44 is excluded by host intersection", evidence: "READY / KAN");
            DescribeForecast(layout);
        }
    }

    public static partial class HandAnalyzer
    {
        // One cache for the whole diagnostic window, with a constant set of fixed groups.
        internal sealed class ModelShape
        {
            private readonly SeatTileCounts inventory;
            private readonly int melds;
            private readonly System.Threading.CancellationToken stop;
            private readonly Dictionary<ulong, Distance[,]> cache = new Dictionary<ulong, Distance[,]>();
            internal ModelShape(SeatFrame frame, System.Threading.CancellationToken token)
            {
                inventory = new SeatTileCounts(frame);
                melds = frame.Observation.MyMelds.Count;
                stop = token;
            }
            private int DistanceToWin()
            {
                var s = Calculate(inventory.Closed, melds, inventory.Fixed, stop, cache).Shanten;
                return Math.Min(s.Standard, Math.Min(s.DistinctSevenPairs ?? 99, s.ThirteenOrphans ?? 99));
            }
            internal int AfterCut(int cut)
            {
                if (cut >= 0) inventory.Closed[cut]--;
                int distance = DistanceToWin();
                if (cut >= 0) inventory.Closed[cut]++;
                return distance;
            }
            internal ulong Waits(int cut) => Improving(cut, 0);
            internal ulong Improving(int cut, int distance)
            {
                if (cut >= 0) inventory.Closed[cut]--;
                ulong result = 0;
                for (int t = 0; t < 34; t++)
                {
                    if (inventory.Closed[t] + inventory.Fixed[t] == 4) continue;
                    inventory.Closed[t]++;
                    if (DistanceToWin() < distance) result |= 1UL << t;
                    inventory.Closed[t]--;
                }
                if (cut >= 0) inventory.Closed[cut]++;
                return result;
            }
        }
    }
}
