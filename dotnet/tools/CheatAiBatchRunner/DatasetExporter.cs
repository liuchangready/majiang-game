using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mahjong.Ai;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal sealed class DatasetEpisodeCollector : ILocalAiDatasetObserver
{
    private sealed class MutableTrace
    {
        public MutableTrace(LocalAiDatasetWindowTrace trace)
        {
            Trace = trace;
            DecisionStatus = trace.DecisionStatus;
            HasBehaviorLogProb = trace.HasBehaviorLogProb;
            BehaviorLogProb = trace.BehaviorLogProb;
            HasValueEstimate = trace.HasValueEstimate;
            ValueEstimate = trace.ValueEstimate;
        }

        public LocalAiDatasetWindowTrace Trace { get; set; }
        public int ReplayDedupCount { get; set; }
        public bool AuthoritativeAccepted { get; set; }
        public string DecisionStatus { get; set; }
        public string ReceiptStatus { get; set; } = string.Empty;
        public string ReasonCode { get; set; } = string.Empty;
        public long? AuthoritativeStateVersionAfter { get; set; }
        public long? EventSeq { get; set; }
        public bool Replayed { get; set; }
        public bool IsRejected { get; set; }
        public bool HasBehaviorLogProb { get; set; }
        public float BehaviorLogProb { get; set; }
        public bool HasValueEstimate { get; set; }
        public float ValueEstimate { get; set; }
    }

    private readonly object _gate = new();
    private readonly List<MutableTrace> _traces = new();
    private readonly Dictionary<string, int> _requestDedupIndex = new(StringComparer.Ordinal);
    private readonly Dictionary<(string RoundId, int Seat, string RequestId), int> _requestIdFallbackIndex = new();
    private int _replayedDeduplicatedCount;

    public int ReplayedDeduplicatedCount
    {
        get { lock (_gate) return _replayedDeduplicatedCount; }
    }

    public void OnWindowEvaluated(LocalAiDatasetWindowTrace trace)
    {
        if (trace == null) return;
        lock (_gate)
        {
            string? dedupKey = BuildDedupKey(trace.RoundId, trace.Seat, trace.WindowKey, trace.DecisionId, trace.StateVersion, trace.RequestId);
            int existingIdx = -1;
            bool found = (dedupKey != null && _requestDedupIndex.TryGetValue(dedupKey, out existingIdx)) ||
                         (!string.IsNullOrWhiteSpace(trace.RequestId) &&
                          _requestIdFallbackIndex.TryGetValue((trace.RoundId, trace.Seat, trace.RequestId), out existingIdx));
            if (found)
            {
                _replayedDeduplicatedCount++;
                MutableTrace existing = _traces[existingIdx];
                existing.ReplayDedupCount++;
                existing.Replayed = existing.Replayed || trace.Replayed;
                if (trace.AuthoritativeAccepted || !existing.AuthoritativeAccepted)
                {
                    existing.AuthoritativeAccepted = trace.AuthoritativeAccepted;
                    existing.DecisionStatus = trace.DecisionStatus;
                    existing.ReceiptStatus = trace.ReceiptStatus;
                    existing.ReasonCode = trace.ReasonCode;
                    existing.AuthoritativeStateVersionAfter = trace.AuthoritativeStateVersionAfter ?? existing.AuthoritativeStateVersionAfter;
                    existing.EventSeq = trace.EventSeq ?? existing.EventSeq;
                    existing.IsRejected = trace.IsRejected;
                    if (trace.IsRejected || trace.IsFallback || trace.IsSoftTimeout || trace.IsAuthoritativeTimeout)
                    {
                        existing.HasBehaviorLogProb = false;
                        existing.BehaviorLogProb = 0.0f;
                        existing.HasValueEstimate = false;
                        existing.ValueEstimate = 0.0f;
                    }
                    else if (!existing.HasBehaviorLogProb && trace.HasBehaviorLogProb)
                    {
                        existing.HasBehaviorLogProb = trace.HasBehaviorLogProb;
                        existing.BehaviorLogProb = trace.BehaviorLogProb;
                        existing.HasValueEstimate = trace.HasValueEstimate;
                        existing.ValueEstimate = trace.ValueEstimate;
                    }
                }
                return;
            }

            var mutable = new MutableTrace(trace)
            {
                AuthoritativeAccepted = trace.AuthoritativeAccepted,
                ReceiptStatus = trace.ReceiptStatus,
                ReasonCode = trace.ReasonCode,
                AuthoritativeStateVersionAfter = trace.AuthoritativeStateVersionAfter,
                EventSeq = trace.EventSeq,
                Replayed = trace.Replayed,
                IsRejected = trace.IsRejected,
            };

            int idx = _traces.Count;
            _traces.Add(mutable);
            if (dedupKey != null)
            {
                _requestDedupIndex[dedupKey] = idx;
            }
            if (!string.IsNullOrWhiteSpace(trace.RequestId))
            {
                _requestIdFallbackIndex[(trace.RoundId, trace.Seat, trace.RequestId)] = idx;
            }
        }
    }

    public void OnRequestReconciled(LocalAiDatasetReconcileTrace rec)
    {
        if (rec == null) return;
        lock (_gate)
        {
            string? dedupKey = BuildDedupKey(rec.RoundId, rec.Seat, rec.WindowKey, string.Empty, 0L, rec.RequestId);
            int existingIdx = -1;
            bool found = (dedupKey != null && _requestDedupIndex.TryGetValue(dedupKey, out existingIdx)) ||
                         (!string.IsNullOrWhiteSpace(rec.RequestId) &&
                          _requestIdFallbackIndex.TryGetValue((rec.RoundId, rec.Seat, rec.RequestId), out existingIdx));
            if (found)
            {
                _replayedDeduplicatedCount++;
                MutableTrace existing = _traces[existingIdx];
                existing.ReplayDedupCount++;
                existing.Replayed = true;
                existing.AuthoritativeAccepted = rec.Accepted;
                existing.ReceiptStatus = rec.ReceiptStatus;
                existing.ReasonCode = rec.ReasonCode;
                existing.AuthoritativeStateVersionAfter = rec.AuthoritativeStateVersionAfter ?? existing.AuthoritativeStateVersionAfter;
                existing.EventSeq = rec.EventSeq ?? existing.EventSeq;
                existing.IsRejected = !rec.Accepted;
                if (rec.Accepted)
                {
                    if (!existing.Trace.IsFallback && !existing.Trace.IsSoftTimeout && !existing.Trace.IsAuthoritativeTimeout)
                    {
                        existing.DecisionStatus = "accepted";
                    }
                }
                else
                {
                    existing.DecisionStatus = "rejected";
                    existing.HasBehaviorLogProb = false;
                    existing.BehaviorLogProb = 0.0f;
                    existing.HasValueEstimate = false;
                    existing.ValueEstimate = 0.0f;
                }
                return;
            }

            // Cold recovery / sourceless reconcile without upstream evaluation context:
            // record explicitly as sourceless diagnostic (not eligible for BC/PPO training).
            string sourcelessStatus = rec.Accepted ? "reconciled_sourceless" : "reconciled_sourceless_rejected";
            string actionHead = rec.WindowKind == AiEncodingWindowKind.Ordinary ? "ordinary" : "cheat";
            var sourcelessTrace = new LocalAiDatasetWindowTrace(
                roomId: rec.RoomId,
                roundId: rec.RoundId,
                seat: rec.Seat,
                phase: "Recovered",
                windowKind: rec.WindowKind,
                actionHead: actionHead,
                stateVersion: rec.AuthoritativeStateVersionAfter ?? 0L,
                authoritativeStateVersionAfter: rec.AuthoritativeStateVersionAfter,
                eventSeq: rec.EventSeq,
                controlEpoch: 0L,
                recoveryGeneration: 0L,
                decisionId: string.Empty,
                offerId: string.Empty,
                windowId: string.Empty,
                requestId: rec.RequestId,
                windowKey: rec.WindowKey,
                profileId: "recovered",
                strategyId: "recovered",
                policyKind: "recovered_sourceless",
                teacherOrModelVersion: "recovered-sourceless",
                legalOptionCount: 0,
                selectedIndex: -1,
                selectedOptionId: "reconciled",
                selectedCapabilityId: actionHead == "ordinary" ? "mahjong" : "cheat",
                optionCost: 0,
                decisionStatus: sourcelessStatus,
                authoritativeAccepted: rec.Accepted,
                receiptStatus: rec.ReceiptStatus,
                replayed: true,
                reasonCode: rec.ReasonCode,
                fallbackReasonCode: "RECONCILE_SOURCELESS",
                isFallback: false,
                isSoftTimeout: false,
                isAuthoritativeTimeout: false,
                isRejected: !rec.Accepted,
                isCapacityOverflow: false,
                hasBehaviorLogProb: false,
                behaviorLogProb: 0.0f,
                hasValueEstimate: false,
                valueEstimate: 0.0f,
                encodedInputsValid: false,
                inputs: null);
            var mutableSourceless = new MutableTrace(sourcelessTrace)
            {
                AuthoritativeAccepted = rec.Accepted,
                ReceiptStatus = rec.ReceiptStatus,
                ReasonCode = rec.ReasonCode,
                AuthoritativeStateVersionAfter = rec.AuthoritativeStateVersionAfter,
                EventSeq = rec.EventSeq,
                Replayed = true,
                IsRejected = !rec.Accepted,
            };
            int newIdx = _traces.Count;
            _traces.Add(mutableSourceless);
            if (dedupKey != null)
            {
                _requestDedupIndex[dedupKey] = newIdx;
            }
            if (!string.IsNullOrWhiteSpace(rec.RequestId))
            {
                _requestIdFallbackIndex[(rec.RoundId, rec.Seat, rec.RequestId)] = newIdx;
            }
        }
    }

    public IReadOnlyList<(LocalAiDatasetWindowTrace Trace, bool AuthoritativeAccepted, string DecisionStatus, string ReceiptStatus, string ReasonCode, long? StateVersionAfter, long? EventSeq, bool Replayed, bool IsRejected, int ReplayDedupCount, bool HasBehaviorLogProb, float BehaviorLogProb, bool HasValueEstimate, float ValueEstimate)> Snapshot()
    {
        lock (_gate)
        {
            var list = new List<(LocalAiDatasetWindowTrace, bool, string, string, string, long?, long?, bool, bool, int, bool, float, bool, float)>(_traces.Count);
            for (int i = 0; i < _traces.Count; i++)
            {
                MutableTrace m = _traces[i];
                list.Add((m.Trace, m.AuthoritativeAccepted, m.DecisionStatus, m.ReceiptStatus, m.ReasonCode, m.AuthoritativeStateVersionAfter, m.EventSeq, m.Replayed, m.IsRejected, m.ReplayDedupCount, m.HasBehaviorLogProb, m.BehaviorLogProb, m.HasValueEstimate, m.ValueEstimate));
            }
            return list;
        }
    }

    private static string? BuildDedupKey(string roundId, int seat, string windowKey, string decisionId, long stateVersion, string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return null;
        }

        string winPart = !string.IsNullOrEmpty(windowKey)
            ? windowKey
            : (decisionId + "@" + stateVersion.ToString(CultureInfo.InvariantCulture));
        return roundId + "|" + seat.ToString(CultureInfo.InvariantCulture) + "|" + winPart + "|" + requestId;
    }
}

