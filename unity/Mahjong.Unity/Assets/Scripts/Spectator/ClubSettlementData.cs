#nullable enable
using System;
using System.Collections.Generic;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Prototype;

namespace Mahjong.Unity.Spectator
{
    // A display projection, never an alternative scorer. Unknown hand faces stay face down.
    public sealed class ClubSettlementData
    {
        public readonly RoundSettlementView Round;
        public readonly V3Showdown Showdown = new V3Showdown();
        public readonly int Viewer;
        public readonly int Dealer;
        public readonly V3TableRenderState Board = new V3TableRenderState();
        public readonly List<(string name, uint han)> Lines = new List<(string, uint)>();
        public readonly List<(int face, bool called, bool win, bool gap)> Tiles =
            new List<(int, bool, bool, bool)>();
        public readonly long?[] Scores = new long?[4], Deltas = new long?[4];
        public readonly int[] Ranks;
        public readonly long[] Finals;
        public readonly string? Cap;
        public readonly int Han;
        public readonly string Heading;
        public readonly string Counters;
        public readonly bool Finished;
        public readonly bool Fast;
        public readonly int[] Characters = new int[4];

        public string Wind(int seat) => Dealer < 0 ? "?" : "东南西北"[(seat - Dealer + 4) % 4].ToString();
        private static int Face(uint id) => V3FaceCatalog.TryMapTileIdToFaceIndex(id, out var face) ? face : -1;
        public float Lag => Round.Kind == WinKind.Draw ? 0 : .5f + .7f * Math.Min(1, Math.Max(0, Lines.Count - 1) / 3f);
        public float Duration => Fast ? 1.1f : 3.2f + Lag;
        public float LineStart(int index) => 1.63f + index * Math.Min(.27f, .81f / Math.Max(1, Lines.Count - 1));

