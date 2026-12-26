using System;
using System.Collections.Generic;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Stacking;

namespace Mahjong.Domain
{
    /// <summary>
    /// Immutable room rules shared by the local and network hosts. The product revision is
    /// independent of the wire protocol. Keep published revisions stable for saved games.
    /// </summary>
    public sealed class GameRuleConfig
    {
        public const int CurrentVersion = 1;
        public const double ProductAiOpeningProbability = 0.20;
        public const int ProductAiMaxSpendPerRound = 60;
        private static readonly GameRuleConfig Short = new GameRuleConfig(
            CurrentVersion, MatchLength.Tonpuusen, 50, CheatLifecycleMode.RuntimeArming);
        private static readonly GameRuleConfig Half = new GameRuleConfig(
            CurrentVersion, MatchLength.Hanchan, 100, CheatLifecycleMode.RuntimeArming);

        // Unversioned pre-product rooms keep their existing ledger and draw semantics.
        public static GameRuleConfig LegacyLocal { get; } =
            new GameRuleConfig(0, MatchLength.Hanchan, 120, CheatLifecycleMode.Legacy);
        public static GameRuleConfig LegacyRemote { get; } =
            new GameRuleConfig(0, MatchLength.Hanchan, 1000, CheatLifecycleMode.Legacy);

        private GameRuleConfig(int version, MatchLength length, int points, CheatLifecycleMode mode)
        {
            Version = version;
            Match = new MatchRuleConfig(length, allowWestExtension: false);
            LifecycleMode = mode;
            Economy = new CheatEconomyConfig(true, points, new Dictionary<string, int>(StringComparer.Ordinal)
            {
                [CheatEconomyConfig.TileMarkCostKey] = TileMarkGroup.Cost,
                [CheatEconomyConfig.SleeveBloomCostKey] = 10,
                [CheatEconomyConfig.BeamSwapCostKey] = 10
            });
            SleeveBloom = new SleeveBloomConfig(true, 5_000L);
            Shuffle = ShuffleConfig.ForBalancedRound(ShuffleBalance.Default, seeThroughEnabled: true);
        }

        public int Version { get; }
        public bool IsProduct => Version != 0;
        public MatchLength Length => Match.Length;
        public MatchRuleConfig Match { get; }
        public CheatEconomyConfig Economy { get; }
        public CheatLifecycleMode LifecycleMode { get; }
        public SleeveBloomConfig SleeveBloom { get; }
        public ShuffleConfig Shuffle { get; }
        public int TraitsVersion => PlayerCharacterIds.CurrentTraitsVersion;
        public bool AutomaticFourKans => IsProduct;
        public bool AutomaticFourWinds => IsProduct;
        public int TargetCost => ShuffleSelection.TargetCost;
        public int SeeThroughCost => ShuffleSelection.SeeThroughCost;

        public static GameRuleConfig Product(MatchLength length) => Restore(CurrentVersion, length);

        public static GameRuleConfig Restore(int version, MatchLength length)
        {
            if (version != 1) throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown room rules.");
            return length switch
            {
                MatchLength.Tonpuusen => Short,
                MatchLength.Hanchan => Half,
                _ => throw new ArgumentOutOfRangeException(nameof(length))
            };
        }

        public CheatState CreateCheatState() =>
            CheatState.Initialize(Economy, PlayerCharacterIds.Player, LifecycleMode);

        public bool Matches(CheatEconomyConfig economy, SleeveBloomConfig sleeve) =>
            Economy.InitialPoints == economy.InitialPoints && Economy.Enabled == economy.Enabled &&
            Economy.Costs.Count == economy.Costs.Count &&
            SameCost(economy, CheatEconomyConfig.TileMarkCostKey) &&
            SameCost(economy, CheatEconomyConfig.SleeveBloomCostKey) &&
            SameCost(economy, CheatEconomyConfig.BeamSwapCostKey) &&
            SleeveBloom.Enabled == sleeve.Enabled && SleeveBloom.OffTurnChoiceMillis == sleeve.OffTurnChoiceMillis;

        private bool SameCost(CheatEconomyConfig other, string key) =>
            other.TryGetCost(key, out int cost) && Economy.Costs[key] == cost;
    }
}
