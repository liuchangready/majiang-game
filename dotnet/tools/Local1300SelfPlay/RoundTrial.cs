using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.Domain.Rules;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;
using K = Mahjong.Domain.LegalActionKind;
using C = Mahjong.LocalHost.LocalCandidateProvider;
using A = Mahjong.TableRuntime.TableSettlementAction;

internal sealed class Leg(double budget, GoalPolicy policy)
{
    internal GoalPolicy Policy { get; } = policy;
    public string Strategy => Policy.ToString();
    public int Infeasible { get; set; }
    public int TooFar { get; set; }
    public int Late { get; set; }
    public int ShantenProtected { get; set; }
    public int BudgetExceeded { get; set; }
    public double Budget { get; } = budget;
    public int Calls { get; set; }
    public int Scored { get; set; }
    public int AuthorityRon { get; set; }
    public int FuritenRemoved { get; set; }
    public int DiscardChanges { get; set; }
    public int ResponseChanges { get; set; }
    public double Loss { get; set; }
    public int[] Points { get; set; } = [];
    public string Ending { get; set; } = "";
    public int Winner { get; set; } = -1;
    public int Loser { get; set; } = -1;
    public string[] Yaku { get; set; } = [];
    public bool TargetWin { get; set; }
}

internal sealed class RoundTrial(IModelRunner runner, AiShuffleTarget?[] targets, CancellationToken token)
{
    private sealed class History
    {
        internal bool[] Temporary = new bool[4], Permanent = new bool[4];
        internal string[][] Wins = new string[4][];
        internal History Copy() => new()
        {
            Temporary = (bool[])Temporary.Clone(), Permanent = (bool[])Permanent.Clone(),
            Wins = (string[][])Wins.Clone()
        };
    }

    internal void Run(RoundStateMachine start, Leg[] legs) => Play(start, new History(), legs);

    private static RoundCommand Settle(RoundStateMachine r, History h, A action, int seat)
    {
        var host = new LocalSettlementFactsPort
        {
            RoundProvider = () => r, TemporaryFuritenProvider = x => h.Temporary[x],
            RiichiFuritenProvider = x => h.Permanent[x]
        };
        var intent = new TableSettlementIntent(r.RoundId, action, seat);
        var source = new TableSettlementSourceRef(r.RoundId, r.Version, r.SourceFingerprint);
        var facts = TableSettlementFactBuilder.Build(r, intent, host.Resolve(source, intent),
            r.RoundId + "-result", 1760000000000, r.Version);
        var calc = action switch
        {
            A.Tsumo => RoundSettlementCalculator.CalculateTsumo(r, facts),
            A.Ron => RoundSettlementCalculator.CalculateRon(r, seat, facts),
            _ => RoundSettlementCalculator.CalculateExhaustiveDraw(r, facts)
        };
        if (calc.Breakdown != null) h.Wins[seat] = calc.Breakdown.Yaku.Select(y => y.Code).ToArray();
        return calc.Command;
    }

    private static RoundStateMachine Apply(RoundStateMachine r, History h, RoundCommand command)
    {
        var step = r.Execute(command);
        if (!step.IsAccepted) throw new InvalidDataException($"Rejected at step {r.Version}: {step.Error}");
        foreach (var e in step.Events)
            if (e.Type is RoundEventType.TileDrawn or RoundEventType.RinshanDrawn) h.Temporary[e.Seat] = false;
        var next = step.State!;
        if (!TilePositionMap.Validate(next.Tiles).IsValid) throw new InvalidDataException("Invalid tile inventory.");
        return next;
    }

