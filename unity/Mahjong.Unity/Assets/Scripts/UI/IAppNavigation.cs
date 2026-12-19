#nullable enable
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Mahjong.Unity.UI
{
    public enum LocalGameStartStatus
    {
        Started = 0,
        Busy = 1,
        Cancelled = 2,
        Failed = 3,
        /// <summary>
        /// Stable terminal state (quarantine, close fault or bounded shutdown
        /// timeout). The composition is not reusable in this process and the UI
        /// must not offer a retry.
        /// </summary>
        Terminal = 4
    }

    /// <summary>
    /// Result of one "start local game" attempt. Carries only a stable error code;
    /// never exception text, tickets, paths, seeds or other private data.
    /// </summary>
    public sealed class LocalGameStartResult
    {
        public const string LocalHostUnavailableCode = "LOCAL_HOST_UNAVAILABLE";
        public const string LocalHostStartFailedCode = "LOCAL_HOST_START_FAILED";
        public const string LocalHostLeaseConflictCode = "LOCAL_HOST_LEASE_CONFLICT";
        public const string LocalHostSaveCorruptCode = "LOCAL_HOST_SAVE_CORRUPT";
        public const string LocalHostTerminalCode = "LOCAL_HOST_TERMINAL";
        public const string TableSceneUnavailableCode = "TABLE_SCENE_UNAVAILABLE";
        public const string UnexpectedFailureCode = "LOCAL_GAME_START_FAILED";

        private static readonly LocalGameStartResult StartedResult = new LocalGameStartResult(LocalGameStartStatus.Started, null);
        private static readonly LocalGameStartResult BusyResult = new LocalGameStartResult(LocalGameStartStatus.Busy, null);
        private static readonly LocalGameStartResult CancelledResult = new LocalGameStartResult(LocalGameStartStatus.Cancelled, null);

        private LocalGameStartResult(LocalGameStartStatus status, string? stableErrorCode)
        {
            Status = status;
            StableErrorCode = stableErrorCode;
        }

        public LocalGameStartStatus Status { get; }

        public string? StableErrorCode { get; }

        /// <summary>True only for the stable terminal status.</summary>
        public bool IsTerminal => Status == LocalGameStartStatus.Terminal;

        public static LocalGameStartResult Started() => StartedResult;

        public static LocalGameStartResult Busy() => BusyResult;

        public static LocalGameStartResult Cancelled() => CancelledResult;

        public static LocalGameStartResult Failed(string stableErrorCode) =>
            new LocalGameStartResult(LocalGameStartStatus.Failed, stableErrorCode);

        public static LocalGameStartResult Terminal(string stableErrorCode) =>
            new LocalGameStartResult(LocalGameStartStatus.Terminal, stableErrorCode);
    }

    public interface IAppNavigation
    {
        void OpenLobby();
        void BackToMenu();
        void RequestQuit();

        /// <summary>
        /// Whether this navigation can start a real local table session at all.
        /// The production composition wires the real pure .NET local host and
        /// reports true; false only for the explicit unavailable test path or a
        /// terminal composition. Not a promise that any individual start succeeds.
        /// </summary>
        bool IsLocalGameStartAvailable { get; }

        /// <summary>
        /// Opens the local session and navigates to the Table scene, or returns a
        /// stable failure/cancel/busy result. Never throws to the UI caller.
        /// </summary>
        Task<LocalGameStartResult> StartLocalGameAsync();
    }

    public interface ILocalLiteNavigation
    {
        Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId);
        Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId);
        Task<LocalGameStartResult> RestartLocalGameAsync();
        Task<bool> ReturnToMenuLiteAsync();
    }

    public interface ILocalLiteOpeningShuffleNavigation
    {
        Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId, Mahjong.Domain.Stacking.ShuffleTarget? target);
        Task<LocalGameStartResult> RestartLocalGameAsync(Mahjong.Domain.Stacking.ShuffleTarget? target);
    }

    public interface ILocalLiteOpeningPreparation
    {
        long RemainingMilliseconds { get; }
        int ReadyCount { get; }
        bool CanFinalize { get; }
        bool SubmitOwn(Mahjong.Domain.Stacking.ShuffleTarget? target, bool seeThrough);
    }

    public enum LocalLiteOpeningRejection { None, Expired, InvalidTarget, AlreadySubmitted, Frozen, Unknown }

    /// <summary>Optional authority-provided rejection reason; contains no other seat's choice.</summary>
    public interface ILocalLiteOpeningPreparationFeedback
    {
        LocalLiteOpeningRejection LastRejection { get; }
    }

    public interface ILocalLitePreparationNavigation
    {
        ILocalLiteOpeningPreparation BeginOpeningPreparation();
        Task<LocalGameStartResult> StartPreparedLocalGameAsync(
            string? scenarioId, string characterId, ILocalLiteOpeningPreparation preparation);
        Task<LocalGameStartResult> RestartPreparedLocalGameAsync(ILocalLiteOpeningPreparation preparation);
    }

    public sealed class LocalLiteRoundSettlementSummary
    {
        public LocalLiteRoundSettlementSummary(
            string roundId,
            IReadOnlyList<long> finalScores,
            IReadOnlyList<long> totalDeltas)
        {
            RoundId = roundId ?? string.Empty;
            FinalScores = finalScores ?? Array.Empty<long>();
            TotalDeltas = totalDeltas ?? Array.Empty<long>();
        }

        public string RoundId { get; }
        public IReadOnlyList<long> FinalScores { get; }
        public IReadOnlyList<long> TotalDeltas { get; }
    }

    public interface ILocalLiteRoundSettlementSource
    {
        LocalLiteRoundSettlementSummary? LastRoundSettlement { get; }
    }

    public sealed class LocalLiteMatchProgress
    {
        public LocalLiteMatchProgress(int roundWind, int roundNumber, int honba,
            IReadOnlyList<long> scores, bool finished, IReadOnlyList<int> rankingSeats,
            LocalLiteRoundSettlementSummary? lastRoundSettlement = null)
        {
            RoundWind = roundWind;
            RoundNumber = roundNumber;
            Honba = honba;
            Scores = scores;
            Finished = finished;
            RankingSeats = rankingSeats;
            LastRoundSettlement = lastRoundSettlement;
        }

        public int RoundWind { get; }
        public int RoundNumber { get; }
        public int Honba { get; }
        public IReadOnlyList<long> Scores { get; }
        public bool Finished { get; }
        public IReadOnlyList<int> RankingSeats { get; }
        public LocalLiteRoundSettlementSummary? LastRoundSettlement { get; }
    }

    public interface ILocalLiteMatchNavigation
    {
        LocalLiteMatchProgress? CurrentMatchProgress { get; }
        bool TryOpenLocalMatchSettlement(string roundId);
        Task<LocalGameStartResult> StartPreparedLocalMatchAsync(
            Mahjong.Domain.MatchLength length, string characterId, ILocalLiteOpeningPreparation preparation);
        Task<LocalGameStartResult> ContinuePreparedLocalMatchAsync(ILocalLiteOpeningPreparation preparation);
    }

    public static class LocalLiteOpeningShuffleChoice
    {
        private static readonly Mahjong.Domain.Stacking.ShuffleTarget[] Targets =
        {
            Mahjong.Domain.Stacking.ShuffleTarget.Kokushi,
            Mahjong.Domain.Stacking.ShuffleTarget.ChinitsuMan,
            Mahjong.Domain.Stacking.ShuffleTarget.Daisangen,
            Mahjong.Domain.Stacking.ShuffleTarget.Daisuushii,
            Mahjong.Domain.Stacking.ShuffleTarget.ChinitsuSou,
            Mahjong.Domain.Stacking.ShuffleTarget.ChinitsuPin
        };

        private static readonly string[] Labels =
        {
            "国士无双", "清一色·万", "大三元", "大四喜", "清一色·索", "清一色·饼"
        };

        public static Mahjong.Domain.Stacking.ShuffleTarget? Next(Mahjong.Domain.Stacking.ShuffleTarget? current)
        {
            if (!current.HasValue) return Targets[0];
            for (int i = 0; i < Targets.Length; i++)
                if (Targets[i] == current.Value)
                    return i + 1 < Targets.Length ? Targets[i + 1] : (Mahjong.Domain.Stacking.ShuffleTarget?)null;
            throw new ArgumentOutOfRangeException(nameof(current));
        }

        public static string Label(Mahjong.Domain.Stacking.ShuffleTarget? target)
        {
            if (!target.HasValue) return "偷天换日：不使用（0点）";
            for (int i = 0; i < Targets.Length; i++)
                if (Targets[i] == target.Value) return "偷天换日：" + Labels[i] + "（30点）";
            throw new ArgumentOutOfRangeException(nameof(target));
        }

        public static string EnglishLabel(Mahjong.Domain.Stacking.ShuffleTarget? target) =>
            target.HasValue ? "Opening shuffle: " + target.Value + " (30)" : "Opening shuffle: Off (0)";
    }
}
