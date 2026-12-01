using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Mahjong.Ai;
using Mahjong.LocalHost;

namespace CheatAiBatchRunner;

internal sealed class ExportedSampleRow
{
    public required AiEncodedInputsSnapshot Inputs { get; init; }
    public required bool EncodedInputsValid { get; init; }
    public required byte WindowKind { get; init; }
    public required byte ActionHead { get; init; }
    public required int SelectedIndex { get; init; }
    public required int BcLabelIndex { get; init; }
    public required byte BcEligible { get; init; }
    public required byte AuthoritativeAccepted { get; init; }
    public required byte IsRejected { get; init; }
    public required byte IsFallback { get; init; }
    public required byte IsSoftTimeout { get; init; }
    public required byte IsAuthoritativeTimeout { get; init; }
    public required byte IsReplayed { get; init; }
    public required int DecisionStatusCode { get; init; }
    public required float RoundTerminalScore { get; init; }
    public required float RoundScoreDeltaNorm { get; init; }
    public required byte HasTerminalSettlement { get; init; }
    public required int CheatCost { get; init; }
    public required byte PpoHasBehaviorLogProb { get; init; }
    public required float PpoBehaviorLogProb { get; init; }
    public required byte PpoHasValueEstimate { get; init; }
    public required float PpoValueEstimate { get; init; }
    public float PpoReward { get; set; }
    public byte PpoDone { get; set; }
    public byte PpoTruncated { get; set; }
    public int PpoNextObsIndex { get; set; } = -1;
    public float PpoBootstrapValue { get; set; }
    public byte PpoHasBootstrapValue { get; set; }
    public byte PpoValidStep { get; set; }
    public required int StepIndexInSeatEpisode { get; init; }
    public required int EpisodeLocalId { get; init; }
    public required byte Seat { get; init; }

    // Offline-only metadata (written to <shard>.records.jsonl, NEVER inside tensor arrays).
    public required string SampleUid { get; init; }
    public required string EpisodeId { get; init; }
    public required string GroupId { get; init; }
    public required string Split { get; init; }
    public required string Provenance { get; init; }
    public required string PairId { get; init; }
    public required int RotationIndex { get; init; }
    public required string Leg { get; init; }
    public required string BaseSeedHex { get; init; }
    public required string SeatSeedHex { get; init; }
    public required string SessionId { get; init; }
    public required string RoundId { get; init; }
    public required string Phase { get; init; }
    public required string DecisionId { get; init; }
    public required string OfferId { get; init; }
    public required string WindowId { get; init; }
    public required string RequestId { get; init; }
    public required string WindowKey { get; init; }
    public required long StateVersion { get; init; }
    public long? AuthoritativeStateVersionAfter { get; init; }
    public long? EventSeq { get; init; }
    public required long ControlEpoch { get; init; }
    public required long RecoveryGeneration { get; init; }
    public required string ProfileId { get; init; }
    public required string StrategyId { get; init; }
    public required string PolicyKind { get; init; }
    public required string TeacherOrModelVersion { get; init; }
    public required int LegalOptionCount { get; init; }
    public required string SelectedOptionId { get; init; }
    public required string SelectedCapabilityId { get; init; }
    public required string DecisionStatus { get; init; }
    public required string ReceiptStatus { get; init; }
    public required string ReasonCode { get; init; }
    public required string FallbackReasonCode { get; init; }
    public required bool IsCapacityOverflow { get; init; }
    public required int ReplayDedupCount { get; init; }
    public required bool Terminal { get; init; }
    public required string OutcomeCode { get; init; }
    public required long[] FinalScores { get; init; }
    public required int RemainingRiichiSticks { get; init; }
}

internal static class NpzShardWriter
{
    public const string ShardFormatVersion = "mahjong-ai-npz-shard-v1";
    private static readonly byte[] NpyMagic = { 0x93, (byte)'N', (byte)'U', (byte)'M', (byte)'P', (byte)'Y', 1, 0 };