internal sealed class DatasetExportOptions
{
    public required string OutputDirectory { get; init; }
    public required string RulesetVersion { get; init; }
    public required int RulesetVersionNumber { get; init; }
    public required int ShardMaxSamples { get; init; }
    public required double TrainRatio { get; init; }
    public required double ValRatio { get; init; }
    public required double TestRatio { get; init; }
    public required bool AiCheatsEnabled { get; init; }
    public required string ExportMode { get; init; }
    public required IReadOnlyList<object> SeatMetadata { get; init; }
    public string? OverrideSplit { get; init; }
    public bool RequirePpoSidecar { get; init; }
}

internal sealed class DatasetExporter : IDisposable
{
    private sealed class SplitBuffer
    {
        public string SplitName { get; }
        public List<ExportedSampleRow> Rows { get; } = new();
        public int NextShardIndex { get; set; }
        public int NextEpisodeLocalId { get; set; }
        public HashSet<string> GroupIds { get; } = new(StringComparer.Ordinal);
        public HashSet<string> EpisodeIds { get; } = new(StringComparer.Ordinal);
        public int TotalSamples { get; set; }
        public int TotalBcEligible { get; set; }
        public int TotalPpoValid { get; set; }

        public SplitBuffer(string splitName) => SplitName = splitName;
    }

    private sealed class ShardManifestEntry
    {
        public required string ShardId { get; init; }
        public required string Split { get; init; }
        public required string NpzPath { get; init; }
        public required string RecordsPath { get; init; }
        public required string Sha256 { get; init; }
        public required string RecordsSha256 { get; init; }
        public required long ByteSize { get; init; }
        public required int SampleCount { get; init; }
        public required int BcEligibleCount { get; init; }
        public required int PpoValidCount { get; init; }
        public required string[] EpisodeIds { get; init; }
        public required string[] GroupIds { get; init; }
    }