        public ClubSettlementData(RoundSettlementView round, int viewer, PublicBoardView? board,
            PlayerPrivateView? own, LocalLiteRoundSettlementSummary? summary, IReadOnlyList<long>? displayed,
            bool finished, int[]? ranks, long[]? finals, bool sorted = true)
        {
            Round = round;
            Viewer = viewer;
            Dealer = board?.DealerSeat ?? -1;
            Finished = finished;
            Fast = !finished && round.DrawReason == "FOUR_WINDS";
            Ranks = ranks ?? Array.Empty<int>();
            Finals = finals ?? Array.Empty<long>();
            Heading = board != null && board.RoundWind is >= 1 and <= 4 && board.RoundNumber < 4
                ? $"{"东南西北"[(int)board.RoundWind - 1]}{"一二三四"[(int)board.RoundNumber]}局" : "本局结算";
            Counters = board == null ? "" : $"{board.Honba} 本场     {board.RiichiSticks} 供托";
            if (summary?.RoundId != round.RoundId) summary = null;
            foreach (var entry in round.NewScores)
                if (entry.Seat is >= 0 and < 4) Scores[entry.Seat] = entry.Score;
            for (int seat = 0; seat < 4; seat++)
            {
                Characters[seat] = ClubMenu.CharacterAt(seat);
                if (summary?.FinalScores.Count == 4) Scores[seat] ??= summary.FinalScores[seat];
                if (summary?.TotalDeltas.Count == 4) Deltas[seat] = summary.TotalDeltas[seat];
                else if (displayed?.Count == 4) Deltas[seat] = Scores[seat] - displayed[seat];
            }
            if (summary?.WinLines != null && round.WinnerSeat >= 0 && summary.WinnerSeat == round.WinnerSeat)
            {
                Cap = summary.CapCode;
                Han = summary.WinHan;
                foreach (var item in summary.WinLines) Lines.Add((YakuTextMapper.GetChineseName(item.Code), (uint)item.Han));
            }
            else
            {
                Han = (int)(round.Breakdown?.Han ?? round.Han);
                foreach (var y in round.Yaku) Lines.Add((y.Label, y.Han));
                if (round.Breakdown is { } detail)
                {
                    if (detail.DoraCount > 0) Lines.Add(("宝牌", detail.DoraCount));
                    if (detail.UraAuthorized && detail.UraCount > 0) Lines.Add(("里宝牌", detail.UraCount));
                }
            }
            if (own?.Seat != viewer) own = null;
            var closed = new List<uint>();
            if (board != null)
            {
                Board.HasBoardData = true;
                Board.IsPrivateAuthorized = own != null;
                Board.ViewerSeat = viewer;
                Board.Remaining = (int)board.WallRemaining;
                Board.DealerSeat = (viewer - Dealer + 4) % 4;
                Board.RoundName = Heading;
                foreach (uint id in board.DoraIndicators) Board.DoraIndicators.Add(Face(id));
                foreach (var p in board.Players)
                {
                    if (p.Seat < 0 || p.Seat > 3) continue;
                    var seat = Board.Public[(viewer - p.Seat + 4) % 4];
                    seat.Count = (int)Math.Min(14u, p.HandCount);
                    foreach (var discard in p.Discards)
                    {
                        seat.River.Add(Face(discard.TileId));
                        if (discard.RiichiDiscard) seat.Marker = seat.River.Count;
                    }
                    bool ownerMelds = p.Seat == viewer && own != null && own.OwnerMelds.Count > 0;
                    foreach (var meld in ownerMelds ? own!.OwnerMelds : p.Melds)
                    {
                        if (meld.TileIds.Count is not (3 or 4)) continue;
                        var faces = new List<int>();
                        foreach (var id in meld.TileIds) faces.Add(Face(id));
                        int called = meld.HasCalledTileId ? faces.Count - 1 : -1;
                        if (called == -1 && faces.Count == 4)
                            faces[0] = faces[3] = -1;
                        if (called >= 0)
                        {
                            int index = meld.TileIds.IndexOf(meld.CalledTileId);
                            called = ((p.Seat - meld.FromSeat + 4) % 4) switch
                            {
                                1 => 0, 2 => 1, _ => faces.Count - 1
                            };
                            if (index >= 0) { faces.RemoveAt(index); faces.Insert(called, Face(meld.CalledTileId)); }
                        }
                        seat.Groups.Add(new V3Group(faces.ToArray(), called));
                    }
                    if (!ownerMelds)
                        foreach (var kan in p.ConcealedMelds) seat.Groups.Add(new V3Group(new[] { -1,-1,-1,-1 }, -1));
                }
                if (own != null)
                {
                    closed.AddRange(own.ClosedTiles);
                    if (sorted) closed.Sort();
                    foreach (var id in closed) Board.Hand.Add(Face(id));
                    if (own.HasDrawnTileId)
                    {
                        Board.Drawn = Face(own.DrawnTileId);
                        closed.Add(own.DrawnTileId);
                    }
                }
            }
            // Only the validated local terminal projection can expose another seat's closed tiles.
            var reveal = summary?.RevealedFaces;
            int winner = round.Kind == WinKind.Draw ? -1 : round.WinnerSeat;
            if (board != null && !Fast && reveal != null && summary!.WinnerSeat == winner &&
                (winner == -1 || (winner >= 0 && winner < 4 && reveal.ContainsKey(winner) && Face(round.WinTileId) >= 0)))
            {
                // A win never authorizes revealing other ready hands, even with stale extra faces.
                for (int i=0;i<4;i++)
                {
                    int seat=(viewer+i)%4;
                    if (round.Kind == WinKind.Draw)
                    {
                        bool ready=false;
                        foreach(int id in round.TenpaiSeats) if(id==seat) ready=true;
                        if(!ready) continue;
                    }
                    else if (seat != winner) continue;
                    if (!reveal.TryGetValue(seat,out var codes)) continue;
                    int s=(viewer-seat+4)%4;
                    var row=Board.Public[s];
                    if (codes.Count!=13-3*row.Groups.Count || codes.Count==0) continue;
                    var faces=new List<int>();
                    foreach(uint code in codes) faces.Add(Face(code));
                    if (faces.Contains(-1)) continue;
                    if (seat==winner)
                    {
                        Showdown.Winner=s;
                        Showdown.WinFace=Face(round.WinTileId);
                        if (round.Kind==WinKind.Ron && round.LoserSeat is >=0 and <4)
                        {
                            Showdown.Source=(viewer-round.LoserSeat+4)%4;
                            foreach(var player in board.Players)
                                if(player.Seat==round.LoserSeat && player.Discards.Count>0 &&
                                   player.Discards[player.Discards.Count-1].TileId==round.WinTileId)
                                    Showdown.SourceSlot=player.Discards.Count-1;
                        }
                        else if (round.Kind==WinKind.ChankanRon && round.LoserSeat is >=0 and <4)
                            Showdown.Source=(viewer-round.LoserSeat+4)%4;
                    }
                    bool drawSlot=seat==winner && round.Kind==WinKind.Tsumo;
                    if(s==0)
                    {
                        if(Board.Hand.Count!=faces.Count)
                        {
                            Board.Hand.Clear();
                            Board.Hand.AddRange(faces);
                        }
                        faces=new List<int>(Board.Hand);
                        Board.Drawn=drawSlot ? Showdown.WinFace : -1;
                    }
                    row.Count=faces.Count+(drawSlot?1:0);
                    row.SplitDraw=drawSlot;
                    Showdown.Add(s,faces.ToArray());
                }
            }
            if (round.WinnerSeat is < 0 or > 3 || round.Kind == WinKind.Draw) return;
            var groups = Board.Public[(viewer - round.WinnerSeat + 4) % 4].Groups;
            int need = Math.Max(0, 13 - groups.Count * 3);
            closed.Remove(round.WinTileId);
            bool show = round.WinnerSeat == viewer && closed.Count == need;
            var publicHand = Showdown.Winner >= 0 ? Showdown.Hands[Showdown.Winner] : null;
            for (int i = 0; i < need; i++) Tiles.Add((publicHand != null ? publicHand[i] : show ? Face(closed[i]) : -1, false, false, false));
            Tiles.Add((Face(round.WinTileId), false, true, true));
            foreach (var group in groups)
                for (int j = 0; j < group.Values.Length; j++)
                    Tiles.Add((group.Values[j], j == group.Called, false, j == 0));
        }
    }
}
