using System;

namespace Mahjong.Domain.Stacking
{
    /// <summary>单人额度和后续摸牌尝试率。起手按目标补齐，不再逐张掷概率。</summary>
    public sealed class ShuffleGoal
    {
        public ShuffleGoal(int targetCount, int opening, int draws, double chance, double preserve = 0)
        {
            if (targetCount < 2 || targetCount > 12)
                throw new ArgumentOutOfRangeException(nameof(targetCount));
            if (opening < 0 || opening > 14)
                throw new ArgumentOutOfRangeException(nameof(opening));
            if (draws < 0 || draws > ShuffleSlots.DefaultPlannedDraws)
                throw new ArgumentOutOfRangeException(nameof(draws));
            if (!(chance >= 0 && chance <= 1))
                throw new ArgumentOutOfRangeException(nameof(chance));
            if (!(preserve >= 0 && preserve <= 1))
                throw new ArgumentOutOfRangeException(nameof(preserve));
            Preserve = preserve;
            TargetCount = targetCount;
            Opening = opening;
            Draws = draws;
            Chance = chance;
        }

        public int TargetCount { get; }
        public int Opening { get; }
        public int Draws { get; }
        public double Chance { get; }
        /// <summary>换出时优先选孤张、保护对子及相邻搭子的概率。</summary>
        public double Preserve { get; }
    }

    /// <summary>按有效席位人数与目标重叠度折算成功交换上限。只使用显式随机轨迹。</summary>
    public sealed class ShuffleBalance
    {
        public static ShuffleBalance Default { get; } = new ShuffleBalance(
            suit: new ShuffleGoal(8, 5, 3, .29, .80),
            dragons: new ShuffleGoal(4, 5, 3, .35, .80),
            winds: new ShuffleGoal(6, 5, 3, .45, .85),
            orphans: new ShuffleGoal(9, 6, 3, .22, .80),
            twoOpening: .95, twoDraws: .90, threeOpening: .85, threeDraws: .75);

        private readonly ShuffleGoal _suit, _dragons, _winds, _orphans;
        private readonly double[] _opening, _draws;

        public ShuffleBalance(ShuffleGoal suit, ShuffleGoal dragons, ShuffleGoal winds, ShuffleGoal orphans,
            double twoOpening = .90, double twoDraws = .70, double threeOpening = .75, double threeDraws = .40)
        {
            _suit = suit ?? throw new ArgumentNullException(nameof(suit));
            _dragons = dragons ?? throw new ArgumentNullException(nameof(dragons));
            _winds = winds ?? throw new ArgumentNullException(nameof(winds));
            _orphans = orphans ?? throw new ArgumentNullException(nameof(orphans));
            if (!(0 <= threeOpening && threeOpening <= twoOpening && twoOpening <= 1))
                throw new ArgumentOutOfRangeException(nameof(threeOpening));
            if (!(0 <= threeDraws && threeDraws <= twoDraws && twoDraws <= 1))
                throw new ArgumentOutOfRangeException(nameof(threeDraws));
            _opening = new[] { 0, 1, twoOpening, threeOpening, 0 };
            _draws = new[] { 0, 1, twoDraws, threeDraws, 0 };
        }

        public ShuffleGoal Goal(ShuffleTarget target)
        {
            ShuffleTargetRules.RequireDefined(target);
            return target switch
            {
                ShuffleTarget.Daisangen => _dragons,
                ShuffleTarget.Daisuushii => _winds,
                ShuffleTarget.Kokushi => _orphans,
                _ => _suit
            };
        }

        /// <summary>最多预留 18 个未来摸牌位。鸣牌可能改变实际摸牌顺序。</summary>
        public static int DrawHorizon(int players, int plannedDraws)
        {
            if (players < 1 || players > 4) throw new ArgumentOutOfRangeException(nameof(players));
            if (plannedDraws < 0 || plannedDraws > ShuffleSlots.DefaultPlannedDraws)
                throw new ArgumentOutOfRangeException(nameof(plannedDraws));
            return players == 4 ? 0 : Math.Min(plannedDraws, ShuffleSlots.DefaultPlannedDraws / players);
        }

        public static double Conflict(ShuffleTarget a, ShuffleTarget b)
        {
            ShuffleTargetRules.RequireDefined(a);
            ShuffleTargetRules.RequireDefined(b);
            if (a == b) return 1;
            if (a != ShuffleTarget.Kokushi && b != ShuffleTarget.Kokushi) return 0;
            var other = a == ShuffleTarget.Kokushi ? b : a;
            return other == ShuffleTarget.Daisangen ? .3 : other == ShuffleTarget.Daisuushii ? .4 : .2;
        }

        public double Scale(int players, double conflict, bool opening)
        {
            if (players < 1 || players > 4) throw new ArgumentOutOfRangeException(nameof(players));
            if (!(conflict >= 0 && conflict <= players - 1)) throw new ArgumentOutOfRangeException(nameof(conflict));
            return opening ? _opening[players] / (1 + .15 * conflict)
                           : _draws[players] / (1 + .40 * conflict);
        }
    }
}