    private readonly DatasetExportOptions _options;
    private readonly string _fullOutput;
    private readonly string _lockPath;
    private readonly FileStream _outputLock;
    private readonly string _stagingDir;
    private readonly string _shardsDir;
    private readonly Dictionary<string, SplitBuffer> _splits;
    private readonly List<ShardManifestEntry> _writtenShards = new();
    private readonly Dictionary<string, string> _groupAssignments = new(StringComparer.Ordinal);
    private readonly List<object> _zeroSampleEpisodes = new();
    private readonly HashSet<string> _teacherOrModelVersions = new(StringComparer.Ordinal);

    private int _totalEpisodes;
    private int _totalSamples;
    private int _bcEligibleSamples;
    private int _ppoValidSteps;
    private int _rejectedSamples;
    private int _fallbackSamples;
    private int _softTimeoutSamples;
    private int _authoritativeTimeoutSamples;
    private int _replayedDeduplicatedCount;
    private bool _finalized;
    private bool _disposed;

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private DatasetExporter(DatasetExportOptions options, string fullOutput, string lockPath, FileStream outputLock, string stagingDir)
    {
        _options = options;
        _fullOutput = fullOutput;
        _lockPath = lockPath;
        _outputLock = outputLock;
        _stagingDir = stagingDir;
        _shardsDir = Path.Combine(stagingDir, "shards");
        Directory.CreateDirectory(_shardsDir);

        _splits = new Dictionary<string, SplitBuffer>(StringComparer.Ordinal)
        {
            ["train"] = new SplitBuffer("train"),
            ["val"] = new SplitBuffer("val"),
            ["test"] = new SplitBuffer("test"),
        };
    }

