using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.TableRuntime;
using K = Mahjong.Domain.LegalActionKind;

internal static class SeatProjection
{
    internal static BasicKanKind KanKind(LegalActionOption a) =>
        a.OptionId?.StartsWith("closed-kan-", StringComparison.Ordinal) == true ? BasicKanKind.Closed :
        a.OptionId?.StartsWith("added-kan-", StringComparison.Ordinal) == true ? BasicKanKind.Added : BasicKanKind.Open;

    internal static SeatFrame Capture(RoundStateMachine r, int seat, IReadOnlyList<LegalActionOption> actions)
    {
        var melds = r.Melds.Select(m => new AiVisibleMeld(m.Seat, m.Tiles)).ToArray();
        var discards = Enumerable.Range(0, 4).SelectMany(s => r.Tiles.TilesInZone(TileZone.Discard, s)
            .Select(t => new AiVisibleDiscard(s, t))).ToArray();
        var facts = actions.Where(a => a.Kind == K.Kan).Select(a => new BasicCandidateFacts(a, KanKind(a))).ToArray();
        TileId? last = r.Events.LastOrDefault(e => e.Type == RoundEventType.TileDiscarded)?.Tile;
        var context = new BasicAiContext(seat, r.IsRiichi(seat), last, facts);
        var o = new AiObservation("offline", new DecisionKey(r.RoundId, seat, $"step{r.Version}"),
            1, r.Version, long.MaxValue, r.Phase, r.DealerSeat, r.RoundWind, r.RoundNumber, r.HonbaSticks,
            r.RiichiSticks, r.Tiles.WallRemaining, r.Tiles.TilesInZone(TileZone.Hand, seat),
            r.Tiles.DrawnTile?.Seat == seat ? r.Tiles.DrawnTile.Value.Tile : null,
            melds.Where(m => m.Seat == seat).ToArray(), melds, discards, r.Tiles.DoraIndicators, r.Scores, actions, context);
        var result = AiVisibleHistoryProjector.Project(r, o);
        return result.Frame ?? throw new InvalidDataException(result.ReasonCode);
    }

    // LocalCandidateProvider permits all remaining hand tiles on the first
    // turn after chi/pon. Intersect with the same model restriction as live cuts.
    internal static Dictionary<LegalActionOption, IReadOnlyList<TileId>> FollowUps(AiObservation o)
    {
        var facts = new Dictionary<LegalActionOption, IReadOnlyList<TileId>>();
        foreach (var a in o.LegalActions)
            if (a.Kind is K.Chi or K.Pon)
                facts.Add(a, o.MyHandTileIds.Where(t =>
                    Local1300V4Encoder.MayDiscardAfterCall(a.Kind == K.Chi, a.Tiles, t)).ToArray());
        return facts;
    }
}