    private static RoundCommand Command(RoundStateMachine r, History h, LegalActionOption a, int s, RoundCommand? ron)
    {
        var t = a.Tiles;
        var tile = a.Tile.GetValueOrDefault();
        var id = r.RoundId;
        if (ron != null && a.Kind != K.Ron)
        {
            h.Temporary[s] = true;
            if (r.IsRiichi(s)) h.Permanent[s] = true;
        }
        IReadOnlyList<int> Eligible() => C.DeriveEligibleSeatsForDiscard(r, s, tile, h.Temporary, h.Permanent);
        return a.Kind switch
        {
            K.Discard => RoundCommand.Discard(id, s, tile, Eligible()),
            K.Riichi => RoundCommand.Riichi(id, s, tile, Eligible()),
            K.Pass => RoundCommand.Pass(id, s),
            K.Chi => RoundCommand.Chi(id, s, t[0], t[1], t[2]),
            K.Pon => RoundCommand.Pon(id, s, t[0], t[1], t[2]),
            K.Kan when r.Window != null => RoundCommand.OpenKan(id, s, t[0], t[1], t[2], t[3]),
            K.Kan when SeatProjection.KanKind(a) == BasicKanKind.Added => RoundCommand.AddedKan(id, s, tile,
                C.DeriveEligibleSeatsForAddedKan(r, s, tile, h.Temporary, h.Permanent)),
            K.Kan => RoundCommand.ClosedKan(id, s, t[0], t[1], t[2], t[3]),
            K.Tsumo => Settle(r, h, A.Tsumo, s),
            K.Ron => ron ?? throw new InvalidDataException("Unvalidated ron."),
            _ => throw new InvalidDataException("Unsupported candidate.")
        };
    }