    public static bool IsReservedBoundaryName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return true;
        return name.Contains(".staging-", StringComparison.Ordinal) ||
               name.EndsWith(".partial", StringComparison.Ordinal) ||
               name.EndsWith(".lock", StringComparison.Ordinal) ||
               name.EndsWith(".tmp", StringComparison.Ordinal) ||
               Regex.IsMatch(name, @"\.tmp-(?:[0-9a-fA-F]{32}|aborted)$");
    }

    public static DatasetExporter CreateExclusive(DatasetExportOptions options)
    {
        if (options.RulesetVersionNumber != 1 ||
            !string.Equals(options.RulesetVersion, "v5-riichi-standard-1", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Unsupported ruleset version: {options.RulesetVersionNumber} ({options.RulesetVersion}). Only ruleset 1 (v5-riichi-standard-1) is supported.",
                nameof(options));
        }

        if (!double.IsFinite(options.TrainRatio) ||
            !double.IsFinite(options.ValRatio) ||
            !double.IsFinite(options.TestRatio) ||
            options.TrainRatio < 0.0 ||
            options.ValRatio < 0.0 ||
            options.TestRatio < 0.0 ||
            Math.Abs((options.TrainRatio + options.ValRatio + options.TestRatio) - 1.0) > 1e-5)
        {
            throw new ArgumentException("Split ratios must be finite non-negative numbers summing to 1.0.", nameof(options));
        }

        string fullOutput = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.OutputDirectory));
        string? parent = Path.GetDirectoryName(fullOutput);
        string leaf = Path.GetFileName(fullOutput);
        if (string.IsNullOrWhiteSpace(parent) || string.IsNullOrWhiteSpace(leaf))
        {
            throw new IOException("Dataset output must name a new child directory: " + fullOutput);
        }
        if (IsReservedBoundaryName(leaf))
        {
            throw new ArgumentException("Dataset output directory name uses reserved staging/partial/lock boundary suffix: " + leaf, nameof(options));
        }

        Directory.CreateDirectory(parent);
        if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
        {
            throw new IOException("Dataset output directory is already occupied: " + fullOutput);
        }

        string lockPath = Path.Combine(parent, "." + leaf + ".dataset-export.lock");
        var outputLock = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        string stagingDir = fullOutput + ".staging-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            if (Directory.Exists(fullOutput) || File.Exists(fullOutput))
            {
                throw new IOException("Dataset output directory became occupied: " + fullOutput);
            }

            Directory.CreateDirectory(stagingDir);
            return new DatasetExporter(options, fullOutput, lockPath, outputLock, stagingDir);
        }
        catch
        {
            outputLock.Dispose();
            try { File.Delete(lockPath); } catch (IOException) { }
            throw;
        }
    }

    public string AssignSplit(string groupId)
    {
        if (!string.IsNullOrEmpty(_options.OverrideSplit))
        {
            _groupAssignments[groupId] = _options.OverrideSplit!;
            return _options.OverrideSplit!;
        }

        if (_groupAssignments.TryGetValue(groupId, out string? existing))
        {
            return existing;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(groupId));
        uint bucketInt = BinaryPrimitives.ReadUInt32LittleEndian(hash.AsSpan(0, 4)) % 10000U;
        double bucket = bucketInt / 10000.0;
        string split = bucket < _options.TrainRatio
            ? "train"
            : (bucket < _options.TrainRatio + _options.ValRatio ? "val" : "test");
        _groupAssignments[groupId] = split;
        return split;
    }

    public void AddEpisode(
        string episodeId,
        string groupId,
        string provenance,
        string pairId,
        int rotationIndex,
        string leg,
        string baseSeedHex,
        string[] seatSeedHexes,
        LocalRoundSummary? summary,
        bool conserved,
        DatasetEpisodeCollector collector,
        IReadOnlyList<bool>? authorizedSeats = null)
    {
        var traces = collector.Snapshot();
        _replayedDeduplicatedCount += collector.ReplayedDeduplicatedCount;

        string split = AssignSplit(groupId);
        SplitBuffer splitBuf = _splits[split];
        _totalEpisodes++;

        if (traces.Count == 0)
        {
            _zeroSampleEpisodes.Add(new { episode_id = episodeId, group_id = groupId, split });
            return;
        }

        int episodeAuthorizedRows = 0;
        for (int i = 0; i < traces.Count; i++)
        {
            int seat = traces[i].Trace.Seat;
            if (seat < 0 || seat > 3) continue;
            if (authorizedSeats != null && !authorizedSeats[seat]) continue;
            episodeAuthorizedRows++;
        }

        if (episodeAuthorizedRows > _options.ShardMaxSamples)
        {
            throw new InvalidOperationException(
                $"Episode '{episodeId}' produced {episodeAuthorizedRows} authorized sample rows, " +
                $"exceeding hard shard cap --shard-max-samples={_options.ShardMaxSamples}; " +
                "cannot keep single episode intact within shard cap.");
        }

        if (splitBuf.Rows.Count > 0 && splitBuf.Rows.Count + episodeAuthorizedRows > _options.ShardMaxSamples)
        {
            FlushSplitShard(splitBuf);
        }

        bool hasTerminalSettlement = summary != null &&
                                     summary.Finished &&
                                     conserved &&
                                     summary.FinalScores.Count == 4 &&
                                     summary.RemainingRiichiSticks >= 0 &&
                                     summary.FinalScores.Sum(s => (decimal)s) + (decimal)summary.RemainingRiichiSticks * 1000m == 100_000m;
        long[] finalScores = hasTerminalSettlement ? summary!.FinalScores.ToArray() : Array.Empty<long>();
        int remainingRiichiSticks = hasTerminalSettlement ? summary!.RemainingRiichiSticks : 0;
        string outcomeCode = summary?.OutcomeCode ?? string.Empty;

        int episodeLocalId = splitBuf.NextEpisodeLocalId++;
        splitBuf.GroupIds.Add(groupId);
        splitBuf.EpisodeIds.Add(episodeId);

        var rowsBySeat = new List<(int ShardBufferIdx, ExportedSampleRow Row)>[4];
        for (int s = 0; s < 4; s++) rowsBySeat[s] = new List<(int, ExportedSampleRow)>();

        int[] seatStepCounter = new int[4];
        for (int i = 0; i < traces.Count; i++)
        {
            var item = traces[i];
            LocalAiDatasetWindowTrace t = item.Trace;
            int seat = t.Seat;
            if (seat < 0 || seat > 3) continue;
            if (authorizedSeats != null && !authorizedSeats[seat]) continue;

            if (!string.IsNullOrWhiteSpace(t.TeacherOrModelVersion))
            {
                _teacherOrModelVersions.Add(t.TeacherOrModelVersion);
            }

            AiEncodedInputsSnapshot inputs = t.Inputs ?? CreateZeroInputs();
            bool authoritativeAccepted = item.AuthoritativeAccepted;
            bool isRejected = item.IsRejected;
            bool isFallback = t.IsFallback;
            bool isSoftTimeout = t.IsSoftTimeout;
            bool isAuthTimeout = t.IsAuthoritativeTimeout;
            string currentDecisionStatus = item.DecisionStatus;

            int selectedIdx = t.SelectedIndex;
            bool maskAllows = false;
            if (t.EncodedInputsValid && t.Inputs != null && selectedIdx >= 0)
            {
                if (t.ActionHead == "ordinary" && selectedIdx < AiFeatureEncoder.OrdinaryMaxActions)
                {
                    maskAllows = inputs.LegalActionMask[selectedIdx] == 1.0f;
                }
                else if (t.ActionHead == "cheat" && selectedIdx < AiFeatureEncoder.CheatTotalSlots)
                {
                    maskAllows = inputs.CheatOptionMask[selectedIdx] == 1.0f;
                }
            }

            bool bcEligible = t.EncodedInputsValid &&
                              maskAllows &&
                              string.Equals(t.PolicyKind, "teacher", StringComparison.Ordinal) &&
                              !isFallback &&
                              !isSoftTimeout &&
                              !isAuthTimeout &&
                              !isRejected &&
                              !t.IsCapacityOverflow &&
                              authoritativeAccepted;

            int bcLabelIdx = bcEligible ? selectedIdx : -1;
            int statusCode = MapDecisionStatusCode(currentDecisionStatus, authoritativeAccepted, isRejected, isFallback, isSoftTimeout, isAuthTimeout, t.IsCapacityOverflow);

            long seatFinalScore = hasTerminalSettlement ? finalScores[seat] : 0L;
            float seatDeltaNorm = hasTerminalSettlement
                ? Math.Clamp((seatFinalScore - 25_000L) / 50_000.0f, -2.0f, 2.0f)
                : 0.0f;

            string seatSeedHex = seatSeedHexes != null && seat < seatSeedHexes.Length ? seatSeedHexes[seat] : string.Empty;
            string sampleUid = episodeId + ":s" + seat.ToString(CultureInfo.InvariantCulture) + ":i" + i.ToString(CultureInfo.InvariantCulture);

            int stepInSeat = seatStepCounter[seat]++;
            int shardBufferIdx = splitBuf.Rows.Count;

            bool hasValidLp = !isRejected && !isFallback && !isSoftTimeout && !isAuthTimeout &&
                              item.HasBehaviorLogProb && float.IsFinite(item.BehaviorLogProb) && item.BehaviorLogProb <= 0.0f;
            bool hasValidVal = !isRejected && !isFallback && !isSoftTimeout && !isAuthTimeout &&
                               item.HasValueEstimate && float.IsFinite(item.ValueEstimate);

            var row = new ExportedSampleRow
            {
                Inputs = inputs,
                EncodedInputsValid = t.EncodedInputsValid,
                WindowKind = (byte)t.WindowKind,
                ActionHead = t.ActionHead == "cheat" ? (byte)1 : (byte)0,
                SelectedIndex = selectedIdx,
                BcLabelIndex = bcLabelIdx,
                BcEligible = bcEligible ? (byte)1 : (byte)0,
                AuthoritativeAccepted = authoritativeAccepted ? (byte)1 : (byte)0,
                IsRejected = isRejected ? (byte)1 : (byte)0,
                IsFallback = isFallback ? (byte)1 : (byte)0,
                IsSoftTimeout = isSoftTimeout ? (byte)1 : (byte)0,
                IsAuthoritativeTimeout = isAuthTimeout ? (byte)1 : (byte)0,
                IsReplayed = item.Replayed ? (byte)1 : (byte)0,
                DecisionStatusCode = statusCode,
                RoundTerminalScore = hasTerminalSettlement ? seatFinalScore : 0.0f,
                RoundScoreDeltaNorm = seatDeltaNorm,
                HasTerminalSettlement = hasTerminalSettlement ? (byte)1 : (byte)0,
                CheatCost = t.OptionCost,
                PpoHasBehaviorLogProb = hasValidLp ? (byte)1 : (byte)0,
                PpoBehaviorLogProb = hasValidLp ? item.BehaviorLogProb : 0.0f,
                PpoHasValueEstimate = hasValidVal ? (byte)1 : (byte)0,
                PpoValueEstimate = hasValidVal ? item.ValueEstimate : 0.0f,
                StepIndexInSeatEpisode = stepInSeat,
                EpisodeLocalId = episodeLocalId,
                Seat = (byte)seat,

                SampleUid = sampleUid,
                EpisodeId = episodeId,
                GroupId = groupId,
                Split = split,
                Provenance = provenance,
                PairId = pairId,
                RotationIndex = rotationIndex,
                Leg = leg,
                BaseSeedHex = baseSeedHex,
                SeatSeedHex = seatSeedHex,
                SessionId = t.RoomId,
                RoundId = t.RoundId,
                Phase = t.Phase,
                DecisionId = t.DecisionId,
                OfferId = t.OfferId,
                WindowId = t.WindowId,
                RequestId = t.RequestId,
                WindowKey = t.WindowKey,
                StateVersion = t.StateVersion,
                AuthoritativeStateVersionAfter = item.StateVersionAfter,
                EventSeq = item.EventSeq,
                ControlEpoch = t.ControlEpoch,
                RecoveryGeneration = t.RecoveryGeneration,
                ProfileId = t.ProfileId,
                StrategyId = t.StrategyId,
                PolicyKind = t.PolicyKind,
                TeacherOrModelVersion = t.TeacherOrModelVersion,
                LegalOptionCount = t.LegalOptionCount,
                SelectedOptionId = t.SelectedOptionId,
                SelectedCapabilityId = t.SelectedCapabilityId,
                DecisionStatus = ResolveFinalDecisionStatus(currentDecisionStatus, authoritativeAccepted, isRejected, isFallback, isSoftTimeout, isAuthTimeout, t.IsCapacityOverflow),
                ReceiptStatus = item.ReceiptStatus,
                ReasonCode = item.ReasonCode,
                FallbackReasonCode = t.FallbackReasonCode,
                IsCapacityOverflow = t.IsCapacityOverflow,
                ReplayDedupCount = item.ReplayDedupCount,
                Terminal = hasTerminalSettlement,
                OutcomeCode = outcomeCode,
                FinalScores = finalScores,
                RemainingRiichiSticks = remainingRiichiSticks,
            };

            splitBuf.Rows.Add(row);
            rowsBySeat[seat].Add((shardBufferIdx, row));

            _totalSamples++;
            if (bcEligible) _bcEligibleSamples++;
            if (isRejected) _rejectedSamples++;
            if (isFallback) _fallbackSamples++;
            if (isSoftTimeout) _softTimeoutSamples++;
            if (isAuthTimeout) _authoritativeTimeoutSamples++;
        }

        // Compute PPO trajectory eligibility and fault truncation per seat within this episode.
        for (int seat = 0; seat < 4; seat++)
        {
            var seatRows = rowsBySeat[seat];
            if (seatRows.Count == 0) continue;

            int faultIdx = seatRows.Count;
            for (int k = 0; k < seatRows.Count; k++)
            {
                ExportedSampleRow r = seatRows[k].Row;
                bool cleanCandidate = r.EncodedInputsValid &&
                                      r.SelectedIndex >= 0 &&
                                      IsMaskActive(r) &&
                                      string.Equals(r.PolicyKind, "model", StringComparison.Ordinal) &&
                                      r.IsFallback == 0 &&
                                      r.IsSoftTimeout == 0 &&
                                      r.IsAuthoritativeTimeout == 0 &&
                                      r.IsRejected == 0 &&
                                      !r.IsCapacityOverflow &&
                                      r.AuthoritativeAccepted == 1 &&
                                      r.PpoHasBehaviorLogProb == 1 &&
                                      r.PpoHasValueEstimate == 1;
                if (!cleanCandidate)
                {
                    faultIdx = k;
                    break;
                }
            }

            // Truncate from faultIdx onward.
            for (int k = faultIdx; k < seatRows.Count; k++)
            {
                ExportedSampleRow r = seatRows[k].Row;
                r.PpoValidStep = 0;
                r.PpoTruncated = 1;
                r.PpoDone = 0;
                r.PpoReward = 0.0f;
                r.PpoNextObsIndex = -1;
                r.PpoHasBootstrapValue = 0;
                r.PpoBootstrapValue = 0.0f;
            }

            if (faultIdx == 0) continue;

            if (faultIdx == seatRows.Count)
            {
                for (int k = 0; k < seatRows.Count - 1; k++)
                {
                    ExportedSampleRow cur = seatRows[k].Row;
                    (int nextIdx, ExportedSampleRow nextRow) = seatRows[k + 1];
                    cur.PpoValidStep = 1;
                    cur.PpoDone = 0;
                    cur.PpoTruncated = 0;
                    cur.PpoReward = 0.0f;
                    cur.PpoNextObsIndex = nextIdx;
                    cur.PpoHasBootstrapValue = 1;
                    cur.PpoBootstrapValue = nextRow.PpoValueEstimate;
                    _ppoValidSteps++;
                }

                ExportedSampleRow last = seatRows[^1].Row;
                if (hasTerminalSettlement)
                {
                    last.PpoValidStep = 1;
                    last.PpoDone = 1;
                    last.PpoTruncated = 0;
                    last.PpoReward = last.RoundScoreDeltaNorm;
                    last.PpoNextObsIndex = -1;
                    last.PpoHasBootstrapValue = 1;
                    last.PpoBootstrapValue = 0.0f;
                    _ppoValidSteps++;
                }
                else
                {
                    last.PpoValidStep = 0;
                    last.PpoTruncated = 1;
                    last.PpoDone = 0;
                    last.PpoReward = 0.0f;
                    last.PpoNextObsIndex = -1;
                    last.PpoHasBootstrapValue = 0;
                    last.PpoBootstrapValue = 0.0f;
                }
            }
            else
            {
                // Fault at faultIdx (0 < faultIdx < seatRows.Count):
                // Steps 0 .. faultIdx - 2 chain cleanly to k + 1.
                for (int k = 0; k < faultIdx - 1; k++)
                {
                    ExportedSampleRow cur = seatRows[k].Row;
                    (int nextIdx, ExportedSampleRow nextRow) = seatRows[k + 1];
                    cur.PpoValidStep = 1;
                    cur.PpoDone = 0;
                    cur.PpoTruncated = 0;
                    cur.PpoReward = 0.0f;
                    cur.PpoNextObsIndex = nextIdx;
                    cur.PpoHasBootstrapValue = 1;
                    cur.PpoBootstrapValue = nextRow.PpoValueEstimate;
                    _ppoValidSteps++;
                }

                // Step faultIdx - 1 can only remain valid if faultIdx has a real next observation & value bootstrap.
                ExportedSampleRow preFault = seatRows[faultIdx - 1].Row;
                (int faultShardIdx, ExportedSampleRow faultRow) = seatRows[faultIdx];
                if (faultRow.EncodedInputsValid && faultRow.PpoHasValueEstimate == 1)
                {
                    preFault.PpoValidStep = 1;
                    preFault.PpoDone = 0;
                    preFault.PpoTruncated = 1;
                    preFault.PpoReward = 0.0f;
                    preFault.PpoNextObsIndex = faultShardIdx;
                    preFault.PpoHasBootstrapValue = 1;
                    preFault.PpoBootstrapValue = faultRow.PpoValueEstimate;
                    _ppoValidSteps++;
                }
                else
                {
                    preFault.PpoValidStep = 0;
                    preFault.PpoTruncated = 1;
                    preFault.PpoDone = 0;
                    preFault.PpoReward = 0.0f;
                    preFault.PpoNextObsIndex = -1;
                    preFault.PpoHasBootstrapValue = 0;
                    preFault.PpoBootstrapValue = 0.0f;
                }
            }
        }

        if (splitBuf.Rows.Count >= _options.ShardMaxSamples)
        {
            FlushSplitShard(splitBuf);
        }
    }

    public DatasetPublishResult CommitAndPublish(
        CancellationToken cancellationToken = default,
        Func<string, byte[]>? buildPpoSidecarJson = null,
        Action<string>? commitFaultHookForTest = null)
    {
        if (_finalized)
            throw new InvalidOperationException("DatasetExporter has already committed.");
        if (_options.RequirePpoSidecar && buildPpoSidecarJson == null)
            throw new InvalidOperationException("RequirePpoSidecar is enabled but no sidecar builder was provided.");

        cancellationToken.ThrowIfCancellationRequested();
        foreach (SplitBuffer buf in _splits.Values)
        {
            if (buf.Rows.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                FlushSplitShard(buf);
            }
        }

        var splitCounts = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (KeyValuePair<string, SplitBuffer> kvp in _splits)
        {
            SplitBuffer b = kvp.Value;
            splitCounts[kvp.Key] = new
            {
                groups = b.GroupIds.Count,
                episodes = b.EpisodeIds.Count,
                samples = b.TotalSamples,
                bc_eligible = b.TotalBcEligible,
                ppo_valid = b.TotalPpoValid,
            };
        }

        var manifestObj = new
        {
            manifest_version = "mahjong-ai-dataset-manifest-v1",
            write_boundary = "committed",
            created_utc = DateTimeOffset.UtcNow,
            export_mode = _options.ExportMode,
            contract = new
            {
                schema_version = AiFeatureEncoder.SchemaVersion,
                layout_version = AiFeatureEncoder.LayoutVersion,
                feature_version = AiFeatureEncoder.FeatureVersion,
                capability_contract_version = AiFeatureEncoder.CapabilityContractVersion,
                ruleset_version = _options.RulesetVersion,
                ruleset_version_number = _options.RulesetVersionNumber,
                shard_format_version = NpzShardWriter.ShardFormatVersion,
            },
            policy_metadata = new
            {
                ai_cheats_enabled = _options.AiCheatsEnabled,
                teacher_or_model_versions = _teacherOrModelVersions.OrderBy(v => v, StringComparer.Ordinal).ToArray(),
                seat_profiles = _options.SeatMetadata,
            },
            tensor_specs = new[]
            {
                new { name = "board_features", sample_shape = new[] { AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "legal_action_features", sample_shape = new[] { AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "legal_action_mask", sample_shape = new[] { AiFeatureEncoder.OrdinaryMaxActions }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "cheat_context", sample_shape = new[] { AiFeatureEncoder.CheatContextDim }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "character_style", sample_shape = new[] { AiFeatureEncoder.StyleDim }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "cheat_option_features", sample_shape = new[] { AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim }, dtype = "float32", endianness = "little", memory_order = "C" },
                new { name = "cheat_option_mask", sample_shape = new[] { AiFeatureEncoder.CheatTotalSlots }, dtype = "float32", endianness = "little", memory_order = "C" },
            },
            counts = new
            {
                total_episodes = _totalEpisodes,
                total_samples = _totalSamples,
                bc_eligible_samples = _bcEligibleSamples,
                ppo_valid_steps = _ppoValidSteps,
                rejected_samples = _rejectedSamples,
                fallback_samples = _fallbackSamples,
                soft_timeout_samples = _softTimeoutSamples,
                authoritative_timeout_samples = _authoritativeTimeoutSamples,
                replayed_deduplicated_count = _replayedDeduplicatedCount,
            },
            split_spec = new
            {
                algorithm = "deterministic-sha256-group-bucket-v1",
                group_key_rule = "pair_or_base_seed_keeps_all_paired_seat_rotations_and_episodes_together",
                ratios = new { train = _options.TrainRatio, val = _options.ValRatio, test = _options.TestRatio },
                split_counts = splitCounts,
                group_assignments = _groupAssignments,
                zero_sample_episodes = _zeroSampleEpisodes,
            },
            shards = _writtenShards.Select(s => new
            {
                shard_id = s.ShardId,
                split = s.Split,
                npz_path = s.NpzPath,
                records_path = s.RecordsPath,
                sha256 = s.Sha256,
                records_sha256 = s.RecordsSha256,
                byte_size = s.ByteSize,
                sample_count = s.SampleCount,
                bc_eligible_count = s.BcEligibleCount,
                ppo_valid_count = s.PpoValidCount,
                episode_ids = s.EpisodeIds,
                group_ids = s.GroupIds,
            }).ToArray(),
        };

        string manifestPath = Path.Combine(_stagingDir, "dataset_manifest.json");
        string manifestTmp = manifestPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(manifestObj, PrettyJson);
        using (var fs = new FileStream(manifestTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
        {
            fs.Write(manifestBytes, 0, manifestBytes.Length);
            fs.Flush(flushToDisk: true);
        }
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(manifestTmp, manifestPath, overwrite: false);

        PpoSidecarPublishArtifact? publishedSidecar = null;
        string? sidecarSha = null;
        if (buildPpoSidecarJson != null)
        {
            string datasetManifestSha = Convert.ToHexString(SHA256.HashData(manifestBytes)).ToLowerInvariant();
            byte[] sidecarJsonBytes = buildPpoSidecarJson(datasetManifestSha);
            sidecarSha = Convert.ToHexString(SHA256.HashData(sidecarJsonBytes)).ToLowerInvariant();

            string stagedSidecarPath = Path.Combine(_stagingDir, "ppo_sidecar.json");
            string stagedSidecarTmp = stagedSidecarPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            using (var fs = new FileStream(stagedSidecarTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                fs.Write(sidecarJsonBytes, 0, sidecarJsonBytes.Length);
                fs.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedSidecarTmp, stagedSidecarPath, overwrite: false);

            string stagedSidecarShaPath = Path.Combine(_stagingDir, "ppo_sidecar.sha256");
            string stagedSidecarShaTmp = stagedSidecarShaPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
            byte[] sidecarShaBytes = new UTF8Encoding(false).GetBytes(sidecarSha + "  ppo_sidecar.json\n");
            using (var fs = new FileStream(stagedSidecarShaTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096))
            {
                fs.Write(sidecarShaBytes, 0, sidecarShaBytes.Length);
                fs.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(stagedSidecarShaTmp, stagedSidecarShaPath, overwrite: false);
        }

        string shaPath = Path.Combine(_stagingDir, "sha256.txt");
        string shaContent = BuildSha256Manifest(_stagingDir, shaPath);
        string shaTmp = shaPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        using (var fs = new FileStream(shaTmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024))
        {
            byte[] bytes = new UTF8Encoding(false).GetBytes(shaContent);
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }
        cancellationToken.ThrowIfCancellationRequested();
        File.Move(shaTmp, shaPath, overwrite: false);

        cancellationToken.ThrowIfCancellationRequested();
        commitFaultHookForTest?.Invoke("before_output_move");
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(_fullOutput) || File.Exists(_fullOutput))
            throw new IOException("Dataset output directory became occupied before commit: " + _fullOutput);
        Directory.Move(_stagingDir, _fullOutput);
        _finalized = true;

        if (sidecarSha != null)
        {
            publishedSidecar = new PpoSidecarPublishArtifact(
                Path.Combine(_fullOutput, "ppo_sidecar.json"),
                sidecarSha);
        }

        return new DatasetPublishResult(
            OutputDirectory: _fullOutput,
            ManifestPath: Path.Combine(_fullOutput, "dataset_manifest.json"),
            Sha256ManifestPath: Path.Combine(_fullOutput, "sha256.txt"),
            TotalEpisodes: _totalEpisodes,
            TotalSamples: _totalSamples,
            BcEligibleSamples: _bcEligibleSamples,
            PpoValidSteps: _ppoValidSteps,
            RejectedSamples: _rejectedSamples,
            FallbackSamples: _fallbackSamples,
            SoftTimeoutSamples: _softTimeoutSamples,
            AuthoritativeTimeoutSamples: _authoritativeTimeoutSamples,
            ReplayedDeduplicatedCount: _replayedDeduplicatedCount,
            ShardCount: _writtenShards.Count,
            PpoSidecar: publishedSidecar);
    }

    private void FlushSplitShard(SplitBuffer buf)
    {
        if (buf.Rows.Count == 0) return;
        if (buf.Rows.Count > _options.ShardMaxSamples)
        {
            throw new InvalidOperationException(
                $"Split '{buf.SplitName}' buffer holds {buf.Rows.Count} rows, exceeding hard shard cap {_options.ShardMaxSamples}.");
        }

        int shardIdx = buf.NextShardIndex++;
        string shardId = buf.SplitName + "-" + shardIdx.ToString("D5", CultureInfo.InvariantCulture);
        string relNpz = "shards/" + shardId + ".npz";
        string relRecords = "shards/" + shardId + ".records.jsonl";
        string absNpz = Path.Combine(_shardsDir, shardId + ".npz");
        string absRecords = Path.Combine(_shardsDir, shardId + ".records.jsonl");

        NpzShardWriter.ShardWriteResult npzRes = NpzShardWriter.WriteShardAtomic(absNpz, buf.Rows, _options.RulesetVersion, _options.RulesetVersionNumber);

        string tmpRecords = absRecords + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        using (var fs = new FileStream(tmpRecords, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024))
        using (var writer = new StreamWriter(fs, new UTF8Encoding(false)))
        {
            for (int i = 0; i < buf.Rows.Count; i++)
            {
                ExportedSampleRow r = buf.Rows[i];
                var meta = new
                {
                    sample_index = i,
                    sample_uid = r.SampleUid,
                    episode_id = r.EpisodeId,
                    episode_local_id = r.EpisodeLocalId,
                    step_index_in_seat_episode = r.StepIndexInSeatEpisode,
                    group_id = r.GroupId,
                    split = r.Split,
                    provenance = r.Provenance,
                    pair_id = r.PairId,
                    rotation_index = r.RotationIndex,
                    leg = r.Leg,
                    base_seed_hex = r.BaseSeedHex,
                    seat_seed_hex = r.SeatSeedHex,
                    session_id = r.SessionId,
                    round_id = r.RoundId,
                    seat = r.Seat,
                    phase = r.Phase,
                    window_kind = r.WindowKind,
                    action_head = r.ActionHead == 1 ? "cheat" : "ordinary",
                    decision_id = r.DecisionId,
                    offer_id = r.OfferId,
                    window_id = r.WindowId,
                    request_id = r.RequestId,
                    window_key = r.WindowKey,
                    state_version = r.StateVersion,
                    authoritative_state_version_after = r.AuthoritativeStateVersionAfter,
                    event_seq = r.EventSeq,
                    control_epoch = r.ControlEpoch,
                    recovery_generation = r.RecoveryGeneration,
                    profile_id = r.ProfileId,
                    strategy_id = r.StrategyId,
                    policy_kind = r.PolicyKind,
                    teacher_or_model_version = r.TeacherOrModelVersion,
                    legal_option_count = r.LegalOptionCount,
                    selected_index = r.SelectedIndex,
                    bc_label_index = r.BcLabelIndex,
                    bc_eligible = r.BcEligible == 1,
                    selected_option_id = r.SelectedOptionId,
                    selected_capability_id = r.SelectedCapabilityId,
                    option_cost = r.CheatCost,
                    decision_status = r.DecisionStatus,
                    authoritative_accepted = r.AuthoritativeAccepted == 1,
                    receipt_status = r.ReceiptStatus,
                    replayed = r.IsReplayed == 1,
                    replay_dedup_count = r.ReplayDedupCount,
                    reason_code = r.ReasonCode,
                    fallback_reason_code = r.FallbackReasonCode,
                    is_fallback = r.IsFallback == 1,
                    is_soft_timeout = r.IsSoftTimeout == 1,
                    is_authoritative_timeout = r.IsAuthoritativeTimeout == 1,
                    is_rejected = r.IsRejected == 1,
                    is_capacity_overflow = r.IsCapacityOverflow,
                    encoded_inputs_valid = r.EncodedInputsValid,
                    ppo_valid_step = r.PpoValidStep == 1,
                    ppo_has_behavior_log_prob = r.PpoHasBehaviorLogProb == 1,
                    ppo_behavior_log_prob = r.PpoHasBehaviorLogProb == 1 ? (float?)r.PpoBehaviorLogProb : null,
                    ppo_has_value_estimate = r.PpoHasValueEstimate == 1,
                    ppo_value_estimate = r.PpoHasValueEstimate == 1 ? (float?)r.PpoValueEstimate : null,
                    ppo_reward = r.PpoReward,
                    ppo_done = r.PpoDone == 1,
                    ppo_truncated = r.PpoTruncated == 1,
                    ppo_next_obs_index = r.PpoNextObsIndex,
                    ppo_has_bootstrap_value = r.PpoHasBootstrapValue == 1,
                    ppo_bootstrap_value = r.PpoHasBootstrapValue == 1 ? (float?)r.PpoBootstrapValue : null,
                    terminal = r.Terminal,
                    outcome_code = r.OutcomeCode,
                    final_scores = r.FinalScores,
                    remaining_riichi_sticks = r.RemainingRiichiSticks,
                    seat_final_score = r.RoundTerminalScore,
                    seat_score_delta_norm = r.RoundScoreDeltaNorm,
                };
                writer.WriteLine(JsonSerializer.Serialize(meta, CompactJson));
            }
            writer.Flush();
            fs.Flush(flushToDisk: true);
        }

        string recordsSha;
        using (FileStream readRec = File.OpenRead(tmpRecords))
        {
            recordsSha = Convert.ToHexString(SHA256.HashData(readRec)).ToLowerInvariant();
        }
        File.Move(tmpRecords, absRecords, overwrite: false);

        string[] epIds = buf.Rows.Select(r => r.EpisodeId).Distinct(StringComparer.Ordinal).ToArray();
        string[] grpIds = buf.Rows.Select(r => r.GroupId).Distinct(StringComparer.Ordinal).ToArray();

        _writtenShards.Add(new ShardManifestEntry
        {
            ShardId = shardId,
            Split = buf.SplitName,
            NpzPath = relNpz,
            RecordsPath = relRecords,
            Sha256 = npzRes.NpzSha256,
            RecordsSha256 = recordsSha,
            ByteSize = npzRes.ByteSize,
            SampleCount = npzRes.SampleCount,
            BcEligibleCount = npzRes.BcEligibleCount,
            PpoValidCount = npzRes.PpoValidCount,
            EpisodeIds = epIds,
            GroupIds = grpIds,
        });

        buf.TotalSamples += npzRes.SampleCount;
        buf.TotalBcEligible += npzRes.BcEligibleCount;
        buf.TotalPpoValid += npzRes.PpoValidCount;
        buf.Rows.Clear();
    }

    private static bool IsMaskActive(ExportedSampleRow r)
    {
        if (r.SelectedIndex < 0) return false;
        return r.ActionHead == 0
            ? r.SelectedIndex < AiFeatureEncoder.OrdinaryMaxActions && r.Inputs.LegalActionMask[r.SelectedIndex] == 1.0f
            : r.SelectedIndex < AiFeatureEncoder.CheatTotalSlots && r.Inputs.CheatOptionMask[r.SelectedIndex] == 1.0f;
    }

    private static int MapDecisionStatusCode(
        string decisionStatus,
        bool authoritativeAccepted,
        bool isRejected,
        bool isFallback,
        bool isSoftTimeout,
        bool isAuthTimeout,
        bool isCapacityOverflow)
    {
        if (isAuthTimeout) return 5;
        if (isSoftTimeout) return 4;
        if (isCapacityOverflow) return 7;
        if (string.Equals(decisionStatus, "reconciled_sourceless_rejected", StringComparison.Ordinal)) return 2;
        if (string.Equals(decisionStatus, "reconciled_sourceless", StringComparison.Ordinal)) return 9;
        if (isRejected) return 2;
        if (isFallback) return 3;
        if (string.Equals(decisionStatus, "invalidated", StringComparison.Ordinal)) return 6;
        if (string.Equals(decisionStatus, "optional_skip", StringComparison.Ordinal)) return 1;
        if (string.Equals(decisionStatus, "pending", StringComparison.Ordinal) && !authoritativeAccepted) return 8;
        return authoritativeAccepted ? 0 : 2;
    }

    private static string ResolveFinalDecisionStatus(
        string initialStatus,
        bool authoritativeAccepted,
        bool isRejected,
        bool isFallback,
        bool isSoftTimeout,
        bool isAuthTimeout,
        bool isCapacityOverflow)
    {
        if (isAuthTimeout) return "authoritative_timeout";
        if (isSoftTimeout) return "soft_timeout";
        if (isCapacityOverflow) return "capacity_overflow_fallback";
        if (string.Equals(initialStatus, "reconciled_sourceless_rejected", StringComparison.Ordinal)) return "reconciled_sourceless_rejected";
        if (string.Equals(initialStatus, "reconciled_sourceless", StringComparison.Ordinal)) return "reconciled_sourceless";
        if (isRejected) return "rejected";
        if (isFallback) return "fallback";
        if (string.Equals(initialStatus, "invalidated", StringComparison.Ordinal)) return "invalidated";
        if (string.Equals(initialStatus, "optional_skip", StringComparison.Ordinal)) return "optional_skip";
        if (string.Equals(initialStatus, "pending", StringComparison.Ordinal) && !authoritativeAccepted) return "pending";
        return authoritativeAccepted ? "accepted" : "rejected";
    }

    private static AiEncodedInputsSnapshot CreateZeroInputs()
    {
        return new AiEncodedInputsSnapshot(
            new float[AiFeatureEncoder.BoardLength],
            new float[AiFeatureEncoder.LegalActionFeaturesLength],
            new float[AiFeatureEncoder.LegalActionMaskLength],
            new float[AiFeatureEncoder.CheatContextDim],
            new float[AiFeatureEncoder.StyleDim],
            new float[AiFeatureEncoder.CheatOptionFeaturesLength],
            new float[AiFeatureEncoder.CheatOptionMaskLength]);
    }

    private static string BuildSha256Manifest(string root, string manifestPath)
    {
        var sb = new StringBuilder();
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => !string.Equals(p, manifestPath, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (string file in files)
        {
            using FileStream stream = File.OpenRead(file);
            byte[] hash = SHA256.HashData(stream);
            string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            sb.Append(Convert.ToHexString(hash).ToLowerInvariant()).Append("  ").Append(rel).Append('\n');
        }
        return sb.ToString();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!_finalized && Directory.Exists(_stagingDir))
        {
            try { Directory.Delete(_stagingDir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        _outputLock.Dispose();
        try { File.Delete(_lockPath); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

internal sealed record PpoSidecarPublishArtifact(
    string SidecarPath,
    string SidecarSha256);

internal sealed record DatasetPublishResult(
    string OutputDirectory,
    string ManifestPath,
    string Sha256ManifestPath,
    int TotalEpisodes,
    int TotalSamples,
    int BcEligibleSamples,
    int PpoValidSteps,
    int RejectedSamples,
    int FallbackSamples,
    int SoftTimeoutSamples,
    int AuthoritativeTimeoutSamples,
    int ReplayedDeduplicatedCount,
    int ShardCount,
    PpoSidecarPublishArtifact? PpoSidecar = null);
