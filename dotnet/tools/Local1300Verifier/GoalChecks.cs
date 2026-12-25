using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Mahjong.Ai;
using Mahjong.Ai.Tests;
using Mahjong.Domain;

internal static class GoalChecks
{
    private const double Budget = 0.05;
    private sealed class Results
    {
        public int Changes, Infeasible, BudgetExceeded, ShantenProtected, NoImprovement;
        public double TotalLoss, MaxLoss;
    }

    internal static void Run(IModelRunner runner, CancellationToken token)
    {
        var totals = Enum.GetValues<AiShuffleTarget>().ToDictionary(t => t, _ => new Results());
        for (int start = 150000; start < 150096; start += 48)
        {
            using var batch = CancellationTokenSource.CreateLinkedTokenSource(token);
            batch.CancelAfter(TimeSpan.FromSeconds(30));
            for (int id = start; id < start + 48; id++)
            {
                var frame = P3SyntheticRound.Create(id);
                var baseline = Local1300V4Encoder.DiagnoseBaseline(frame, runner, batch.Token);
                var primary = baseline.Primary!;
                var scores = primary.Scores.ToArray();
                var mask = primary.Mask.ToArray();
                var cuts = HandAnalyzer.Analyze(frame, batch.Token).DiscardCandidates.ToDictionary(c => c.CandidateIndex);
                var before = GoalAnalyzer.AnalyzeDiscard(frame, baseline.CandidateIndex, batch.Token);
                foreach (var pair in totals)
                {
                    var target = pair.Key;
                    var zero = GoalStrategy.Evaluate(new GoalStrategyContext(frame, target), baseline, _ => 0, batch.Token);
                    if (!ReferenceEquals(zero.Action, baseline.Action) || zero.LossQ != 0)
                        throw new InvalidDataException($"Disabled policy changed {id} for {target}.");
                    var result = GoalStrategy.Evaluate(new GoalStrategyContext(frame, target, Budget), baseline, _ => 0, batch.Token);
                    if (!scores.SequenceEqual(primary.Scores) || !mask.SequenceEqual(primary.Mask))
                        throw new InvalidDataException($"Model diagnostics changed for {id}.");
                    switch (result.Reason)
                    {
                        case GoalDecisionReason.Infeasible: pair.Value.Infeasible++; break;
                        case GoalDecisionReason.BudgetExceeded: pair.Value.BudgetExceeded++; break;
                        case GoalDecisionReason.ShantenProtected: pair.Value.ShantenProtected++; break;
                        case GoalDecisionReason.NoImprovement: pair.Value.NoImprovement++; break;
                        case GoalDecisionReason.Reranked: break;
                        default: throw new InvalidDataException($"Unexpected reason {result.Reason} for {id}.");
                    }
                    if (result.CandidateIndex == baseline.CandidateIndex) continue;

                    var after = Distance(GoalAnalyzer.AnalyzeDiscard(frame, result.CandidateIndex, batch.Token), target);
                    int slot = ModelTileMapping.DiscardSlot(result.Action.Tile!.Value);
                    double loss = (double)scores[primary.BestSlot] - scores[slot];
                    if (!mask[slot] || loss < 0 || loss >= Budget || loss != result.LossQ ||
                        result.Reason != GoalDecisionReason.Reranked || !after.IsFeasible ||
                        after.Gap >= Distance(before, target).Gap ||
                        cuts[result.CandidateIndex].Shanten.Standard > cuts[baseline.CandidateIndex].Shanten.Standard ||
                        !ReferenceEquals(cuts[result.CandidateIndex].Action, result.Action))
                        throw new InvalidDataException($"Invalid replacement in {id} for {target}.");
                    pair.Value.Changes++;
                    pair.Value.MaxLoss = Math.Max(pair.Value.MaxLoss, loss);
                    pair.Value.TotalLoss += loss;
                }
            }
            Console.WriteLine($"Validated windows {start}..{start+47}");
        }

        foreach (var pair in totals)
        {
            var t = pair.Value;
            if (t.Changes + t.Infeasible + t.BudgetExceeded + t.ShantenProtected + t.NoImprovement != 96)
                throw new InvalidDataException($"Missing goal cases for {pair.Key}.");
            Console.WriteLine($"{pair.Key} windows=96 changes={t.Changes} infeasible={t.Infeasible} " +
                $"budget={t.BudgetExceeded} shanten={t.ShantenProtected} noGain={t.NoImprovement} " +
                $"meanLossChanged={t.TotalLoss / Math.Max(t.Changes, 1):F7} maxLoss={t.MaxLoss:F7}");
        }
        foreach (bool pon in new[] { false, true })
        {
            var frame = P5GoalCases.Response(pon);
            var baseline = Local1300V4Encoder.DiagnoseBaseline(frame, runner, token);
            var goal = pon ? AiShuffleTarget.Daisangen : AiShuffleTarget.ChinitsuMan;
            var context = new GoalStrategyContext(frame, goal, 0, Budget, P5GoalCases.AllowedCuts(frame));
            var missing = GoalStrategy.Evaluate(new GoalStrategyContext(frame, goal, 0, Budget), baseline, _ => 0, token);
            var result = GoalStrategy.Evaluate(context, baseline, _ => 0, token);
            if (missing.Reason != GoalDecisionReason.MissingAnalysis || !ReferenceEquals(missing.Action, baseline.Action) ||
                result.Reason is not (GoalDecisionReason.Reranked or GoalDecisionReason.NoImprovement or
                    GoalDecisionReason.BudgetExceeded or GoalDecisionReason.ShantenProtected) ||
                result.LossQ < 0 || result.LossQ >= Budget)
                throw new InvalidDataException($"Response guard failed for {goal}.");
            Console.WriteLine($"response={goal} baseline={baseline.Action.Kind} chosen={result.Action.Kind} reason={result.Reason}");
        }
    }

    private static GoalDistance Distance(GoalAnalysis goals, AiShuffleTarget target) => target switch
    {
        AiShuffleTarget.ChinitsuMan => goals.ManFlush,
        AiShuffleTarget.ChinitsuPin => goals.PinFlush,
        AiShuffleTarget.ChinitsuSou => goals.SouFlush,
        AiShuffleTarget.Daisangen => goals.BigThreeDragons,
        AiShuffleTarget.Daisuushii => goals.BigFourWinds,
        AiShuffleTarget.Kokushi => goals.ThirteenOrphans,
        _ => throw new ArgumentOutOfRangeException(nameof(target))
    };
}
