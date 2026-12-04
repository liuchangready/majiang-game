using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;

namespace CheatAiBatchRunner;

internal static class OnnxPreflightRunner
{
    private const float MaskedLogitValue = -1000.0f;
    private const float ReferenceTolerance = 1e-4f;

    private sealed class ControllableMonotonicClock : IMonotonicClockWaiter
    {
        private readonly object _gate = new object();
        private readonly List<(long Target, TaskCompletionSource<bool> Tcs)> _waiters = new();
        private long _monotonicMillis;
        private long _utcMillis = 1_700_000_000_000L;

        public ControllableMonotonicClock(long initialMonotonicMillis = 1_000L)
        {
            _monotonicMillis = initialMonotonicMillis;
        }

        public long MonotonicMillis { get { lock (_gate) return _monotonicMillis; } }
        public long UtcNowMs { get { lock (_gate) return _utcMillis; } }

        public void Advance(long deltaMs)
        {
            List<TaskCompletionSource<bool>> due = new();
            lock (_gate)
            {
                _monotonicMillis += deltaMs;
                _utcMillis += deltaMs;
                for (int i = _waiters.Count - 1; i >= 0; i--)
                {
                    if (_monotonicMillis >= _waiters[i].Target)
                    {
                        due.Add(_waiters[i].Tcs);
                        _waiters.RemoveAt(i);
                    }
                }
            }
            for (int i = 0; i < due.Count; i++) due[i].TrySetResult(true);
        }

        public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
        {
            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                if (_monotonicMillis >= targetMonotonicMillis) return Task.CompletedTask;
                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((targetMonotonicMillis, tcs));
            }
            if (!cancellationToken.CanBeCanceled) return tcs.Task;
            return WaitWithCancelAsync(tcs, cancellationToken);
        }