    public sealed record ShardWriteResult(
        string NpzSha256,
        long ByteSize,
        int SampleCount,
        int BcEligibleCount,
        int PpoValidCount,
        Dictionary<string, string> EntrySha256);

    public static ShardWriteResult WriteShardAtomic(
        string finalNpzPath,
        IReadOnlyList<ExportedSampleRow> rows,
        string rulesetVersion,
        int rulesetVersionNumber = 1)
    {
        if (string.IsNullOrWhiteSpace(finalNpzPath))
            throw new ArgumentException("Shard path cannot be empty.", nameof(finalNpzPath));
        if (rows == null || rows.Count == 0)
            throw new ArgumentException("Shard must contain at least one sample.", nameof(rows));

        string directory = Path.GetDirectoryName(finalNpzPath) ?? Directory.GetCurrentDirectory();
        Directory.CreateDirectory(directory);
        string tmpPath = finalNpzPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);

        try
        {
            int n = rows.Count;
            var entryHashes = new Dictionary<string, string>(StringComparer.Ordinal);
            int bcCount = 0;
            int ppoCount = 0;
            for (int i = 0; i < n; i++)
            {
                if (rows[i].BcEligible == 1) bcCount++;
                if (rows[i].PpoValidStep == 1) ppoCount++;
            }

            using (var fileStream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
            {
                using (var zip = new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    // 1. Seven M2-01 input tensors (exact names, shapes, C-contiguous LE float32).
                    entryHashes["board_features.npy"] = WriteFloatTensorEntry(
                        zip, "board_features.npy",
                        new[] { n, AiFeatureEncoder.BoardChannels, AiFeatureEncoder.TileTypes },
                        rows, r => r.Inputs.BoardFeatures, AiFeatureEncoder.BoardLength);

                    entryHashes["legal_action_features.npy"] = WriteFloatTensorEntry(
                        zip, "legal_action_features.npy",
                        new[] { n, AiFeatureEncoder.OrdinaryMaxActions, AiFeatureEncoder.OrdinaryFeatureDim },
                        rows, r => r.Inputs.LegalActionFeatures, AiFeatureEncoder.LegalActionFeaturesLength);

                    entryHashes["legal_action_mask.npy"] = WriteFloatTensorEntry(
                        zip, "legal_action_mask.npy",
                        new[] { n, AiFeatureEncoder.OrdinaryMaxActions },
                        rows, r => r.Inputs.LegalActionMask, AiFeatureEncoder.LegalActionMaskLength);

                    entryHashes["cheat_context.npy"] = WriteFloatTensorEntry(
                        zip, "cheat_context.npy",
                        new[] { n, AiFeatureEncoder.CheatContextDim },
                        rows, r => r.Inputs.CheatContext, AiFeatureEncoder.CheatContextDim);

                    entryHashes["character_style.npy"] = WriteFloatTensorEntry(
                        zip, "character_style.npy",
                        new[] { n, AiFeatureEncoder.StyleDim },
                        rows, r => r.Inputs.CharacterStyle, AiFeatureEncoder.StyleDim);

                    entryHashes["cheat_option_features.npy"] = WriteFloatTensorEntry(
                        zip, "cheat_option_features.npy",
                        new[] { n, AiFeatureEncoder.CheatTotalSlots, AiFeatureEncoder.CheatFeatureDim },
                        rows, r => r.Inputs.CheatOptionFeatures, AiFeatureEncoder.CheatOptionFeaturesLength);

                    entryHashes["cheat_option_mask.npy"] = WriteFloatTensorEntry(
                        zip, "cheat_option_mask.npy",
                        new[] { n, AiFeatureEncoder.CheatTotalSlots },
                        rows, r => r.Inputs.CheatOptionMask, AiFeatureEncoder.CheatOptionMaskLength);

                    // 2. Decision, label, and authority outcome arrays.
                    entryHashes["encoded_inputs_valid.npy"] = WriteByteArrayEntry(zip, "encoded_inputs_valid.npy", rows, r => r.EncodedInputsValid ? (byte)1 : (byte)0);
                    entryHashes["window_kind.npy"] = WriteByteArrayEntry(zip, "window_kind.npy", rows, r => r.WindowKind);
                    entryHashes["action_head.npy"] = WriteByteArrayEntry(zip, "action_head.npy", rows, r => r.ActionHead);
                    entryHashes["selected_index.npy"] = WriteInt32ArrayEntry(zip, "selected_index.npy", rows, r => r.SelectedIndex);
                    entryHashes["bc_label_index.npy"] = WriteInt32ArrayEntry(zip, "bc_label_index.npy", rows, r => r.BcLabelIndex);
                    entryHashes["bc_eligible.npy"] = WriteByteArrayEntry(zip, "bc_eligible.npy", rows, r => r.BcEligible);
                    entryHashes["authoritative_accepted.npy"] = WriteByteArrayEntry(zip, "authoritative_accepted.npy", rows, r => r.AuthoritativeAccepted);
                    entryHashes["is_rejected.npy"] = WriteByteArrayEntry(zip, "is_rejected.npy", rows, r => r.IsRejected);
                    entryHashes["is_fallback.npy"] = WriteByteArrayEntry(zip, "is_fallback.npy", rows, r => r.IsFallback);
                    entryHashes["is_soft_timeout.npy"] = WriteByteArrayEntry(zip, "is_soft_timeout.npy", rows, r => r.IsSoftTimeout);
                    entryHashes["is_authoritative_timeout.npy"] = WriteByteArrayEntry(zip, "is_authoritative_timeout.npy", rows, r => r.IsAuthoritativeTimeout);
                    entryHashes["is_replayed.npy"] = WriteByteArrayEntry(zip, "is_replayed.npy", rows, r => r.IsReplayed);
                    entryHashes["decision_status_code.npy"] = WriteInt32ArrayEntry(zip, "decision_status_code.npy", rows, r => r.DecisionStatusCode);

                    // 3. Settlement & reward arrays.
                    entryHashes["round_terminal_score.npy"] = WriteFloatScalarArrayEntry(zip, "round_terminal_score.npy", rows, r => r.RoundTerminalScore);
                    entryHashes["round_score_delta_norm.npy"] = WriteFloatScalarArrayEntry(zip, "round_score_delta_norm.npy", rows, r => r.RoundScoreDeltaNorm);
                    entryHashes["has_terminal_settlement.npy"] = WriteByteArrayEntry(zip, "has_terminal_settlement.npy", rows, r => r.HasTerminalSettlement);
                    entryHashes["cheat_cost.npy"] = WriteInt32ArrayEntry(zip, "cheat_cost.npy", rows, r => r.CheatCost);

                    // 4. PPO trajectory arrays.
                    entryHashes["ppo_has_behavior_log_prob.npy"] = WriteByteArrayEntry(zip, "ppo_has_behavior_log_prob.npy", rows, r => r.PpoHasBehaviorLogProb);
                    entryHashes["ppo_behavior_log_prob.npy"] = WriteFloatScalarArrayEntry(zip, "ppo_behavior_log_prob.npy", rows, r => r.PpoBehaviorLogProb);
                    entryHashes["ppo_has_value_estimate.npy"] = WriteByteArrayEntry(zip, "ppo_has_value_estimate.npy", rows, r => r.PpoHasValueEstimate);
                    entryHashes["ppo_value_estimate.npy"] = WriteFloatScalarArrayEntry(zip, "ppo_value_estimate.npy", rows, r => r.PpoValueEstimate);
                    entryHashes["ppo_reward.npy"] = WriteFloatScalarArrayEntry(zip, "ppo_reward.npy", rows, r => r.PpoReward);
                    entryHashes["ppo_done.npy"] = WriteByteArrayEntry(zip, "ppo_done.npy", rows, r => r.PpoDone);
                    entryHashes["ppo_truncated.npy"] = WriteByteArrayEntry(zip, "ppo_truncated.npy", rows, r => r.PpoTruncated);
                    entryHashes["ppo_next_obs_index.npy"] = WriteInt32ArrayEntry(zip, "ppo_next_obs_index.npy", rows, r => r.PpoNextObsIndex);
                    entryHashes["ppo_bootstrap_value.npy"] = WriteFloatScalarArrayEntry(zip, "ppo_bootstrap_value.npy", rows, r => r.PpoBootstrapValue);
                    entryHashes["ppo_has_bootstrap_value.npy"] = WriteByteArrayEntry(zip, "ppo_has_bootstrap_value.npy", rows, r => r.PpoHasBootstrapValue);
                    entryHashes["ppo_valid_step.npy"] = WriteByteArrayEntry(zip, "ppo_valid_step.npy", rows, r => r.PpoValidStep);

                    // 5. Episode / seat indexing.
                    entryHashes["step_index_in_seat_episode.npy"] = WriteInt32ArrayEntry(zip, "step_index_in_seat_episode.npy", rows, r => r.StepIndexInSeatEpisode);
                    entryHashes["episode_local_id.npy"] = WriteInt32ArrayEntry(zip, "episode_local_id.npy", rows, r => r.EpisodeLocalId);
                    entryHashes["seat.npy"] = WriteByteArrayEntry(zip, "seat.npy", rows, r => r.Seat);

                    // 6. Final write-boundary commit marker inside archive.
                    var commitObj = new
                    {
                        format_version = ShardFormatVersion,
                        write_status = "committed",
                        schema_version = AiFeatureEncoder.SchemaVersion,
                        layout_version = AiFeatureEncoder.LayoutVersion,
                        feature_version = AiFeatureEncoder.FeatureVersion,
                        capability_contract_version = AiFeatureEncoder.CapabilityContractVersion,
                        ruleset_version = rulesetVersion,
                        ruleset_version_number = rulesetVersionNumber,
                        sample_count = n,
                        bc_eligible_count = bcCount,
                        ppo_valid_count = ppoCount,
                        entry_sha256 = entryHashes,
                    };
                    byte[] commitBytes = JsonSerializer.SerializeToUtf8Bytes(commitObj, new JsonSerializerOptions { WriteIndented = true });
                    ZipArchiveEntry commitEntry = zip.CreateEntry("_shard_commit.json", CompressionLevel.Optimal);
                    using (Stream commitStream = commitEntry.Open())
                    {
                        commitStream.Write(commitBytes, 0, commitBytes.Length);
                    }
                }

                fileStream.Flush(flushToDisk: true);
            }

            long byteSize = new FileInfo(tmpPath).Length;
            string npzSha256;
            using (FileStream readBack = File.OpenRead(tmpPath))
            {
                npzSha256 = Convert.ToHexString(SHA256.HashData(readBack)).ToLowerInvariant();
            }

            File.Move(tmpPath, finalNpzPath, overwrite: false);
            return new ShardWriteResult(npzSha256, byteSize, rows.Count, bcCount, ppoCount, entryHashes);
        }
        catch
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    private static byte[] BuildNpyHeader(string descr, int[] shape)
    {
        string shapeStr = shape.Length == 1
            ? "(" + shape[0].ToString(CultureInfo.InvariantCulture) + ",)"
            : "(" + string.Join(", ", shape.Select(d => d.ToString(CultureInfo.InvariantCulture))) + ")";
        string dict = "{'descr': '" + descr + "', 'fortran_order': False, 'shape': " + shapeStr + ", }";
        int unpadded = NpyMagic.Length + 2 + dict.Length + 1;
        int pad = (64 - (unpadded % 64)) % 64;
        int totalHeaderLen = dict.Length + pad + 1;
        if (totalHeaderLen > ushort.MaxValue)
            throw new InvalidOperationException("NPY header length exceeds v1.0 limit.");

        byte[] header = new byte[NpyMagic.Length + 2 + totalHeaderLen];
        Buffer.BlockCopy(NpyMagic, 0, header, 0, NpyMagic.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(NpyMagic.Length, 2), (ushort)totalHeaderLen);
        int pos = NpyMagic.Length + 2;
        Encoding.ASCII.GetBytes(dict, header.AsSpan(pos, dict.Length));
        pos += dict.Length;
        for (int i = 0; i < pad; i++)
        {
            header[pos++] = (byte)' ';
        }
        header[pos] = (byte)'\n';
        return header;
    }

    private static string WriteFloatTensorEntry(
        ZipArchive zip,
        string entryName,
        int[] shape,
        IReadOnlyList<ExportedSampleRow> rows,
        Func<ExportedSampleRow, float[]> selector,
        int expectedPerSampleFloats)
    {
        byte[] header = BuildNpyHeader("<f4", shape);
        int rowBytes = expectedPerSampleFloats * 4;
        byte[] rowBuf = new byte[rowBytes];

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using (Stream s = entry.Open())
        {
            s.Write(header, 0, header.Length);
            hasher.AppendData(header);

            for (int r = 0; r < rows.Count; r++)
            {
                float[] arr = selector(rows[r]);
                if (arr.Length != expectedPerSampleFloats)
                    throw new InvalidOperationException($"{entryName} row {r} length {arr.Length} != {expectedPerSampleFloats}.");
                for (int i = 0; i < arr.Length; i++)
                {
                    float val = arr[i];
                    if (float.IsNaN(val) || float.IsInfinity(val))
                        throw new InvalidOperationException($"Non-finite float detected in {entryName} at row {r}, index {i}.");
                    if (val == 0.0f) val = 0.0f; // Canonicalize -0.0f to +0.0f
                    BinaryPrimitives.WriteSingleLittleEndian(rowBuf.AsSpan(i * 4, 4), val);
                }

                s.Write(rowBuf, 0, rowBytes);
                hasher.AppendData(rowBuf);
            }
        }

        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }

    private static string WriteFloatScalarArrayEntry(
        ZipArchive zip,
        string entryName,
        IReadOnlyList<ExportedSampleRow> rows,
        Func<ExportedSampleRow, float> selector)
    {
        byte[] header = BuildNpyHeader("<f4", new[] { rows.Count });
        byte[] payload = new byte[rows.Count * 4];
        for (int r = 0; r < rows.Count; r++)
        {
            float val = selector(rows[r]);
            if (float.IsNaN(val) || float.IsInfinity(val))
                throw new InvalidOperationException($"Non-finite float detected in {entryName} at row {r}.");
            if (val == 0.0f) val = 0.0f;
            BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(r * 4, 4), val);
        }

        return WriteEntryWithBytes(zip, entryName, header, payload);
    }