    private Dictionary<int, List<Leg>> Choose(RoundStateMachine r, int s,
        IReadOnlyList<LegalActionOption> options, Leg[] legs, bool validRon)
    {
        if (options.Count == 1) return new() { [0] = new(legs) };
        var frame = SeatProjection.Capture(r, s, options);
        BaselineDiagnostic b;
        try { b = Local1300V4Encoder.DiagnoseBaseline(frame, runner, token); }
        catch (NoCommonActionException) when (validRon)
        {
            // Same exception as Balance25 calibration. Only an already
            // validated claim may be selected outside the model intersection.
            foreach (var leg in legs) leg.AuthorityRon++;
            return new() { [Enumerable.Range(0, options.Count).Single(i => options[i].Kind == K.Ron)] = new(legs) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            string tail = string.Join(",", frame.History.Events.TakeLast(7).Select(e => e.Kind));
            throw new InvalidDataException($"Window {r.RoundId} step={r.Version} phase={r.Phase} tail={tail}", ex);
        }
        var result = new Dictionary<int, List<Leg>>();
        var target = targets[s];
        var cuts = target.HasValue && r.Window != null ? SeatProjection.FollowUps(frame.Observation) : null;
        foreach (var leg in legs)
        {
            leg.Calls += b.ModelCalls;
            int index = b.CandidateIndex;
            if (target.HasValue)
            {
                leg.Scored++;
                var context = new GoalStrategyContext(frame, target, leg.Budget, leg.Budget, cuts, leg.Policy);
                // The isolated round advances synchronously, with no wall-clock deadlines.
                var choice = GoalStrategy.Evaluate(context, b, _ => 0, token);
                switch (choice.Reason)
                {
                    case GoalDecisionReason.Infeasible: leg.Infeasible++; break;
                    case GoalDecisionReason.TargetTooFar: leg.TooFar++; break;
                    case GoalDecisionReason.LateOrThreatened: leg.Late++; break;
                    case GoalDecisionReason.ShantenProtected: leg.ShantenProtected++; break;
                    case GoalDecisionReason.BudgetExceeded: leg.BudgetExceeded++; break;
                    case GoalDecisionReason.MissingAnalysis: throw new InvalidDataException("Missing authorized follow-up facts.");
                }
                index = choice.CandidateIndex;
                if (!ReferenceEquals(choice.Action, options[index])) throw new InvalidDataException("Candidate mismatch.");
                if (index != b.CandidateIndex)
                {
                    if (choice.LossQ < 0 || choice.LossQ >= leg.Budget || choice.Reason != GoalDecisionReason.Reranked)
                        throw new InvalidDataException("Budget violation.");
                    if (choice.Action.Kind == K.Discard) leg.DiscardChanges++;
                    else leg.ResponseChanges++;
                    leg.Loss += choice.LossQ;
                }
            }
            if (!result.TryGetValue(index, out var group)) result.Add(index, group = []);
            group.Add(leg);
        }
        return result;
    }

    // Identical prefixes share their immutable state and model inference.
    // Once actions differ, each branch owns independent furiten and win facts.
    private void Play(RoundStateMachine r, History h, Leg[] legs)
    {
        while (!r.IsFinished)
        {
            token.ThrowIfCancellationRequested();
            if (r.Version > 500) throw new InvalidDataException("Round transition bound exceeded.");
            var w = r.Window;
            int s = w == null ? r.CurrentSeat : w.EligibleSeats.First(x => !w.HasResponded(x));
            if (r.Phase is RoundPhase.Draw or RoundPhase.KanDraw)
            {
                r = Apply(r, h, r.Tiles.WallRemaining == 0 ? Settle(r, h, A.ExhaustiveDraw, s) : RoundCommand.Draw(r.RoundId, s));
                continue;
            }
            var options = w == null ? C.DeriveTurnCandidates(r, s, h.Temporary, h.Permanent)
                : C.DeriveResponseCandidates(r, s, w, h.Temporary, h.Permanent);
            RoundCommand? ron = null;
            if (options.Any(a => a.Kind == K.Ron))
            {
                try { ron = Settle(r, h, A.Ron, s); }
                catch (RoundSettlementRejectedException ex) when (ex.Code == RoundSettlementRejectionCode.FuritenRon)
                {
                    options = options.Where(a => a.Kind != K.Ron).ToArray();
                    foreach (var leg in legs) leg.FuritenRemoved++;
                }
            }
            if (options.Count == 0) throw new InvalidDataException("No candidate.");
            var branches = Choose(r, s, options, legs, ron != null);
            if (branches.Count == 1)
            {
                r = Apply(r, h, Command(r, h, options[branches.Keys.First()], s, ron));
                continue;
            }
            foreach (var pair in branches)
            {
                var copy = h.Copy();
                var child = Apply(r, copy, Command(r, copy, options[pair.Key], s, ron));
                Play(child, copy, pair.Value.ToArray());
            }
            return;
        }
        var final = r.Result ?? throw new InvalidDataException("Missing terminal outcome.");
        if (final.TotalDeltas.Sum() + final.RemainingRiichiSticks * 1000L != 0)
            throw new InvalidDataException("Score conservation.");
        var outcome = final.Outcome;
        bool draw = outcome.Kind == RoundOutcomeKind.ExhaustiveDraw;
        int winner = draw ? -1 : outcome.WinnerSeat;
        string[] yaku = draw ? [] : h.Wins[winner] ?? throw new InvalidDataException("No scoring evidence.");
        foreach (var leg in legs)
        {
            leg.Ending = outcome.Kind.ToString();
            leg.Winner = winner;
            leg.Loser = outcome.Kind == RoundOutcomeKind.Ron ? outcome.LoserSeat : -1;
            leg.Yaku = yaku;
            leg.Points = final.TotalDeltas.Select(x => checked((int)x)).ToArray();
            if (!draw && targets[winner].HasValue)
                leg.TargetWin = Matches(targets[winner]!.Value, yaku, r.Tiles.TilesInZone(TileZone.Hand, winner).First().Suit);
        }
    }

    internal static bool Matches(AiShuffleTarget goal, string[] codes, TileSuit suit) => goal switch
    {
        AiShuffleTarget.ChinitsuMan => codes.Contains("CHINITSU") && suit == TileSuit.Man,
        AiShuffleTarget.ChinitsuPin => codes.Contains("CHINITSU") && suit == TileSuit.Pin,
        AiShuffleTarget.ChinitsuSou => codes.Contains("CHINITSU") && suit == TileSuit.Sou,
        AiShuffleTarget.Daisangen => codes.Contains("DAISANGEN"),
        AiShuffleTarget.Daisuushii => codes.Contains("DAISUUSHII"),
        AiShuffleTarget.Kokushi => codes.Contains("KOKUSHI"),
        _ => throw new ArgumentOutOfRangeException(nameof(goal))
    };
}