        private async Task WaitWithCancelAsync(TaskCompletionSource<bool> tcs, CancellationToken ct)
        {
            using (ct.Register(() =>
            {
                lock (_gate)
                {
                    for (int i = _waiters.Count - 1; i >= 0; i--)
                    {
                        if (ReferenceEquals(_waiters[i].Tcs, tcs)) _waiters.RemoveAt(i);
                    }
                }
                tcs.TrySetCanceled(ct);
            }))
            {
                await tcs.Task.ConfigureAwait(false);
            }
        }
    }

    private sealed class DelayedWrapperSession : IModelInferenceSession
    {
        private readonly OnnxRuntimeModelInferenceSession _inner;
        private readonly TaskCompletionSource<bool> _entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public DelayedWrapperSession(OnnxRuntimeModelInferenceSession inner) => _inner = inner;

        public string ModelVersion => _inner.ModelVersion;
        public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
        public Task Entered => _entered.Task;
        public void Release() => _release.TrySetResult(true);
        public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

        public async Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            _entered.TrySetResult(true);
            await _release.Task.ConfigureAwait(false);
            // Pass CancellationToken.None to inner ORT so we exercise real post-soft-timeout RunAsync completion
            // and verify AiInferenceScheduler discards the late result and checks cancelHandle termination.
            return await _inner.RunAsync(buffers, cancelHandle, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private sealed class ExpectedOriginalAction
    {
        public required string Kind { get; init; }
        public string? KanKind { get; init; }
        public string? AbortiveDraw { get; init; }
        public int? Tile { get; init; }
        public string? OptionId { get; init; }
        public int? Seat { get; init; }
        public required int[] Tiles { get; init; }
        public bool HasTile { get; init; }
        public bool HasOptionId { get; init; }
        public bool HasKanKind { get; init; }
        public bool HasAbortiveDraw { get; init; }
        public bool HasTiles { get; init; }

        public static ExpectedOriginalAction FromCompleteCandidate(LegalActionOption candidate, BasicAiContext? basicContext)
        {
            BasicCandidateFacts? candidateFacts = null;
            if (basicContext != null && basicContext.TryGetFacts(candidate, out BasicCandidateFacts facts)) candidateFacts = facts;
            return new ExpectedOriginalAction
            {
                Kind = candidate.Kind.ToString(),
                Seat = candidate.Seat,
                Tile = candidate.Tile?.Value,
                OptionId = candidate.OptionId,
                Tiles = candidate.Tiles.Select(t => t.Value).ToArray(),
                HasTile = true,
                HasOptionId = true,
                HasTiles = true,
                KanKind = candidateFacts?.KanKind?.ToString(),
                AbortiveDraw = candidateFacts?.AbortiveDraw?.ToString(),
                HasKanKind = candidate.Kind == LegalActionKind.Kan && candidateFacts?.KanKind.HasValue == true,
                HasAbortiveDraw = candidate.Kind == LegalActionKind.Other && candidateFacts != null,
            };
        }
    }

    private sealed class SampleCaseData
    {
        public required string SampleId { get; init; }
        public required bool SkipModelInference { get; init; }
        public required bool IsOrdinary { get; init; }
        public AiObservation? Observation { get; init; }
        public required int ViewerSeat { get; init; }
        public AiCheatOpportunity? Opportunity { get; init; }
        public ScoredCheatVisibleContext? CheatVisibleContext { get; init; }
        public int SpentThisRound { get; init; }
        public AiEncodingTableContext? EncodingContext { get; init; }
        public AiCheatPolicy? CheatPolicy { get; init; }
        public required CharacterStyle Style { get; init; }
        public required AiEncodedBuffers EncodedBuffers { get; init; }
        public required int ExpectedOrdSlot { get; init; }
        public required int ExpectedCheatSlot { get; init; }
        public int? FrozenSelectedIndex { get; init; }
        public string? FrozenSelectedOptionId { get; init; }
        public ExpectedOriginalAction? FrozenAction { get; init; }
        public required float[] RefOrdLogits { get; init; }
        public required float[] RefCheatLogits { get; init; }
        public required float[] RefValue { get; init; }
        public ExpectedOriginalAction? ExpectedAction { get; init; }
        public string? ExpectedSelectedOptionId { get; init; }
        public ExpectedOriginalAction? ReferenceSelectedAction { get; init; }
        public int? ReferenceOrdinaryArgmaxSlot { get; init; }
        public int? ReferenceCheatArgmaxSlot { get; init; }
    }

    public static async Task<int> RunAsync(
        string outputDirectory,
        string? modelDirArg,
        string? samplesPathArg,
        int iterations)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            Console.Error.WriteLine("ERROR: --preflight-onnx requires --output <DIR>.");
            return 2;
        }

        string outDir = Path.GetFullPath(outputDirectory);
        if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
        {
            Console.Error.WriteLine("ERROR: Refusing to overwrite non-empty output directory: " + outDir);
            return 2;
        }

        string repoRoot = ResolveRepoRoot();
        string modelDir = string.IsNullOrWhiteSpace(modelDirArg)
            ? Path.Combine(repoRoot, "tests", "ai-model-preflight-v1")
            : Path.GetFullPath(modelDirArg);
        string samplesPath = string.IsNullOrWhiteSpace(samplesPathArg)
            ? Path.Combine(repoRoot, "tests", "ai-tensor-contract-v1", "samples.v1.json")
            : Path.GetFullPath(samplesPathArg);

        string manifestPath = Path.Combine(modelDir, "model_manifest.v1.json");
        if (!File.Exists(manifestPath) || !File.Exists(samplesPath))
        {
            Console.Error.WriteLine($"ERROR: Required preflight input missing. modelDir={modelDir} samplesPath={samplesPath}");
            return 2;
        }

        using JsonDocument manifestDoc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
        JsonElement manifestRoot = manifestDoc.RootElement;
        JsonElement contractEl = manifestRoot.GetProperty("contract");
        string? manifestSchemaVer = contractEl.GetProperty("schema_version").GetString();
        int manifestLayoutVer = contractEl.GetProperty("layout_version").GetInt32();
        int manifestFeatureVer = contractEl.GetProperty("feature_version").GetInt32();
        int manifestCapVer = contractEl.GetProperty("capability_contract_version").GetInt32();
        if (!string.Equals(manifestSchemaVer, AiFeatureEncoder.SchemaVersion, StringComparison.Ordinal) ||
            manifestLayoutVer != AiFeatureEncoder.LayoutVersion ||
            manifestFeatureVer != AiFeatureEncoder.FeatureVersion ||
            manifestCapVer != AiFeatureEncoder.CapabilityContractVersion)
        {
            Console.Error.WriteLine(
                $"ERROR: Model manifest contract mismatch: schema={manifestSchemaVer}, layout={manifestLayoutVer}, " +
                $"feature={manifestFeatureVer}, capability={manifestCapVer}");
            return 1;
        }

        string? purpose = manifestRoot.TryGetProperty("purpose", out JsonElement purposeEl) && purposeEl.ValueKind == JsonValueKind.String
            ? purposeEl.GetString()
            : null;
        bool hasRulesetStr = contractEl.TryGetProperty("ruleset_version", out JsonElement rulesetStrEl);
        bool hasRulesetNum = contractEl.TryGetProperty("ruleset_version_number", out JsonElement rulesetNumEl);
        if (hasRulesetStr != hasRulesetNum)
        {
            Console.Error.WriteLine(
                $"ERROR: Model manifest contract partial ruleset version fields " +
                $"(ruleset_version present={hasRulesetStr}, ruleset_version_number present={hasRulesetNum}).");
            return 1;
        }
        if (!hasRulesetStr && !hasRulesetNum)
        {
            bool isLegacyM205Preflight = string.Equals(purpose, "preflight_random_weights_only", StringComparison.Ordinal) &&
                                         !manifestRoot.TryGetProperty("source_checkpoint", out _);
            if (!isLegacyM205Preflight)
            {
                Console.Error.WriteLine(
                    $"ERROR: Model manifest contract missing required ruleset_version and ruleset_version_number " +
                    $"for purpose='{purpose ?? "<missing>"}'.");
                return 1;
            }
        }
        else
        {
            string? rulesetStr = rulesetStrEl.ValueKind == JsonValueKind.String ? rulesetStrEl.GetString() : null;
            int? rulesetNum = rulesetNumEl.ValueKind == JsonValueKind.Number && rulesetNumEl.TryGetInt32(out int parsedRs)
                ? parsedRs
                : null;
            if (!string.Equals(rulesetStr, "v5-riichi-standard-1", StringComparison.Ordinal) ||
                rulesetNum != (int)ProtocolConstants.RulesetVersion)
            {
                Console.Error.WriteLine(
                    $"ERROR: Model manifest contract ruleset version mismatch: ruleset_version='{rulesetStr ?? "<invalid>"}', " +
                    $"ruleset_version_number='{rulesetNumEl}' (expected 'v5-riichi-standard-1' / {ProtocolConstants.RulesetVersion}).");
                return 1;
            }
        }

        string? modelVersion = manifestRoot.GetProperty("model_id").GetString();
        if (string.IsNullOrWhiteSpace(modelVersion))
        {
            Console.Error.WriteLine("ERROR: Model manifest missing non-empty model_id.");
            return 1;
        }

        JsonElement onnxArtifactEl = manifestRoot.GetProperty("onnx_artifact");
        string? onnxFileName = onnxArtifactEl.TryGetProperty("file", out JsonElement onnxFileEl) && onnxFileEl.ValueKind == JsonValueKind.String
            ? onnxFileEl.GetString()
            : "mahjong_preflight_v1.onnx";
        if (string.IsNullOrWhiteSpace(onnxFileName) ||
            Path.IsPathRooted(onnxFileName) ||
            !string.Equals(Path.GetFileName(onnxFileName), onnxFileName, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"ERROR: Unsafe or invalid onnx_artifact.file in manifest: {onnxFileName}");
            return 1;
        }

        JsonElement refOutputsEl = manifestRoot.GetProperty("reference_outputs");
        string? refFileName = refOutputsEl.TryGetProperty("file", out JsonElement refFileEl) && refFileEl.ValueKind == JsonValueKind.String
            ? refFileEl.GetString()
            : "reference_outputs.v1.json";
        if (string.IsNullOrWhiteSpace(refFileName) ||
            Path.IsPathRooted(refFileName) ||
            !string.Equals(Path.GetFileName(refFileName), refFileName, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"ERROR: Unsafe or invalid reference_outputs.file in manifest: {refFileName}");
            return 1;
        }

        string onnxPath = Path.Combine(modelDir, onnxFileName);
        string refPath = Path.Combine(modelDir, refFileName);
        if (!File.Exists(onnxPath) || !File.Exists(refPath))
        {
            Console.Error.WriteLine($"ERROR: Required preflight model/reference file missing. onnxPath={onnxPath} refPath={refPath}");
            return 2;
        }

        using JsonDocument samplesDoc = JsonDocument.Parse(File.ReadAllText(samplesPath, Encoding.UTF8));
        using JsonDocument refDoc = JsonDocument.Parse(File.ReadAllText(refPath, Encoding.UTF8));

        string expectedOnnxSha = onnxArtifactEl.GetProperty("sha256").GetString()!;
        string actualOnnxSha = Sha256File(onnxPath);
        if (!string.Equals(expectedOnnxSha, actualOnnxSha, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ERROR: ONNX SHA-256 mismatch: expected={expectedOnnxSha} actual={actualOnnxSha}");
            return 1;
        }

        string expectedSamplesSha = contractEl.GetProperty("samples_sha256").GetString()!;
        string actualSamplesSha = Sha256File(samplesPath);
        if (!string.Equals(expectedSamplesSha, actualSamplesSha, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ERROR: samples.v1.json SHA-256 mismatch: expected={expectedSamplesSha} actual={actualSamplesSha}");
            return 1;
        }

        string expectedRefSha = refOutputsEl.GetProperty("sha256").GetString()!;
        string actualRefSha = Sha256File(refPath);
        if (!string.Equals(expectedRefSha, actualRefSha, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ERROR: reference_outputs SHA-256 mismatch: expected={expectedRefSha} actual={actualRefSha}");
            return 1;
        }

        JsonElement refRoot = refDoc.RootElement;
        string? refModelId = refRoot.GetProperty("model_id").GetString();
        string? refModelSha = refRoot.GetProperty("model_sha256").GetString();
        string? refSamplesSha = refRoot.GetProperty("samples_sha256").GetString();
        if (!string.Equals(refModelId, modelVersion, StringComparison.Ordinal))
        {
            Console.Error.WriteLine($"ERROR: Reference model_id mismatch: manifest={modelVersion}, reference={refModelId}");
            return 1;
        }
        if (!string.Equals(refModelSha, actualOnnxSha, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ERROR: Reference model_sha256 mismatch: reference={refModelSha}, actual={actualOnnxSha}");
            return 1;
        }
        if (!string.Equals(refSamplesSha, actualSamplesSha, StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"ERROR: Reference samples_sha256 mismatch: reference={refSamplesSha}, actual={actualSamplesSha}");
            return 1;
        }

        // 1. Load ONNX Runtime CPU session (IntraOpNumThreads=1, InterOpNumThreads=1)
        using var session = new OnnxRuntimeModelInferenceSession(
            onnxPath,
            modelVersion: modelVersion,
            intraOpNumThreads: 1,
            interOpNumThreads: 1);

        // Verify Mahjong.Ai remains pure managed with zero ONNX Runtime reference.
        bool mahjongAiClean = !typeof(AiFeatureEncoder).Assembly.GetReferencedAssemblies()
            .Any(a => a.Name != null && a.Name.Contains("OnnxRuntime", StringComparison.OrdinalIgnoreCase));
        if (!mahjongAiClean)
        {
            Console.Error.WriteLine("ERROR: Mahjong.Ai assembly must remain pure managed without OnnxRuntime dependency.");
            return 1;
        }

        // 2. Re-encode all 14 samples from samples.v1.json & pair with reference outputs
        var refById = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (JsonElement r in refDoc.RootElement.GetProperty("samples").EnumerateArray())
        {
            refById[r.GetProperty("sample_id").GetString()!] = r;
        }

        var cases = new List<SampleCaseData>();
        foreach (JsonElement sample in samplesDoc.RootElement.GetProperty("samples").EnumerateArray())
        {
            string sid = sample.GetProperty("sample_id").GetString()!;
            JsonElement vis = sample.GetProperty("visible_input");
            JsonElement expDec = sample.GetProperty("expected_decode_and_fallback");
            JsonElement expTensors = sample.GetProperty("expected_tensors");
            bool skipInf = expDec.TryGetProperty("skip_model_inference", out JsonElement sk) && sk.GetBoolean();
            bool isOrdinary = string.Equals(expDec.GetProperty("head").GetString(), "ordinary", StringComparison.Ordinal);

            var buffers = new AiEncodedBuffers();
            AiFeatureEncodingResult encRes;
            AiObservation? obs = null;
            AiCheatOpportunity? opp = null;
            ScoredCheatVisibleContext? visCtx = null;
            int spent = 0;
            AiEncodingTableContext? encCtx = null;
            AiCheatPolicy? policy = null;
            CharacterStyle style;

            if (isOrdinary)
            {
                (obs, encCtx, style) = ContractSamplesAndPpoFixtureExporter.BuildOrdinaryInput(sample, vis);
                AiTensorContractVersion expectedVer = string.Equals(sid, "S11_version_and_capability_incompatibility", StringComparison.Ordinal)
                    ? new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1)
                    : AiTensorContractVersion.Current;
                encRes = AiFeatureEncoder.EncodeOrdinary(obs, buffers.AsInputSpans(), encCtx, style, expectedVer);
            }
            else
            {
                (opp, visCtx, spent, encCtx, policy, style) = ContractSamplesAndPpoFixtureExporter.BuildCheatInput(sample, vis);
                AiTensorContractVersion expectedVer = string.Equals(sid, "S11_version_and_capability_incompatibility", StringComparison.Ordinal)
                    ? new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1)
                    : AiTensorContractVersion.Current;
                encRes = AiFeatureEncoder.EncodeCheat(opp, visCtx, spent, buffers.AsInputSpans(), encCtx, policy, style, expectedVer);
            }

            if (skipInf)
            {
                if (!encRes.SkipModelInference)
                {
                    Console.Error.WriteLine($"ERROR: Expected skip_model_inference=true for boundary negative {sid}");
                    return 1;
                }
            }
            else
            {
                if (!encRes.IsSuccess)
                {
                    Console.Error.WriteLine($"ERROR: Production AiFeatureEncoder failed for valid sample {sid}: {encRes.ReasonCode}");
                    return 1;
                }
                VerifyEncodedTensorSha(sid, "board_features", buffers.BoardFeatures, expTensors);
                VerifyEncodedTensorSha(sid, "legal_action_features", buffers.LegalActionFeatures, expTensors);
                VerifyEncodedTensorSha(sid, "legal_action_mask", buffers.LegalActionMask, expTensors);
                VerifyEncodedTensorSha(sid, "cheat_context", buffers.CheatContext, expTensors);
                VerifyEncodedTensorSha(sid, "character_style", buffers.CharacterStyle, expTensors);
                VerifyEncodedTensorSha(sid, "cheat_option_features", buffers.CheatOptionFeatures, expTensors);
                VerifyEncodedTensorSha(sid, "cheat_option_mask", buffers.CheatOptionMask, expTensors);
            }

            JsonElement refItem = refById[sid];
            JsonElement refOuts = refItem.GetProperty("outputs");
            JsonElement frozenDecode = expDec;
            int? frozenSelectedIndex = frozenDecode.TryGetProperty("selected_index", out JsonElement frozenIndexEl) && frozenIndexEl.ValueKind == JsonValueKind.Number
                ? frozenIndexEl.GetInt32() : null;
            string? frozenSelectedOptionId = frozenDecode.TryGetProperty("expected_original_option_id", out JsonElement frozenOptionEl) && frozenOptionEl.ValueKind == JsonValueKind.String
                ? frozenOptionEl.GetString() : null;
            ExpectedOriginalAction? frozenAction = frozenDecode.TryGetProperty("expected_original_action", out JsonElement frozenActionEl)
                ? ParseExpectedOriginalActionFromContract(frozenActionEl) : null;
            int expOrdSlot = refItem.GetProperty("ordinary_selected_slot").ValueKind == JsonValueKind.Number
                ? refItem.GetProperty("ordinary_selected_slot").GetInt32()
                : -1;
            int expCheatSlot = refItem.GetProperty("cheat_selected_slot").ValueKind == JsonValueKind.Number
                ? refItem.GetProperty("cheat_selected_slot").GetInt32()
                : -1;
            int? ordinaryArgmaxSlot = isOrdinary ? ReferenceArgmax(refOuts.GetProperty("ordinary_logits"), buffers.LegalActionMask) : null;
            int? cheatArgmaxSlot = !isOrdinary ? ReferenceArgmax(refOuts.GetProperty("cheat_logits"), buffers.CheatOptionMask) : null;
            ValidateExpectedHeadSelection(sid, isOrdinary, skipInf, expOrdSlot, expCheatSlot,
                buffers.LegalActionMask, buffers.CheatOptionMask);

            cases.Add(new SampleCaseData
            {
                SampleId = sid,
                SkipModelInference = skipInf,
                IsOrdinary = isOrdinary,
                Observation = obs,
                ViewerSeat = vis.GetProperty("ViewerSeat").GetInt32(),
                Opportunity = opp,
                CheatVisibleContext = visCtx,
                SpentThisRound = spent,
                EncodingContext = encCtx,
                CheatPolicy = policy,
                Style = style,
                EncodedBuffers = buffers,
                ExpectedOrdSlot = expOrdSlot,
                ExpectedCheatSlot = expCheatSlot,
                FrozenSelectedIndex = frozenSelectedIndex,
                FrozenSelectedOptionId = frozenSelectedOptionId,
                FrozenAction = frozenAction,
                ReferenceOrdinaryArgmaxSlot = ordinaryArgmaxSlot,
                ReferenceCheatArgmaxSlot = cheatArgmaxSlot,
                RefOrdLogits = ReadAndValidateReferenceTensor(sid, "ordinary_logits", refOuts, AiFeatureEncoder.OrdinaryMaxActions),
                RefCheatLogits = ReadAndValidateReferenceTensor(sid, "cheat_logits", refOuts, AiFeatureEncoder.CheatTotalSlots),
                RefValue = ReadAndValidateReferenceTensor(sid, "value", refOuts, 1),
                ExpectedAction = ParseExpectedOriginalAction(refItem),
                ReferenceSelectedAction = ParseExpectedOriginalAction(refItem),
                ExpectedSelectedOptionId = refItem.GetProperty("selected_original_option_id").ValueKind == JsonValueKind.String
                    ? refItem.GetProperty("selected_original_option_id").GetString()
                    : null,
            });
        }

        SampleCaseData[] validCases = cases.Where(c => !c.SkipModelInference).ToArray();

        // 3. Warmup (5 runs)
        var warmupSw = Stopwatch.StartNew();
        for (int w = 0; w < 5; w++)
        {
            using IModelInferenceCancelHandle h = session.CreateCancelHandle();
            SampleCaseData c = validCases[w % validCases.Length];
            ModelInferenceOutcome outc = await session.RunAsync(c.EncodedBuffers, h, CancellationToken.None).ConfigureAwait(false);
            if (outc.Status != ModelInferenceStatus.Succeeded)
            {
                Console.Error.WriteLine($"ERROR: Warmup inference failed on {c.SampleId}: {outc.ReasonCode}");
                return 1;
            }
        }
        warmupSw.Stop();

        // 4. Numerical accuracy, mask/padding, no-active-candidate head, original candidate index, PAIR-01 invariance
        double globalMaxAbsDiff = 0.0;
        var perSampleReports = new List<object>();
        byte[]? s09aOutBytes = null;
        byte[]? s09bOutBytes = null;

        foreach (SampleCaseData c in cases)
        {
            if (c.SkipModelInference)
            {
                // Confirm AiLogitDecoder rejects all-zero masks for both heads on skip-inference boundary samples
                bool ordOk = AiLogitDecoder.TrySelectOrdinaryIndex(c.RefOrdLogits, c.EncodedBuffers.LegalActionMask, null, out _, out string ordErr);
                bool cheatOk = AiLogitDecoder.TrySelectCheatSlot(c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask, null, out _, out string cheatErr);
                if (ordOk || cheatOk)
                {
                    Console.Error.WriteLine($"ERROR: Decoder unexpectedly accepted skip-inference sample {c.SampleId}");
                    return 1;
                }
                AssertMaskedLogitsStrict(c.SampleId, "ref_ordinary", c.RefOrdLogits, c.EncodedBuffers.LegalActionMask);
                AssertMaskedLogitsStrict(c.SampleId, "ref_cheat", c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask);
                perSampleReports.Add(new
                {
                    sample_id = c.SampleId,
                    skip_model_inference = true,
                    ordinary_decoder_rejected_reason = ordErr,
                    cheat_decoder_rejected_reason = cheatErr,
                    passed = true,
                });
                continue;
            }

            c.EncodedBuffers.ClearOutputs();
            using IModelInferenceCancelHandle cancelHandle = session.CreateCancelHandle();
            ModelInferenceOutcome res = await session.RunAsync(c.EncodedBuffers, cancelHandle, CancellationToken.None).ConfigureAwait(false);
            if (res.Status != ModelInferenceStatus.Succeeded)
            {
                Console.Error.WriteLine($"ERROR: Inference failed on {c.SampleId}: {res.ReasonCode}");
                return 1;
            }

            AssertOutputVector(c.SampleId, "ordinary_logits", c.EncodedBuffers.OrdinaryLogits, AiFeatureEncoder.OrdinaryMaxActions);
            AssertOutputVector(c.SampleId, "cheat_logits", c.EncodedBuffers.CheatLogits, AiFeatureEncoder.CheatTotalSlots);
            AssertOutputVector(c.SampleId, "value", c.EncodedBuffers.Value, 1);

            float maxOrdDiff = MaxAbsDiff(c.EncodedBuffers.OrdinaryLogits, c.RefOrdLogits, c.SampleId, "ordinary_logits");
            float maxCheatDiff = MaxAbsDiff(c.EncodedBuffers.CheatLogits, c.RefCheatLogits, c.SampleId, "cheat_logits");
            float maxValDiff = MaxAbsDiff(c.EncodedBuffers.Value, c.RefValue, c.SampleId, "value");
            float sampleMaxDiff = Math.Max(maxOrdDiff, Math.Max(maxCheatDiff, maxValDiff));
            globalMaxAbsDiff = Math.Max(globalMaxAbsDiff, sampleMaxDiff);

            if (sampleMaxDiff > ReferenceTolerance)
            {
                Console.Error.WriteLine($"ERROR: Reference diff exceeded tolerance ({ReferenceTolerance}) on {c.SampleId}: {sampleMaxDiff}");
                return 1;
            }

            AssertMaskedLogitsStrict(c.SampleId, "ordinary", c.EncodedBuffers.OrdinaryLogits, c.EncodedBuffers.LegalActionMask);
            AssertMaskedLogitsStrict(c.SampleId, "cheat", c.EncodedBuffers.CheatLogits, c.EncodedBuffers.CheatOptionMask);
            AssertMaskedLogitsStrict(c.SampleId, "ref_ordinary", c.RefOrdLogits, c.EncodedBuffers.LegalActionMask);
            AssertMaskedLogitsStrict(c.SampleId, "ref_cheat", c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask);
            AssertFrozenSelectionIdentity(c);

            bool ordDecoded = AiLogitDecoder.TrySelectOrdinaryIndex(
                c.EncodedBuffers.OrdinaryLogits,
                c.EncodedBuffers.LegalActionMask,
                res.SelectedSlot,
                out int ordIdx,
                out string ordReason);
            bool cheatDecoded = AiLogitDecoder.TrySelectCheatSlot(
                c.EncodedBuffers.CheatLogits,
                c.EncodedBuffers.CheatOptionMask,
                res.SelectedSlot,
                out int cheatIdx,
                out string cheatReason);

            string? recoveredOptionId = null;
            string? recoveredActionKind = null;
            int? recoveredTileId = null;
            int[]? recoveredTileIds = null;
            if (c.IsOrdinary)
            {
                if (!ordDecoded || cheatDecoded || cheatReason != "NO_VALID_MASK_SLOT")
                {
                    Console.Error.WriteLine($"ERROR: Ordinary model-reference argmax did not decode on {c.SampleId}: ord={ordDecoded}/{ordIdx}, cheat={cheatDecoded}/{cheatReason}");
                    return 1;
                }
                AiObservation ordinaryObservation = c.Observation ?? throw new InvalidOperationException($"Missing ordinary observation on {c.SampleId}");
                if (!c.ReferenceOrdinaryArgmaxSlot.HasValue || ordIdx != c.ReferenceOrdinaryArgmaxSlot.Value)
                    throw new InvalidOperationException($"Model-reference argmax index mismatch on {c.SampleId}: got={ordIdx}, expected={c.ReferenceOrdinaryArgmaxSlot}");
                if (c.ExpectedOrdSlot < 0 || c.ExpectedOrdSlot >= ordinaryObservation.LegalActions.Count ||
                    c.EncodedBuffers.LegalActionMask[c.ExpectedOrdSlot] != 1.0f)
                    throw new InvalidOperationException($"Model-reference reference slot missing/out of range/inactive on {c.SampleId}");
                if (ordIdx != c.ExpectedOrdSlot)
                    throw new InvalidOperationException($"Reference argmax slot mismatch on {c.SampleId}: got={ordIdx}, expected={c.ExpectedOrdSlot}");
                LegalActionOption chosen = ordinaryObservation.LegalActions[ordIdx];
                AssertReferenceOrdinaryCandidateIdentity(c.SampleId, chosen, ordinaryObservation.BasicContext,
                    ordinaryObservation.LegalActions[c.ExpectedOrdSlot]);
                ExpectedOriginalAction completeModelCandidate = ExpectedOriginalAction.FromCompleteCandidate(chosen, ordinaryObservation.BasicContext);
                if (!SameCompleteOriginalAction(c.ReferenceSelectedAction, completeModelCandidate))
                    throw new InvalidOperationException($"Model-reference selected_original_action mismatch on {c.SampleId}");
                if (chosen.Seat != c.ViewerSeat || chosen.Seat != ordinaryObservation.LegalActions[c.ExpectedOrdSlot].Seat)
                    throw new InvalidOperationException($"Model-reference candidate seat does not match frozen observer context on {c.SampleId}");
                if (!c.FrozenSelectedIndex.HasValue || c.FrozenSelectedIndex.Value < 0 || c.FrozenSelectedIndex.Value >= ordinaryObservation.LegalActions.Count ||
                    c.EncodedBuffers.LegalActionMask[c.FrozenSelectedIndex.Value] != 1.0f)
                    throw new InvalidOperationException($"Frozen ordinary selected_index missing/out of range/inactive on {c.SampleId}");
                ExpectedOriginalAction completeFrozenCandidate = ExpectedOriginalAction.FromCompleteCandidate(
                    ordinaryObservation.LegalActions[c.FrozenSelectedIndex.Value], ordinaryObservation.BasicContext);
                AssertFrozenOrdinaryIdentity(c.SampleId, ordinaryObservation.LegalActions[c.FrozenSelectedIndex.Value],
                    ordinaryObservation.BasicContext, c.FrozenAction, completeFrozenCandidate);
                recoveredActionKind = chosen.Kind.ToString();
                recoveredOptionId = chosen.OptionId;
                recoveredTileId = chosen.Tile?.Value;
                recoveredTileIds = chosen.Tiles.Select(t => t.Value).ToArray();
            }
            else
            {
                if (!c.ReferenceCheatArgmaxSlot.HasValue || cheatIdx != c.ReferenceCheatArgmaxSlot.Value)
                    throw new InvalidOperationException($"Cheat reference argmax index mismatch on {c.SampleId}: got={cheatIdx}, expected={c.ReferenceCheatArgmaxSlot}");
                if (c.ExpectedAction != null)
                {
                    Console.Error.WriteLine($"ERROR: Expected null selected_original_action on cheat sample {c.SampleId}");
                    return 1;
                }
                if (!cheatDecoded || ordDecoded || ordReason != "NO_VALID_MASK_SLOT")
                {
                    Console.Error.WriteLine($"ERROR: Cheat model-reference argmax did not decode on {c.SampleId}: cheat={cheatDecoded}/{cheatIdx}, ord={ordDecoded}/{ordReason}");
                    return 1;
                }
                AssertFrozenCheatIdentity(c);
                if (cheatIdx >= 1)
                {
                    AiCheatOption chosenOpt = c.Opportunity!.Options[cheatIdx - 1];
                    recoveredOptionId = chosenOpt.OptionId;
                    if (!string.Equals(recoveredOptionId, c.ExpectedSelectedOptionId, StringComparison.Ordinal))
                    {
                        Console.Error.WriteLine($"ERROR: Cheat option ID mismatch on {c.SampleId}: got {recoveredOptionId}, expected {c.ExpectedSelectedOptionId}");
                        return 1;
                    }
                }
                else if (c.ExpectedSelectedOptionId != null)
                {
                    Console.Error.WriteLine($"ERROR: Cheat slot 0 selected on {c.SampleId}, expected non-null option {c.ExpectedSelectedOptionId}");
                    return 1;
                }
            }

            if (c.SampleId == "S09A_hidden_state_invariance_world_a")
                s09aOutBytes = CombineOutputs(c.EncodedBuffers);
            else if (c.SampleId == "S09B_hidden_state_invariance_world_b")
                s09bOutBytes = CombineOutputs(c.EncodedBuffers);

            perSampleReports.Add(new
            {
                sample_id = c.SampleId,
                skip_model_inference = false,
                head = c.IsOrdinary ? "ordinary" : "cheat",
                max_abs_diff_ordinary = maxOrdDiff,
                max_abs_diff_cheat = maxCheatDiff,
                max_abs_diff_value = maxValDiff,
                selected_slot = c.IsOrdinary ? ordIdx : cheatIdx,
                inactive_head_reason = c.IsOrdinary ? cheatReason : ordReason,
                recovered_action_kind = recoveredActionKind,
                recovered_tile_id = recoveredTileId,
                recovered_tile_ids = recoveredTileIds,
                recovered_option_id = recoveredOptionId,
                passed = true,
            });
        }

        if (s09aOutBytes == null || s09bOutBytes == null || !s09aOutBytes.AsSpan().SequenceEqual(s09bOutBytes))
        {
            Console.Error.WriteLine("ERROR: PAIR-01 S09A vs S09B outputs were not bit-identical.");
            return 1;
        }

        // 5. Negative boundary matrix (bad mask, masked explicit slot, out of range, NaN/Inf, contract version mismatch)
        var negativeChecks = VerifyNegativeMatrix(onnxPath, validCases[0]);

        // 6. M2-03 Scheduler + Authority Window + Cancel + Late Discard + Same-Window Fallback + Real LocalTableHost
        var m203Check = await VerifyM203SchedulerAndHostAsync(session, validCases).ConfigureAwait(false);

        // 7. Steady-state benchmark (model-forward vs end-to-end, plus GC allocation)
        for (int w = 0; w < 20; w++)
        {
            using IModelInferenceCancelHandle h = session.CreateCancelHandle();
            await session.RunAsync(validCases[w % validCases.Length].EncodedBuffers, h, CancellationToken.None).ConfigureAwait(false);
        }

        var forwardLatenciesMs = new double[iterations];
        var e2eLatenciesMs = new double[iterations];
        var benchBuffers = new AiEncodedBuffers();

        long gcBeforeForward = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            SampleCaseData c = validCases[i % validCases.Length];
            using IModelInferenceCancelHandle h = session.CreateCancelHandle();
            long t0 = Stopwatch.GetTimestamp();
            ModelInferenceOutcome outc = await session.RunAsync(c.EncodedBuffers, h, CancellationToken.None).ConfigureAwait(false);
            long t1 = Stopwatch.GetTimestamp();
            if (outc.Status != ModelInferenceStatus.Succeeded)
            {
                Console.Error.WriteLine($"ERROR: Benchmark forward failed at iter {i}: {outc.ReasonCode}");
                return 1;
            }
            forwardLatenciesMs[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
        }
        long gcAfterForward = GC.GetAllocatedBytesForCurrentThread();
        double forwardAllocBytesPerCall = (gcAfterForward - gcBeforeForward) / (double)iterations;

        long gcBeforeE2e = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < iterations; i++)
        {
            SampleCaseData c = validCases[i % validCases.Length];
            using IModelInferenceCancelHandle h = session.CreateCancelHandle();
            long t0 = Stopwatch.GetTimestamp();
            AiFeatureEncodingResult enc = c.IsOrdinary
                ? AiFeatureEncoder.EncodeOrdinary(c.Observation!, benchBuffers.AsInputSpans(), c.EncodingContext, c.Style)
                : AiFeatureEncoder.EncodeCheat(c.Opportunity!, c.CheatVisibleContext!, c.SpentThisRound, benchBuffers.AsInputSpans(), c.EncodingContext, c.CheatPolicy, c.Style);
            if (!enc.IsSuccess)
            {
                Console.Error.WriteLine($"ERROR: E2E encode failed at iter {i}: {enc.ReasonCode}");
                return 1;
            }
            ModelInferenceOutcome outc = await session.RunAsync(benchBuffers, h, CancellationToken.None).ConfigureAwait(false);
            if (outc.Status != ModelInferenceStatus.Succeeded)
            {
                Console.Error.WriteLine($"ERROR: E2E forward failed at iter {i}: {outc.ReasonCode}");
                return 1;
            }
            if (c.IsOrdinary)
            {
                if (!AiLogitDecoder.TrySelectOrdinaryIndex(benchBuffers.OrdinaryLogits, benchBuffers.LegalActionMask, outc.SelectedSlot, out int idx, out _))
                    throw new InvalidOperationException("E2E decode failed");
                _ = c.Observation!.LegalActions[idx];
            }
            else
            {
                if (!AiLogitDecoder.TrySelectCheatSlot(benchBuffers.CheatLogits, benchBuffers.CheatOptionMask, outc.SelectedSlot, out int slot, out _))
                    throw new InvalidOperationException("E2E decode failed");
                if (slot >= 1) _ = c.Opportunity!.Options[slot - 1];
            }
            long t1 = Stopwatch.GetTimestamp();
            e2eLatenciesMs[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
        }
        long gcAfterE2e = GC.GetAllocatedBytesForCurrentThread();
        double e2eAllocBytesPerCall = (gcAfterE2e - gcBeforeE2e) / (double)iterations;

        var forwardStats = ComputeLatencyStats(forwardLatenciesMs);
        var e2eStats = ComputeLatencyStats(e2eLatenciesMs);

        Directory.CreateDirectory(outDir);
        var report = new
        {
            schema_version = "m205-onnx-preflight-report-v1",
            status = "PASS",
            timestamp_utc = DateTimeOffset.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            environment = new
            {
                os = Environment.OSVersion.VersionString,
                architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
                dotnet_version = Environment.Version.ToString(),
                mahjong_ai_pure_managed = mahjongAiClean,
                backend = "Microsoft.ML.OnnxRuntime",
                backend_assembly_version = typeof(Microsoft.ML.OnnxRuntime.InferenceSession).Assembly.GetName().Version?.ToString(),
                provider = "CPUExecutionProvider",
                intra_op_num_threads = session.IntraOpNumThreads,
                inter_op_num_threads = session.InterOpNumThreads,
            },
            artifacts = new
            {
                onnx_path = onnxPath,
                onnx_sha256 = actualOnnxSha,
                onnx_bytes = new FileInfo(onnxPath).Length,
                samples_path = samplesPath,
                samples_sha256 = actualSamplesSha,
                reference_path = refPath,
                reference_sha256 = actualRefSha,
                model_version = modelVersion,
            },
            accuracy = new
            {
                tolerance_abs = ReferenceTolerance,
                global_max_abs_diff = globalMaxAbsDiff,
                pair01_bit_identical = true,
                valid_sample_count = validCases.Length,
                negative_boundary_sample_count = cases.Count - validCases.Length,
                samples = perSampleReports,
            },
            negative_checks = negativeChecks,
            m203_scheduler_and_host = m203Check,
            performance = new
            {
                iterations,
                cold_load_ms = session.ColdLoadMs,
                warmup_5_samples_ms = warmupSw.Elapsed.TotalMilliseconds,
                model_forward_only = new
                {
                    p50_ms = forwardStats.P50,
                    p95_ms = forwardStats.P95,
                    p99_ms = forwardStats.P99,
                    mean_ms = forwardStats.Mean,
                    max_ms = forwardStats.Max,
                    gc_allocated_bytes_per_call = forwardAllocBytesPerCall,
                },
                end_to_end_frozen_to_candidate = new
                {
                    p50_ms = e2eStats.P50,
                    p95_ms = e2eStats.P95,
                    p99_ms = e2eStats.P99,
                    mean_ms = e2eStats.Mean,
                    max_ms = e2eStats.Max,
                    gc_allocated_bytes_per_call = e2eAllocBytesPerCall,
                },
            },
        };

        string summaryPath = Path.Combine(outDir, "onnx-preflight-summary.json");
        string jsonText = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(summaryPath, jsonText, new UTF8Encoding(false));
        string summarySha = Sha256File(summaryPath);
        File.WriteAllText(Path.Combine(outDir, "sha256.txt"), $"{summarySha}  onnx-preflight-summary.json\n", new UTF8Encoding(false));

        Console.WriteLine(
            $"M205_ONNX_PREFLIGHT_PASS maxDiff={globalMaxAbsDiff:E3} coldMs={session.ColdLoadMs:F3} " +
            $"fwdP50={forwardStats.P50:F3}ms fwdP95={forwardStats.P95:F3}ms fwdP99={forwardStats.P99:F3}ms fwdAlloc={forwardAllocBytesPerCall:F1}B " +
            $"e2eP50={e2eStats.P50:F3}ms e2eP95={e2eStats.P95:F3}ms e2eP99={e2eStats.P99:F3}ms e2eAlloc={e2eAllocBytesPerCall:F1}B " +
            $"summary={summaryPath} sha256={summarySha}");
        return 0;
    }

    private static object VerifyNegativeMatrix(string onnxPath, SampleCaseData baseCase)
    {
        // 1. Non-finite output rejection
        float[] nanLogits = (float[])baseCase.RefOrdLogits.Clone();
        nanLogits[0] = float.NaN;
        if (AiLogitDecoder.TrySelectOrdinaryIndex(nanLogits, baseCase.EncodedBuffers.LegalActionMask, null, out _, out string nanErr) ||
            nanErr != "NON_FINITE_MODEL_OUTPUT")
        {
            throw new InvalidOperationException("Failed to reject NaN logit: " + nanErr);
        }

        // 2. Masked explicit slot rejection
        int firstMasked = Array.IndexOf(baseCase.EncodedBuffers.LegalActionMask, 0.0f);
        if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, baseCase.EncodedBuffers.LegalActionMask, firstMasked, out _, out string maskSlotErr) ||
            maskSlotErr != "MODEL_SELECTED_MASKED_SLOT")
        {
            throw new InvalidOperationException("Failed to reject masked explicit slot: " + maskSlotErr);
        }

        // 3. Out-of-range explicit slot rejection
        if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, baseCase.EncodedBuffers.LegalActionMask, 99, out _, out string rangeErr) ||
            rangeErr != "MODEL_SLOT_OUT_OF_RANGE")
        {
            throw new InvalidOperationException("Failed to reject out-of-range explicit slot: " + rangeErr);
        }

        // 4. Non-binary mask rejection
        float[] badMask = (float[])baseCase.EncodedBuffers.LegalActionMask.Clone();
        badMask[0] = 0.5f;
        if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, badMask, null, out _, out string badMaskErr) ||
            badMaskErr != "INVALID_MASK_VALUE")
        {
            throw new InvalidOperationException("Failed to reject non-binary mask: " + badMaskErr);
        }

        // 5. All-zero mask (no active candidates) rejection
        float[] zeroMask = new float[AiFeatureEncoder.OrdinaryMaxActions];
        if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, zeroMask, null, out _, out string zeroMaskErr) ||
            zeroMaskErr != "NO_VALID_MASK_SLOT")
        {
            throw new InvalidOperationException("Failed to reject all-zero mask: " + zeroMaskErr);
        }

        // 6. Contract version mismatch in session + scheduler
        using var badVerSession = new OnnxRuntimeModelInferenceSession(
            onnxPath,
            modelVersion: "bad-layout-v2",
            contractVersion: new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1));
        var clock = new ControllableMonotonicClock(1_000L);
        using var scheduler = new AiInferenceScheduler(badVerSession, clock);
        var captured = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, baseCase.Observation);
        var binding = AiWindowBinding.FromObservation(captured);
        var profile = CharacterAiProfile.CreateModel("bad-ver", modelVersion: "bad-layout-v2");
        AiScheduledOrdinaryOutcome verOut = scheduler.EvaluateOrdinaryAsync(
            captured,
            binding,
            profile,
            o => o.LegalActions[0],
            CancellationToken.None).GetAwaiter().GetResult();
        if (verOut.Kind != AiScheduledDecisionKind.Fallback ||
            (verOut.ReasonCode != "LAYOUT_VERSION_INCOMPATIBLE" && verOut.ReasonCode != "CONTRACT_VERSION_MISMATCH"))
        {
            throw new InvalidOperationException($"Expected LAYOUT_VERSION_INCOMPATIBLE fallback, got {verOut.Kind}/{verOut.ReasonCode}");
        }

        // 7. Output finite / shape / strict -1000 padding / ordinary identity validator negative matrix
        bool valNanRejected = AssertThrows(() => AssertAllFinite("neg", "value", new[] { float.NaN }));
        bool valInfRejected = AssertThrows(() => AssertAllFinite("neg", "value", new[] { float.PositiveInfinity }));
        bool outputShapeRejected = AssertThrows(() => AssertOutputVector("neg", "value", new[] { 0.0f, 1.0f }, 1));
        bool maxDiffNanRejected = AssertThrows(() => MaxAbsDiff(new[] { float.NaN }, new[] { 0.0f }, "neg", "value"));
        bool lenMismatchRejected = AssertThrows(() => MaxAbsDiff(new[] { 0.0f }, new[] { 0.0f, 0.0f }, "neg", "value"));
        float[] oneUlpShift = (float[])baseCase.RefOrdLogits.Clone();
        oneUlpShift[firstMasked] = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(MaskedLogitValue) - 1);
        bool paddingOneUlpRejected = AssertThrows(() =>
            AssertMaskedLogitsStrict("neg", "ordinary", oneUlpShift, baseCase.EncodedBuffers.LegalActionMask));
        var wrongIdentity = new ExpectedOriginalAction
        {
            Kind = baseCase.ExpectedAction!.Kind,
            KanKind = baseCase.ExpectedAction.KanKind,
            AbortiveDraw = baseCase.ExpectedAction.AbortiveDraw,
            Tile = baseCase.ExpectedAction.Tile.HasValue ? baseCase.ExpectedAction.Tile.Value ^ 1 : 99,
            OptionId = baseCase.ExpectedAction.OptionId,
            Seat = baseCase.ExpectedAction.Seat ^ 1,
            Tiles = baseCase.ExpectedAction.Tiles,
            HasTile = baseCase.ExpectedAction.HasTile,
            HasOptionId = baseCase.ExpectedAction.HasOptionId,
            HasKanKind = baseCase.ExpectedAction.HasKanKind,
            HasAbortiveDraw = baseCase.ExpectedAction.HasAbortiveDraw,
            HasTiles = baseCase.ExpectedAction.HasTiles,
        };
        AiObservation identityObservation = baseCase.Observation ?? throw new InvalidOperationException("Negative matrix requires an ordinary observation.");
        if (!baseCase.IsOrdinary || baseCase.ExpectedAction == null || baseCase.ExpectedOrdSlot < 0 ||
            baseCase.ExpectedOrdSlot >= identityObservation.LegalActions.Count)
            throw new InvalidOperationException("Negative matrix base sample is not a valid ordinary sample.");
        LegalActionOption identityCandidate = identityObservation.LegalActions[baseCase.ExpectedOrdSlot];
        bool wrongCandidateIdentityRejected = AssertThrows(() =>
            AssertOrdinaryCandidateIdentity("neg", identityCandidate, identityObservation.BasicContext, wrongIdentity));
        int wrongReferenceSlot = -1;
        for (int idx = 0; idx < baseCase.EncodedBuffers.LegalActionMask.Length; idx++)
        {
            if (baseCase.EncodedBuffers.LegalActionMask[idx] == 1.0f &&
                idx != baseCase.ExpectedOrdSlot &&
                !SameCandidateIdentity(identityObservation.LegalActions[baseCase.ExpectedOrdSlot], identityObservation.LegalActions[idx]))
            {
                wrongReferenceSlot = idx;
                break;
            }
        }
        if (wrongReferenceSlot < 0)
            throw new InvalidOperationException("Could not construct a distinct active canonical-slot negative fixture.");
        bool wrongCanonicalReferenceSlotRejected = AssertThrows(() => AssertReferenceOrdinaryCandidateIdentity(
            "neg", identityObservation.LegalActions[baseCase.ExpectedOrdSlot], identityObservation.BasicContext,
            identityObservation.LegalActions[wrongReferenceSlot]));
        bool wrongFrozenIdentityRejected = AssertThrows(() => AssertFrozenOrdinaryIdentity(
            "neg", identityCandidate, identityObservation.BasicContext, wrongIdentity,
            ExpectedOriginalAction.FromCompleteCandidate(identityCandidate, identityObservation.BasicContext)));
        bool wrongModelReferenceIdentityRejected = AssertThrows(() => AssertOrdinaryCandidateIdentity(
            "neg", identityCandidate, identityObservation.BasicContext, wrongIdentity));
        bool wrongOrdinaryModelSlotRejected = AssertThrows(() => AssertReferenceOrdinaryCandidateIdentity(
            "neg", identityObservation.LegalActions[baseCase.ExpectedOrdSlot], identityObservation.BasicContext,
            identityObservation.LegalActions[wrongReferenceSlot]));
        bool wrongFrozenOrdinarySlotRejected = AssertThrows(() => ValidateExpectedHeadSelection(
            "neg", isOrdinary: true, skipInference: false, ordinarySlot: firstMasked,
            cheatSlot: -1, ordinaryMask: baseCase.EncodedBuffers.LegalActionMask,
            cheatMask: baseCase.EncodedBuffers.CheatOptionMask));
        bool noActiveCandidateRejected = AssertThrows(() => ValidateExpectedHeadSelection(
            "neg", isOrdinary: true, skipInference: false, ordinarySlot: 0, cheatSlot: -1,
            ordinaryMask: new float[AiFeatureEncoder.OrdinaryMaxActions],
            cheatMask: baseCase.EncodedBuffers.CheatOptionMask));

        if (!valNanRejected || !valInfRejected || !outputShapeRejected || !maxDiffNanRejected || !lenMismatchRejected ||
            !paddingOneUlpRejected || !wrongCandidateIdentityRejected || !wrongFrozenIdentityRejected || !wrongCanonicalReferenceSlotRejected ||
            !wrongOrdinaryModelSlotRejected || !wrongModelReferenceIdentityRejected ||
            !wrongFrozenOrdinarySlotRejected || !noActiveCandidateRejected)
        {
            throw new InvalidOperationException($"Output/identity negative self-check failed: valueNaN={valNanRejected}, valueInf={valInfRejected}, shape={outputShapeRejected}, diffNaN={maxDiffNanRejected}, length={lenMismatchRejected}, padding={paddingOneUlpRejected}, candidate={wrongCandidateIdentityRejected}, frozen={wrongFrozenIdentityRejected}, canonical={wrongCanonicalReferenceSlotRejected}, modelSlot={wrongOrdinaryModelSlotRejected}, modelIdentity={wrongModelReferenceIdentityRejected}, frozenSlot={wrongFrozenOrdinarySlotRejected}, noActive={noActiveCandidateRejected}.");
        }

        return new
        {
            non_finite_rejected = nanErr,
            masked_slot_rejected = maskSlotErr,
            out_of_range_rejected = rangeErr,
            non_binary_mask_rejected = badMaskErr,
            no_active_candidates_rejected = zeroMaskErr,
            contract_mismatch_fallback = verOut.ReasonCode,
            value_nan_rejected = valNanRejected,
            value_inf_rejected = valInfRejected,
            actual_output_shape_rejected = outputShapeRejected,
            max_diff_nan_rejected = maxDiffNanRejected,
            reference_length_mismatch_rejected = lenMismatchRejected,
            padding_one_ulp_rejected = paddingOneUlpRejected,
            wrong_ordinary_identity_rejected = wrongCandidateIdentityRejected,
            wrong_frozen_identity_rejected = wrongFrozenIdentityRejected,
            wrong_canonical_reference_slot_rejected = wrongCanonicalReferenceSlotRejected,
            wrong_ordinary_model_slot_rejected = wrongOrdinaryModelSlotRejected,
            wrong_model_reference_identity_rejected = wrongModelReferenceIdentityRejected,
            wrong_frozen_ordinary_slot_rejected = wrongFrozenOrdinarySlotRejected,
            no_active_candidate_rejected = noActiveCandidateRejected,
            passed = true,
        };
    }

    private sealed class RecordingDatasetObserver : ILocalAiDatasetObserver
    {
        private readonly object _gate = new object();
        public List<LocalAiDatasetWindowTrace> Windows { get; } = new();
        public void OnWindowEvaluated(LocalAiDatasetWindowTrace trace) { lock (_gate) Windows.Add(trace); }
        public void OnRequestReconciled(LocalAiDatasetReconcileTrace trace) { }
    }

    private static async Task<object> VerifyM203SchedulerAndHostAsync(
        OnnxRuntimeModelInferenceSession session,
        SampleCaseData[] validCases)
    {
        SampleCaseData ordCase = validCases.First(c => c.IsOrdinary);
        SampleCaseData cheatCase = validCases.First(c => !c.IsOrdinary);

        var clock = new ControllableMonotonicClock(1_000L);
        using var sched = new AiInferenceScheduler(session, clock, new AiInferenceSchedulerOptions
        {
            MaxConcurrentWorkers = 1,
            MaxSoftBudgetMs = 30.0,
            MinRemainingMsForInference = 15L,
            SubmitReserveMs = 20.0,
            ShutdownWaitTimeoutMs = 500,
        });

        // 1. Ordinary window via M2-03 scheduler
        var ordObs = CloneObservationWithDeadline(ordCase.Observation!, clock.MonotonicMillis + 60_000L);
        var ordCap = new TableAiObservationResult(
            TableAiObservationStatus.Captured, "", "", true, ordObs, default, 0L, ordCase.EncodingContext);
        var ordBinding = AiWindowBinding.FromObservation(ordCap);
        var ordProfile = CharacterAiProfile.CreateModel("m205-ord", style: ordCase.Style, modelVersion: session.ModelVersion);
        AiScheduledOrdinaryOutcome ordSched = await sched.EvaluateOrdinaryAsync(
            ordCap, ordBinding, ordProfile, o => o.LegalActions[0], CancellationToken.None).ConfigureAwait(false);
        if (ordSched.Kind != AiScheduledDecisionKind.ModelSelected || ordSched.SelectedSlot != ordCase.ExpectedOrdSlot)
        {
            throw new InvalidOperationException($"Scheduler ordinary mismatch: {ordSched.Kind} slot={ordSched.SelectedSlot} expected={ordCase.ExpectedOrdSlot}");
        }

        // 2. Cheat window via M2-03 scheduler
        var cheatOpp = CloneOpportunityWithDeadline(cheatCase.Opportunity!, clock.MonotonicMillis + 60_000L);
        var cheatBinding = new AiWindowBinding(
            "m205-cheat-sess",
            cheatOpp.RoundId,
            cheatOpp.Seat,
            cheatOpp.IsOfferChoice ? AiEncodingWindowKind.CheatPaidOffer : AiEncodingWindowKind.CheatOptionalActivation,
            RoundPhase.CheatWindow,
            new StateVersion(checked((ulong)cheatOpp.StateVersion)),
            cheatOpp.ControlEpoch,
            default,
            0L,
            decisionId: cheatOpp.DecisionId,
            offerId: cheatOpp.OfferId,
            decisionDeadlineMillis: cheatOpp.DeadlineMillis);
        var cheatProfile = CharacterAiProfile.CreateModel(
            "m205-cheat", style: cheatCase.Style, cheatPolicy: cheatCase.CheatPolicy, modelVersion: session.ModelVersion);
        AiScheduledCheatOutcome cheatSched = await sched.EvaluateCheatAsync(
            cheatOpp,
            cheatCase.CheatVisibleContext,
            cheatCase.SpentThisRound,
            cheatCase.EncodingContext,
            cheatBinding,
            cheatProfile,
            cheatCase.CheatPolicy ?? new AiCheatPolicy(enabled: true),
            CancellationToken.None).ConfigureAwait(false);
        if (cheatSched.Kind != AiScheduledDecisionKind.ModelSelected || cheatSched.SelectedSlot != cheatCase.ExpectedCheatSlot)
        {
            throw new InvalidOperationException($"Scheduler cheat mismatch: {cheatSched.Kind} slot={cheatSched.SelectedSlot} expected={cheatCase.ExpectedCheatSlot}");
        }

        // 3. Authority window binding expiration & state check
        var expiredObs = CloneObservationWithDeadline(ordCase.Observation!, clock.MonotonicMillis - 1L);
        var expiredCap = new TableAiObservationResult(
            TableAiObservationStatus.Captured, "", "", true, expiredObs, default, 0L, ordCase.EncodingContext);
        var expiredBinding = AiWindowBinding.FromObservation(expiredCap);
        AiScheduledOrdinaryOutcome expiredOut = await sched.EvaluateOrdinaryAsync(
            expiredCap, expiredBinding, ordProfile, o => o.LegalActions[0], CancellationToken.None).ConfigureAwait(false);
        if (expiredOut.Kind != AiScheduledDecisionKind.AuthoritativeDeadlineReached)
        {
            throw new InvalidOperationException($"Expected AuthoritativeDeadlineReached on expired deadline, got {expiredOut.Kind}/{expiredOut.ReasonCode}");
        }

        // 4. Soft-timeout + cancel handle + late result discard + same-window fallback
        var delayedSession = new DelayedWrapperSession(session);
        using var delaySched = new AiInferenceScheduler(delayedSession, clock, new AiInferenceSchedulerOptions
        {
            MaxConcurrentWorkers = 1,
            MaxSoftBudgetMs = 30.0,
            MinRemainingMsForInference = 15L,
            SubmitReserveMs = 20.0,
            ShutdownWaitTimeoutMs = 500,
        });
        Task<AiScheduledOrdinaryOutcome> softTask = delaySched.EvaluateOrdinaryAsync(
            ordCap, ordBinding, ordProfile, o => o.LegalActions[0], CancellationToken.None);
        await delayedSession.Entered.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        clock.Advance(40L); // Trigger 30ms soft budget while inner worker hasn't exited
        AiScheduledOrdinaryOutcome softOut = await softTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        if (softOut.Kind != AiScheduledDecisionKind.Fallback || softOut.ReasonCode != "SOFT_TIMEOUT")
        {
            throw new InvalidOperationException($"Expected SOFT_TIMEOUT fallback, got {softOut.Kind}/{softOut.ReasonCode}");
        }
        delayedSession.Release();
        for (int spin = 0; spin < 100 && delaySched.GetMetrics().CancelledPendingExitSlotCount > 0; spin++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
        AiInferenceMetricsSnapshot delayMetrics = delaySched.GetMetrics();
        if (delayMetrics.LateResultDiscardedCount < 1 || delayMetrics.CancelledPendingExitSlotCount != 0)
        {
            throw new InvalidOperationException($"Late discard / slot return check failed: late={delayMetrics.LateResultDiscardedCount} pending={delayMetrics.CancelledPendingExitSlotCount}");
        }

        // 5. Window invalidation (control change / round change) discards in-flight worker result
        var delayedSession2 = new DelayedWrapperSession(session);
        using var invSched = new AiInferenceScheduler(delayedSession2, clock, new AiInferenceSchedulerOptions
        {
            MaxConcurrentWorkers = 1,
            MaxSoftBudgetMs = 30.0,
            MinRemainingMsForInference = 15L,
            SubmitReserveMs = 20.0,
            ShutdownWaitTimeoutMs = 500,
        });
        var ordObs2 = CloneObservationWithDeadline(ordCase.Observation!, clock.MonotonicMillis + 60_000L);
        var ordCap2 = new TableAiObservationResult(
            TableAiObservationStatus.Captured, "", "", true, ordObs2, default, 0L, ordCase.EncodingContext);
        var ordBinding2 = AiWindowBinding.FromObservation(ordCap2);
        Task<AiScheduledOrdinaryOutcome> invTask = invSched.EvaluateOrdinaryAsync(
            ordCap2, ordBinding2, ordProfile, o => o.LegalActions[0], CancellationToken.None);
        await delayedSession2.Entered.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        invSched.InvalidateAll(reasonCode: "CONTROL_OR_ROUND_CHANGED");
        AiScheduledOrdinaryOutcome invOut = await invTask.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        delayedSession2.Release();
        for (int spin = 0; spin < 100 && invSched.GetMetrics().CancelledPendingExitSlotCount > 0; spin++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
        AiInferenceMetricsSnapshot invMetrics = invSched.GetMetrics();
        if (invOut.Kind != AiScheduledDecisionKind.Invalidated || invMetrics.InvalidatedResultDiscardedCount < 1)
        {
            throw new InvalidOperationException($"Window invalidation check failed: kind={invOut.Kind} discarded={invMetrics.InvalidatedResultDiscardedCount}");
        }

        // 6. Real LocalTableHost 4-seat full round with ONNX Runtime CPU ModelSession on seat 0
        string tempDir = Path.Combine(Path.GetTempPath(), "m205-ort-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var observer = new RecordingDatasetObserver();
            var hostOptions = new LocalTableHostOptions
            {
                SaveDirectory = tempDir,
                RoomId = "m205-ort-room",
                RulesetVersion = 1,
                OwnerInstanceId = "m205-ort-host",
                LeaseDuration = TimeSpan.FromMinutes(2),
                AutoFlushInterval = TimeSpan.FromMilliseconds(200),
                SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
                CharacterIds = new[]
                {
                    PlayerCharacterIds.Octopus,
                    PlayerCharacterIds.Player,
                    PlayerCharacterIds.Player,
                    PlayerCharacterIds.Player,
                },
                Ai = new LocalAiOptions
                {
                    Seed = 20261201UL,
                    ModelSession = session,
                    SeatProfiles = new[]
                    {
                        CharacterAiProfile.CreateModel("m205-ort-s0", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 30, reservePoints: 10), modelVersion: session.ModelVersion, seed: 101UL),
                        CharacterAiProfile.CreateBasic(seed: 102UL),
                        CharacterAiProfile.CreateBasic(seed: 103UL),
                        CharacterAiProfile.CreateBasic(seed: 104UL),
                    },
                    InferenceScheduler = new AiInferenceSchedulerOptions
                    {
                        MaxConcurrentWorkers = 1,
                        MaxSoftBudgetMs = 30.0,
                        MinRemainingMsForInference = 15L,
                        SubmitReserveMs = 20.0,
                    },
                },
                AiDatasetObserver = observer,
                AiDatasetAuthorizedSeats = new[] { true, false, false, false },
            };

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            LocalRoundSummary? summary = null;
            await using (LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hostOptions, cts.Token).ConfigureAwait(false))
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        summary = await LocalTableHost.GetRoundSummaryAsync(tempDir, cts.Token).ConfigureAwait(false);
                        if (summary.Finished) break;
                    }
                    catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
                    {
                    }
                    await Task.Delay(25, cts.Token).ConfigureAwait(false);
                }
            }

            if (summary == null || !summary.Finished || !summary.WallConserved || summary.WallAssignedCount != 136)
            {
                throw new InvalidOperationException("Real LocalTableHost round failed conservation or did not finish.");
            }
            int modelAcceptedCount = observer.Windows.Count(w => w.Seat == 0 && w.PolicyKind == "model" && w.AuthoritativeAccepted);
            int seat0Windows = observer.Windows.Count(w => w.Seat == 0);
            if (modelAcceptedCount <= 0)
            {
                throw new InvalidOperationException($"Expected positive model-accepted windows for seat 0 in real LocalTableHost round (total seat0={seat0Windows}).");
            }

            return new
            {
                scheduler_ordinary_slot = ordSched.SelectedSlot,
                scheduler_cheat_slot = cheatSched.SelectedSlot,
                expired_deadline_kind = expiredOut.Kind.ToString(),
                soft_timeout_fallback = softOut.ReasonCode,
                late_result_discarded_count = delayMetrics.LateResultDiscardedCount,
                cancelled_pending_exit_after_drain = delayMetrics.CancelledPendingExitSlotCount,
                window_invalidated_kind = invOut.Kind.ToString(),
                invalidated_result_discarded_count = invMetrics.InvalidatedResultDiscardedCount,
                real_host_round_finished = summary.Finished,
                real_host_wall_conserved = summary.WallConserved,
                real_host_wall_assigned = summary.WallAssignedCount,
                real_host_seat0_windows = seat0Windows,
                real_host_seat0_model_accepted = modelAcceptedCount,
                passed = true,
            };
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static AiObservation CloneObservationWithDeadline(AiObservation o, long deadlineMillis)
    {
        return new AiObservation(
            o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion, deadlineMillis,
            o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks, o.RiichiSticks,
            o.RemainingWallCount, o.MyHandTileIds, o.MyDrawnTileId, o.MyMelds, o.VisibleMelds,
            o.VisibleDiscards, o.VisibleDoraIndicators, o.Scores, o.LegalActions, o.BasicContext);
    }

    private static AiCheatOpportunity CloneOpportunityWithDeadline(AiCheatOpportunity o, long deadlineMillis)
    {
        return new AiCheatOpportunity(
            o.Seat, o.RoundId, o.StateVersion, o.ControlEpoch, o.CheatPoints, o.IsOfferChoice,
            o.Options, decisionId: o.DecisionId, decisionDeadlineMillis: deadlineMillis,
            offerId: o.OfferId, windowId: o.WindowId, offerDeadlineMillis: o.OfferDeadlineMillis,
            recoveryGeneration: o.RecoveryGeneration, sleeveDrawKind: o.SleeveDrawKind,
            sleeveFirstTileId: o.SleeveFirstTileId, sleeveSecondTileId: o.SleeveSecondTileId,
            sleeveThirdTileId: o.SleeveThirdTileId, beamWindow: o.BeamWindow,
            beamDrawnTileId: o.BeamDrawnTileId, beamEligibleHandTileIds: o.BeamEligibleHandTileIds,
            beamCandidates: o.BeamCandidates, markableHandTileIds: o.MarkableHandTileIds,
            activeTileMarkGroups: o.ActiveTileMarkGroups);
    }

    private static void VerifyEncodedTensorSha(string sid, string name, float[] data, JsonElement expTensors)
    {
        string expected = expTensors.GetProperty(name).GetProperty("dense_float32_le_sha256").GetString()!;
        byte[] bytes = new byte[data.Length * 4];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        string actual = Sha256Bytes(bytes);
        if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Encoded input SHA-256 mismatch on {sid}/{name}: expected={expected} actual={actual}");
        }
    }

    private static bool AssertThrows(Action action)
    {
        try
        {
            action();
            return false;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }

    private static void AssertOutputVector(string sid, string tensorName, float[] values, int expectedLength)
    {
        if (values.Length != expectedLength)
            throw new InvalidOperationException($"Actual output shape mismatch on {sid}/{tensorName}: [{values.Length}] expected [{expectedLength}]");
        AssertAllFinite(sid, tensorName, values);
    }

    private static void AssertAllFinite(string sid, string tensorName, float[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (!float.IsFinite(values[i]))
            {
                throw new InvalidOperationException($"Non-finite float detected on {sid}/{tensorName}[{i}]: {values[i]}");
            }
        }
    }

    private static void AssertMaskedLogitsStrict(string sid, string headName, float[] logits, float[] mask)
    {
        if (logits.Length != mask.Length)
        {
            throw new InvalidOperationException($"Mask/logit length mismatch on {sid}/{headName}: logits={logits.Length}, mask={mask.Length}");
        }
        AssertAllFinite(sid, headName, logits);
        for (int i = 0; i < logits.Length; i++)
        {
            if (!float.IsFinite(logits[i]))
            {
                throw new InvalidOperationException($"Non-finite output on {sid}/{headName}[{i}]");
            }
            if (mask[i] != 0.0f && mask[i] != 1.0f)
            {
                throw new InvalidOperationException($"Non-binary mask value on {sid}/{headName}[{i}]: {mask[i]}");
            }
            // Exact FP32 equality check (zero-ULP tolerance against -1000.0f) matching the frozen mask contract.
            if (mask[i] == 0.0f && logits[i] != MaskedLogitValue)
            {
                throw new InvalidOperationException($"Masked slot strict equality failed on {sid}/{headName}[{i}]: expected={MaskedLogitValue}, actual={logits[i]}");
            }
        }
    }

    private static ExpectedOriginalAction ParseExpectedOriginalActionFromContract(JsonElement action)
    {
        return new ExpectedOriginalAction
        {
            Kind = action.GetProperty("kind").GetString() ?? throw new InvalidOperationException("Missing frozen action kind"),
            KanKind = action.TryGetProperty("kan_kind", out JsonElement kan) && kan.ValueKind == JsonValueKind.String ? kan.GetString() : null,
            AbortiveDraw = action.TryGetProperty("abortive_draw", out JsonElement abortive) && abortive.ValueKind == JsonValueKind.String ? abortive.GetString() : null,
            Tile = action.TryGetProperty("tile", out JsonElement tile) && tile.ValueKind == JsonValueKind.Number ? tile.GetInt32() : null,
            OptionId = action.TryGetProperty("option_id", out JsonElement optionId) && optionId.ValueKind == JsonValueKind.String ? optionId.GetString() : null,
            Seat = action.TryGetProperty("seat", out JsonElement seat) && seat.ValueKind == JsonValueKind.Number ? seat.GetInt32() : null,
            Tiles = action.TryGetProperty("tiles", out JsonElement tiles) && tiles.ValueKind == JsonValueKind.Array
                ? tiles.EnumerateArray().Select(x => x.GetInt32()).ToArray() : Array.Empty<int>(),
            HasTile = action.TryGetProperty("tile", out _),
            HasOptionId = action.TryGetProperty("option_id", out _),
            HasKanKind = action.TryGetProperty("kan_kind", out _),
            HasAbortiveDraw = action.TryGetProperty("abortive_draw", out _),
            HasTiles = action.TryGetProperty("tiles", out _),
        };
    }

    private static ExpectedOriginalAction? ParseExpectedOriginalAction(JsonElement refItem)
    {
        if (!refItem.TryGetProperty("selected_original_action", out JsonElement actEl) || actEl.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        return ParseRequiredReferenceSelectedAction(actEl);
    }

    private static ExpectedOriginalAction ParseRequiredReferenceSelectedAction(JsonElement actEl)
    {
        RequireReferenceProperty(actEl, "Kind", JsonValueKind.String);
        RequireReferenceProperty(actEl, "Tile", JsonValueKind.Number, JsonValueKind.Null);
        RequireReferenceProperty(actEl, "Tiles", JsonValueKind.Array);
        RequireReferenceProperty(actEl, "OptionId", JsonValueKind.String, JsonValueKind.Null);
        RequireReferenceProperty(actEl, "KanKind", JsonValueKind.String, JsonValueKind.Null);
        RequireReferenceProperty(actEl, "AbortiveDraw", JsonValueKind.String, JsonValueKind.Null);
        int[] tiles = actEl.GetProperty("Tiles").EnumerateArray().Select(x => x.GetInt32()).ToArray();
        return new ExpectedOriginalAction
        {
            Kind = actEl.GetProperty("Kind").GetString() ?? throw new InvalidOperationException("Missing Kind in selected_original_action"),
            KanKind = actEl.TryGetProperty("KanKind", out JsonElement kk) && kk.ValueKind == JsonValueKind.String ? kk.GetString() : null,
            AbortiveDraw = actEl.TryGetProperty("AbortiveDraw", out JsonElement ab) && ab.ValueKind == JsonValueKind.String ? ab.GetString() : null,
            Tile = actEl.TryGetProperty("Tile", out JsonElement tl) && tl.ValueKind == JsonValueKind.Number ? tl.GetInt32() : null,
            OptionId = actEl.TryGetProperty("OptionId", out JsonElement op) && op.ValueKind == JsonValueKind.String ? op.GetString() : null,
            Seat = actEl.TryGetProperty("Seat", out JsonElement seat) && seat.ValueKind == JsonValueKind.Number ? seat.GetInt32() : null,
            Tiles = tiles,
            HasTile = actEl.TryGetProperty("Tile", out _),
            HasOptionId = actEl.TryGetProperty("OptionId", out _),
            HasKanKind = actEl.TryGetProperty("KanKind", out _),
            HasAbortiveDraw = actEl.TryGetProperty("AbortiveDraw", out _),
            HasTiles = actEl.TryGetProperty("Tiles", out _),
        };
    }

    internal static int RunReferenceSchemaSelfTest()
    {
        using JsonDocument valid = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127,124,125,126],\"OptionId\":\"added-kan-31\",\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
        using JsonDocument missingOption = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127,124,125,126],\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
        using JsonDocument missingTiles = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"OptionId\":\"added-kan-31\",\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
        using JsonDocument wrongType = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127],\"OptionId\":31,\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
        using JsonDocument explicitNull = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":null,\"AbortiveDraw\":null}}");
        using JsonDocument wrongInapplicableKanKind = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
        using JsonDocument wrongInapplicableAbortive = JsonDocument.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":null,\"AbortiveDraw\":\"Kyuushu\"}}");

        ExpectedOriginalAction parsed = ParseExpectedOriginalAction(valid.RootElement) ?? throw new InvalidOperationException("Valid complete reference was unexpectedly null.");
        if (parsed.OptionId != "added-kan-31" || parsed.KanKind != "Added" || !parsed.HasTiles)
            throw new InvalidOperationException("Complete reference selected action did not parse with required identity fields.");
        ExpectReferenceSchemaFailure("OptionId", () => ParseExpectedOriginalAction(missingOption.RootElement));
        ExpectReferenceSchemaFailure("Tiles", () => ParseExpectedOriginalAction(missingTiles.RootElement));
        ExpectReferenceSchemaFailure("OptionId", () => ParseExpectedOriginalAction(wrongType.RootElement));
        ExpectedOriginalAction nulls = ParseExpectedOriginalAction(explicitNull.RootElement) ?? throw new InvalidOperationException("Explicit null action must remain an object.");
        if (nulls.OptionId != null || nulls.KanKind != null || nulls.AbortiveDraw != null || !nulls.HasOptionId || !nulls.HasKanKind || !nulls.HasAbortiveDraw)
            throw new InvalidOperationException("Schema-allowed explicit nulls were not preserved as present fields.");
        ExpectedOriginalAction canonicalDiscard = new()
        {
            Kind = "Discard", Tile = 17, Tiles = new[] { 17 }, HasTile = true, HasTiles = true,
            HasOptionId = true, HasKanKind = true, HasAbortiveDraw = true
        };
        ExpectedOriginalAction wrongKan = ParseExpectedOriginalAction(wrongInapplicableKanKind.RootElement)!;
        ExpectedOriginalAction wrongAbortive = ParseExpectedOriginalAction(wrongInapplicableAbortive.RootElement)!;
        if (SameCompleteOriginalAction(wrongKan, canonicalDiscard))
            throw new InvalidOperationException("Complete reference identity accepted inapplicable non-null KanKind on Discard.");
        if (SameCompleteOriginalAction(wrongAbortive, canonicalDiscard))
            throw new InvalidOperationException("Complete reference identity accepted inapplicable non-null AbortiveDraw on Discard.");

        Console.WriteLine("PASS model-reference schema self-test: valid=1 missingOptionId=1 missingTiles=1 wrongOptionIdType=1 explicitNulls=1 inapplicableKanKind=1 inapplicableAbortiveDraw=1");
        return 0;
    }

    private static void ExpectReferenceSchemaFailure(string requiredField, Action parse)
    {
        InvalidOperationException? rejected = null;
        try { parse(); }
        catch (InvalidOperationException ex) { rejected = ex; }
        if (rejected == null)
            throw new InvalidOperationException($"Reference schema negative unexpectedly accepted missing/invalid field '{requiredField}'.");
        if (!rejected.Message.Contains(requiredField, StringComparison.Ordinal))
            throw new InvalidOperationException($"Reference schema negative failed for wrong reason; expected field '{requiredField}', got '{rejected.Message}'.");
    }

    private static void RequireReferenceProperty(JsonElement parent, string name, params JsonValueKind[] allowedKinds)
    {
        if (!parent.TryGetProperty(name, out JsonElement value))
            throw new InvalidOperationException($"Reference selected_original_action missing required field '{name}'");
        if (!allowedKinds.Contains(value.ValueKind))
            throw new InvalidOperationException($"Reference selected_original_action field '{name}' has invalid type {value.ValueKind}");
    }

    private static bool MatchesDeclaredFields(ExpectedOriginalAction? expected, ExpectedOriginalAction? actual)
    {
        return expected != null && actual != null &&
            string.Equals(expected.Kind, actual.Kind, StringComparison.Ordinal) &&
            (!expected.Seat.HasValue || expected.Seat == actual.Seat) &&
            (!expected.HasTile || expected.Tile == actual.Tile) &&
            (!expected.HasOptionId || string.Equals(expected.OptionId, actual.OptionId, StringComparison.Ordinal)) &&
            (!expected.HasKanKind || string.Equals(expected.KanKind, actual.KanKind, StringComparison.Ordinal)) &&
            (!expected.HasAbortiveDraw || string.Equals(expected.AbortiveDraw, actual.AbortiveDraw, StringComparison.Ordinal)) &&
            (!expected.HasTiles || expected.Tiles.AsSpan().SequenceEqual(actual.Tiles));
    }

    private static bool SameCompleteOriginalAction(ExpectedOriginalAction? left, ExpectedOriginalAction? right)
    {
        if (left == null || right == null ||
            !string.Equals(left.Kind, right.Kind, StringComparison.Ordinal) || left.Tile != right.Tile ||
            !string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal) ||
            !left.Tiles.AsSpan().SequenceEqual(right.Tiles)) return false;
        bool kanApplies = string.Equals(left.Kind, LegalActionKind.Kan.ToString(), StringComparison.Ordinal);
        bool abortiveApplies = string.Equals(left.Kind, LegalActionKind.Other.ToString(), StringComparison.Ordinal);
        if (kanApplies && !string.Equals(left.KanKind, right.KanKind, StringComparison.Ordinal)) return false;
        if (!kanApplies && left.KanKind != null) return false;
        if (abortiveApplies && !string.Equals(left.AbortiveDraw, right.AbortiveDraw, StringComparison.Ordinal)) return false;
        if (!abortiveApplies && left.AbortiveDraw != null) return false;
        return true;
    }

    private static bool SameOriginalAction(ExpectedOriginalAction? left, ExpectedOriginalAction? right)
    {
        return left != null && right != null && left.Seat == right.Seat &&
            string.Equals(left.Kind, right.Kind, StringComparison.Ordinal) && left.Tile == right.Tile &&
            string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal) &&
            string.Equals(left.KanKind, right.KanKind, StringComparison.Ordinal) &&
            string.Equals(left.AbortiveDraw, right.AbortiveDraw, StringComparison.Ordinal) &&
            left.Tiles.AsSpan().SequenceEqual(right.Tiles);
    }

    private static void AssertFrozenOrdinaryIdentity(
        string sid,
        LegalActionOption chosen,
        BasicAiContext? basicContext,
        ExpectedOriginalAction? frozen,
        ExpectedOriginalAction? referenced)
    {
        if (!MatchesDeclaredFields(frozen, referenced))
        {
            throw new InvalidOperationException($"Frozen ordinary identity disagrees with the canonical reference on {sid}.");
        }
        AssertOrdinaryCandidateIdentity(sid, chosen, basicContext, frozen);
        if (!SameCompleteOriginalAction(referenced, ExpectedOriginalAction.FromCompleteCandidate(chosen, basicContext)))
            throw new InvalidOperationException($"Canonical complete candidate differs from reference identity on {sid}");
    }

    private static void AssertReferenceOrdinaryCandidateIdentity(
        string sid,
        LegalActionOption chosen,
        BasicAiContext? basicContext,
        LegalActionOption? canonicalReferenceSlot)
    {
        if (canonicalReferenceSlot == null || !SameCandidateIdentity(chosen, canonicalReferenceSlot))
            throw new InvalidOperationException($"Model-reference selected candidate differs from its canonical slot on {sid}");
        AssertOrdinaryCandidateIdentity(sid, chosen, basicContext, ExpectedOriginalAction.FromCompleteCandidate(canonicalReferenceSlot, basicContext));
    }

    private static void AssertOrdinaryCandidateIdentity(
        string sid,
        LegalActionOption chosen,
        BasicAiContext? basicContext,
        ExpectedOriginalAction? expected)
    {
        if (expected == null)
        {
            throw new InvalidOperationException($"Missing selected_original_action in reference outputs for ordinary sample {sid}");
        }
        if (expected.Seat.HasValue && chosen.Seat != expected.Seat.Value)
        {
            throw new InvalidOperationException($"Ordinary candidate Seat mismatch on {sid}: got={chosen.Seat}, expected={expected.Seat}");
        }
        if (expected.HasTile && chosen.Tile?.Value != expected.Tile)
            throw new InvalidOperationException($"Ordinary candidate Tile mismatch on {sid}: got={chosen.Tile?.Value}, expected={expected.Tile}");
        if (expected.HasOptionId && !string.Equals(chosen.OptionId, expected.OptionId, StringComparison.Ordinal))
            throw new InvalidOperationException($"Ordinary candidate OptionId mismatch on {sid}: got={chosen.OptionId}, expected={expected.OptionId}");
        if (expected.HasTiles && !chosen.Tiles.Select(t => t.Value).SequenceEqual(expected.Tiles))
            throw new InvalidOperationException($"Ordinary candidate Tiles mismatch on {sid}: got=[{string.Join(",", chosen.Tiles.Select(t => t.Value))}], expected=[{string.Join(",", expected.Tiles)}]");
        if (!string.Equals(chosen.Kind.ToString(), expected.Kind, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Ordinary candidate Kind mismatch on {sid}: got={chosen.Kind}, expected={expected.Kind}");
        }
        int? actualTile = chosen.Tile?.Value;
        if ((expected.HasTile || expected.Seat.HasValue) && actualTile != expected.Tile)
            throw new InvalidOperationException($"Ordinary candidate Tile mismatch on {sid}: got={actualTile}, expected={expected.Tile}");
        if (expected.HasOptionId && !string.Equals(chosen.OptionId, expected.OptionId, StringComparison.Ordinal))
            throw new InvalidOperationException($"Ordinary candidate OptionId mismatch on {sid}: got={chosen.OptionId}, expected={expected.OptionId}");
        int[] actualTiles = chosen.Tiles.Select(t => t.Value).ToArray();
        if (expected.HasTiles && !actualTiles.AsSpan().SequenceEqual(expected.Tiles))
            throw new InvalidOperationException($"Ordinary candidate Tiles mismatch on {sid}: got=[{string.Join(",", actualTiles)}], expected=[{string.Join(",", expected.Tiles)}]");

        string? actualKanKind = null;
        string? actualAbortive = null;
        if ((expected.HasKanKind || expected.HasAbortiveDraw) && basicContext != null && basicContext.TryGetFacts(chosen, out BasicCandidateFacts facts))
        {
            actualKanKind = facts.KanKind?.ToString();
            actualAbortive = facts.AbortiveDraw?.ToString();
        }
        if (expected.HasKanKind && !string.Equals(actualKanKind, expected.KanKind, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Ordinary candidate KanKind mismatch on {sid}: got={actualKanKind}, expected={expected.KanKind}");
        }
        if (expected.HasAbortiveDraw && !string.Equals(actualAbortive, expected.AbortiveDraw, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Ordinary candidate AbortiveDraw mismatch on {sid}: got={actualAbortive}, expected={expected.AbortiveDraw}");
        }
    }

    private static int? ReferenceArgmax(JsonElement tensor, float[] mask)
    {
        JsonElement values = tensor.GetProperty("values");
        if (values.ValueKind != JsonValueKind.Array || values.GetArrayLength() != mask.Length)
            throw new InvalidOperationException("Reference argmax tensor shape does not match candidate mask.");
        int best = -1;
        float bestValue = float.NegativeInfinity;
        for (int i = 0; i < mask.Length; i++)
        {
            float value = values[i].GetSingle();
            if (!float.IsFinite(value)) throw new InvalidOperationException($"Non-finite reference argmax value at slot {i}");
            if (mask[i] == 1.0f && (best < 0 || value > bestValue)) { best = i; bestValue = value; }
        }
        return best >= 0 ? best : (int?)null;
    }

    private static float[] ReadAndValidateReferenceTensor(string sid, string name, JsonElement refOuts, int expectedLength)
    {
        if (!refOuts.TryGetProperty(name, out JsonElement tensorEl))
        {
            throw new InvalidOperationException($"Reference output missing '{name}' on {sid}");
        }
        if (!tensorEl.TryGetProperty("dtype", out JsonElement dtypeEl) ||
            !string.Equals(dtypeEl.GetString(), "float32", StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Reference output '{name}' dtype mismatch on {sid}");
        }
        if (!tensorEl.TryGetProperty("shape", out JsonElement shapeEl) ||
            shapeEl.ValueKind != JsonValueKind.Array ||
            shapeEl.GetArrayLength() != 1 ||
            shapeEl[0].GetInt32() != expectedLength)
        {
            throw new InvalidOperationException($"Reference output '{name}' shape mismatch on {sid}: expected [{expectedLength}]");
        }
        JsonElement valuesEl = tensorEl.GetProperty("values");
        if (valuesEl.ValueKind != JsonValueKind.Array || valuesEl.GetArrayLength() != expectedLength)
        {
            throw new InvalidOperationException(
                $"Reference output '{name}' element count mismatch on {sid}: got={valuesEl.GetArrayLength()}, expected={expectedLength}");
        }

        var arr = new float[expectedLength];
        int i = 0;
        foreach (JsonElement item in valuesEl.EnumerateArray())
        {
            float v = item.GetSingle();
            if (!float.IsFinite(v))
            {
                throw new InvalidOperationException($"Non-finite reference float on {sid}/{name}[{i}]: {v}");
            }
            arr[i++] = v;
        }
        return arr;
    }

    private static bool SameCandidateIdentity(LegalActionOption left, LegalActionOption right)
    {
        if (left == null || right == null || left.Kind != right.Kind || left.Seat != right.Seat ||
            left.Tile != right.Tile || !string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal) ||
            left.Tiles.Count != right.Tiles.Count) return false;
        for (int i = 0; i < left.Tiles.Count; i++) if (left.Tiles[i] != right.Tiles[i]) return false;
        return true;
    }

    private static void AssertFrozenSelectionIdentity(SampleCaseData c)
    {
        if (c.IsOrdinary)
        {
            AiObservation observation = c.Observation ?? throw new InvalidOperationException($"Missing ordinary observation on {c.SampleId}");
            if (!c.FrozenSelectedIndex.HasValue || c.FrozenSelectedIndex.Value < 0 || c.FrozenSelectedIndex.Value >= observation.LegalActions.Count ||
                c.EncodedBuffers.LegalActionMask[c.FrozenSelectedIndex.Value] != 1.0f)
                throw new InvalidOperationException($"Frozen ordinary selected_index missing/out of range/inactive on {c.SampleId}");
            LegalActionOption frozenCandidate = observation.LegalActions[c.FrozenSelectedIndex.Value];
            AssertOrdinaryCandidateIdentity(c.SampleId, frozenCandidate, observation.BasicContext, c.FrozenAction);
        }
        else
        {
            AssertFrozenCheatIdentity(c);
        }
    }

    private static void AssertFrozenCheatIdentity(SampleCaseData c)
    {
        if (!c.FrozenSelectedIndex.HasValue)
            throw new InvalidOperationException($"Missing frozen selected_index on {c.SampleId}");
        int slot = c.FrozenSelectedIndex.Value;
        if (slot < 0 || slot >= c.EncodedBuffers.CheatOptionMask.Length || c.EncodedBuffers.CheatOptionMask[slot] != 1.0f)
            throw new InvalidOperationException($"Frozen cheat slot not active on {c.SampleId}");
        string? actualId = slot == 0 ? null : (slot - 1 < c.Opportunity!.Options.Count ? c.Opportunity.Options[slot - 1].OptionId : null);
        if (!string.Equals(actualId, c.FrozenSelectedOptionId, StringComparison.Ordinal))
            throw new InvalidOperationException($"Frozen cheat OptionId mismatch on {c.SampleId}");
    }

    private static void ValidateExpectedHeadSelection(
        string sid,
        bool isOrdinary,
        bool skipInference,
        int ordinarySlot,
        int cheatSlot,
        float[] ordinaryMask,
        float[] cheatMask)
    {
        if (ordinaryMask.Any(v => v != 0.0f && v != 1.0f) || cheatMask.Any(v => v != 0.0f && v != 1.0f))
            throw new InvalidOperationException($"Non-binary candidate mask in frozen decode on {sid}");
        if (skipInference)
        {
            if (ordinarySlot != -1 || cheatSlot != -1 || ordinaryMask.Any(v => v != 0.0f) || cheatMask.Any(v => v != 0.0f))
                throw new InvalidOperationException($"Skip-inference sample {sid} must not freeze a selected slot.");
            return;
        }

        if (isOrdinary)
        {
            if (ordinarySlot < 0 || ordinarySlot >= ordinaryMask.Length || ordinaryMask[ordinarySlot] != 1.0f || cheatSlot != -1)
                throw new InvalidOperationException($"Invalid frozen ordinary selection on {sid}: ord={ordinarySlot}, cheat={cheatSlot}");
        }
        else if (cheatSlot < 0 || cheatSlot >= cheatMask.Length || cheatMask[cheatSlot] != 1.0f || ordinarySlot != -1)
        {
            throw new InvalidOperationException($"Invalid frozen cheat selection on {sid}: ord={ordinarySlot}, cheat={cheatSlot}");
        }
    }

    private static byte[] CombineOutputs(AiEncodedBuffers buf)
    {
        byte[] bytes = new byte[(buf.OrdinaryLogits.Length + buf.CheatLogits.Length + buf.Value.Length) * 4];
        int offset = 0;
        Buffer.BlockCopy(buf.OrdinaryLogits, 0, bytes, offset, buf.OrdinaryLogits.Length * 4);
        offset += buf.OrdinaryLogits.Length * 4;
        Buffer.BlockCopy(buf.CheatLogits, 0, bytes, offset, buf.CheatLogits.Length * 4);
        offset += buf.CheatLogits.Length * 4;
        Buffer.BlockCopy(buf.Value, 0, bytes, offset, buf.Value.Length * 4);
        return bytes;
    }

    private static float MaxAbsDiff(float[] a, float[] b, string sid, string tensorName)
    {
        if (a.Length != b.Length)
        {
            throw new InvalidOperationException($"Tensor length mismatch on {sid}/{tensorName}: actual={a.Length}, reference={b.Length}");
        }
        float max = 0.0f;
        for (int i = 0; i < a.Length; i++)
        {
            if (!float.IsFinite(a[i]))
            {
                throw new InvalidOperationException($"Non-finite actual value on {sid}/{tensorName}[{i}]: {a[i]}");
            }
            if (!float.IsFinite(b[i]))
            {
                throw new InvalidOperationException($"Non-finite reference value on {sid}/{tensorName}[{i}]: {b[i]}");
            }
            float d = Math.Abs(a[i] - b[i]);
            if (!float.IsFinite(d))
            {
                throw new InvalidOperationException($"Non-finite diff on {sid}/{tensorName}[{i}]");
            }
            if (d > max) max = d;
        }
        return max;
    }

    private static (double P50, double P95, double P99, double Mean, double Max) ComputeLatencyStats(double[] values)
    {
        double[] sorted = (double[])values.Clone();
        Array.Sort(sorted);
        double sum = 0.0;
        for (int i = 0; i < sorted.Length; i++) sum += sorted[i];
        return (
            Percentile(sorted, 0.50),
            Percentile(sorted, 0.95),
            Percentile(sorted, 0.99),
            sum / sorted.Length,
            sorted[sorted.Length - 1]);
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        int idx = (int)Math.Ceiling(p * sorted.Length) - 1;
        idx = Math.Clamp(idx, 0, sorted.Length - 1);
        return sorted[idx];
    }

    private static string ResolveRepoRoot()
    {
        string? dir = Directory.GetCurrentDirectory();
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "AGENTS.md")) &&
                Directory.Exists(Path.Combine(dir, "tests", "ai-model-preflight-v1")))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        return Directory.GetCurrentDirectory();
    }

    private static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    private static string Sha256Bytes(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(bytes)).ToLowerInvariant();
    }
}