    private static string WriteInt32ArrayEntry(
        ZipArchive zip,
        string entryName,
        IReadOnlyList<ExportedSampleRow> rows,
        Func<ExportedSampleRow, int> selector)
    {
        byte[] header = BuildNpyHeader("<i4", new[] { rows.Count });
        byte[] payload = new byte[rows.Count * 4];
        for (int r = 0; r < rows.Count; r++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(r * 4, 4), selector(rows[r]));
        }

        return WriteEntryWithBytes(zip, entryName, header, payload);
    }

    private static string WriteByteArrayEntry(
        ZipArchive zip,
        string entryName,
        IReadOnlyList<ExportedSampleRow> rows,
        Func<ExportedSampleRow, byte> selector)
    {
        byte[] header = BuildNpyHeader("|u1", new[] { rows.Count });
        byte[] payload = new byte[rows.Count];
        for (int r = 0; r < rows.Count; r++)
        {
            payload[r] = selector(rows[r]);
        }

        return WriteEntryWithBytes(zip, entryName, header, payload);
    }

    private static string WriteEntryWithBytes(ZipArchive zip, string entryName, byte[] header, byte[] payload)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        ZipArchiveEntry entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using (Stream s = entry.Open())
        {
            s.Write(header, 0, header.Length);
            s.Write(payload, 0, payload.Length);
        }

        hasher.AppendData(header);
        hasher.AppendData(payload);
        return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
    }
}
