using System;
using System.Collections.Generic;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public enum GoalPolicy { Uniform, ByTarget }

    /// <summary>Immutable configuration for one ordinary seat window. No spend authority.</summary>
    public sealed class GoalStrategyContext
    {
        public const string Version = "StrategyA.v1";
        private readonly Dictionary<int, IReadOnlyList<TileId>> cuts = new Dictionary<int, IReadOnlyList<TileId>>();

        /// <summary>
        /// For explicitly authorized seat configuration. Each supplied follow-up
        /// list must be the complete permitted set for that exact host candidate,
        /// including any restrictions on exchanging the called tile.
        /// </summary>
        public GoalStrategyContext(SeatFrame frame, AiShuffleTarget? authorizedTarget,
            double discardBudgetQ = 0, double responseBudgetQ = 0,
            IReadOnlyDictionary<LegalActionOption, IReadOnlyList<TileId>>? afterCalls = null,
            GoalPolicy policy = GoalPolicy.Uniform)
        {
            Frame = frame ?? throw new ArgumentNullException(nameof(frame));
            if (authorizedTarget.HasValue && !Enum.IsDefined(typeof(AiShuffleTarget), authorizedTarget.Value))
                throw new ArgumentOutOfRangeException(nameof(authorizedTarget));
            if (!double.IsFinite(discardBudgetQ) || discardBudgetQ < 0)
                throw new ArgumentOutOfRangeException(nameof(discardBudgetQ));
            if (!double.IsFinite(responseBudgetQ) || responseBudgetQ < 0)
                throw new ArgumentOutOfRangeException(nameof(responseBudgetQ));
            if (policy is not (GoalPolicy.Uniform or GoalPolicy.ByTarget))
                throw new ArgumentOutOfRangeException(nameof(policy));
            Policy = policy;
            Target = authorizedTarget;
            DiscardBudgetQ = discardBudgetQ;
            ResponseBudgetQ = responseBudgetQ;
            if (afterCalls == null) return;

            var o = frame.Observation;
            foreach (var pair in afterCalls)
            {
                var action = pair.Key;
                int index = -1;
                for (int i = 0; i < o.LegalActions.Count; i++)
                    if (ReferenceEquals(o.LegalActions[i], action)) { index = i; break; }
                if (index < 0 || action.Kind is not (LegalActionKind.Chi or LegalActionKind.Pon) || pair.Value == null)
                    throw new ArgumentException("Follow-up facts must belong to this call window.", nameof(afterCalls));
                var remaining = new HashSet<TileId>(o.MyHandTileIds);
                remaining.ExceptWith(action.Tiles);
                var copy = new List<TileId>();
                foreach (var tile in pair.Value)
                {
                    if (!remaining.Remove(tile))
                        throw new ArgumentException("Duplicate or unavailable follow-up discard.", nameof(afterCalls));
                    copy.Add(tile);
                }
                cuts.Add(index, copy.AsReadOnly());
            }
        }

        public GoalPolicy Policy { get; }
        public string PolicyVersion => Policy == GoalPolicy.ByTarget ? "StrategyA.v2" : Version;
        public SeatFrame Frame { get; }
        public AiShuffleTarget? Target { get; }
        public double DiscardBudgetQ { get; }
        public double ResponseBudgetQ { get; }
        internal IReadOnlyList<TileId>? CutsFor(int index) => cuts.TryGetValue(index, out var list) ? list : null;

        /// <summary>Only the confirmed target survives projection from the private view.</summary>
        public static GoalStrategyContext FromPreparation(SeatFrame frame, AiCheatView view,
            double discardBudgetQ = 0, double responseBudgetQ = 0,
            IReadOnlyDictionary<LegalActionOption, IReadOnlyList<TileId>>? afterCalls = null,
            GoalPolicy policy = GoalPolicy.Uniform)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (view == null) throw new ArgumentNullException(nameof(view));
            var o = frame.Observation;
            var scope = view.Scope;
            var prep = view.Preparation;
            if ((view.HasPrivateFacts && scope == null) ||
                (scope != null && (scope.Seat != o.Seat || scope.SessionId != o.SessionId ||
                    scope.RoundId != o.DecisionKey.RoundId)) ||
                (prep != null && prep.RoundId != o.DecisionKey.RoundId))
                throw new ArgumentException("Private target scope differs from the seat window.", nameof(view));
            return new GoalStrategyContext(frame, prep?.Confirmed == true ? prep.Selection?.Target : null,
                discardBudgetQ, responseBudgetQ, afterCalls, policy);
        }
    }
}
