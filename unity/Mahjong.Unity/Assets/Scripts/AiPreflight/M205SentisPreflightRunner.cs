using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;
using Unity.InferenceEngine;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Profiling;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class M205LatencyStats
    {
        public double P50Ms;
        public double P95Ms;
        public double P99Ms;
        public double MeanMs;
        public double MaxMs;
        public string AllocCounterName;
        public string AllocCounterStatus;
        public string AllocCounterReason;
        public string AllocThreadScope;
        public long AllocPositiveControlExpectedMinBytes;
        public long AllocPositiveControlMeasuredBytes;
        public bool AllocPositiveControlPassed;
        public double? GcAllocatedBytesPerCall;
        public long NetHeapGrowthBytesTotal;
        public long MonoUsedGrowthBytesTotal;
        public int GcGen0Collections;
        public int GcGen1Collections;
        public int GcGen2Collections;
        public int SamplingWindowCallCount;
        public double? FrameRecorderBytesPerCall;
    }

    public sealed class M205SentisSampleReport
    {
        public string SampleId;
        public bool SkipModelInference;
        public string Head;
        public double MaxAbsDiffOrdinary;
        public double MaxAbsDiffCheat;
        public double MaxAbsDiffValue;
        public int? SelectedSlot;
        public string InactiveHeadReason;
        public string RecoveredActionKind;
        public string RecoveredOptionId;
        public bool Passed;
    }

    public sealed class M205SentisPreflightSummary
    {
        public bool Passed;
        public string FailureReason;
        public string EnvironmentMode;
        public string Backend;
        public string ResourceDirectory;
        public string ModelId;
        public string ModelPurpose;
        public string OnnxFileName;
        public long OnnxBytes;
        public string OnnxSha256;
        public string ManifestSha256;
        public string SamplesSha256;
        public string ReferenceSha256;
        public string OutputDirectory;
        public string StatusFilePath;
        public string SummaryJsonPath;
        public string SummaryJsonSha256;
        public double GlobalMaxAbsDiff;
        public bool Pair01BitIdentical;
        public double ColdResourcesLoadMs;
        public double ColdFixtureParseMs;
        public double ColdIdentityVerifyMs;
        public double ColdModelLoadMs;
        public double ColdWorkerCreateMs;
        public double ColdTotalMs;
        public double Warmup5SamplesMs;
        public bool SchedulerBenchmarkEnabled;
        public M205LatencyStats ForwardStats;
        public M205LatencyStats EndToEndStats;
        public M205LatencyStats SchedulerStats;
        public int ValidSampleCount;
        public int BoundaryNegativeCount;
        public int LayerCount;
        public List<string> UniqueOperators;
        public bool LiveLocalHostPassed;
        public int LiveLocalHostWallAssigned;
        public int LiveLocalHostSeat0TotalWindows;
        public int LiveLocalHostSeat0ModelAccepted;
        public int LiveLocalHostSeat0FallbackCount;
        public int LiveLocalHostSeat0SoftTimeoutCount;
        public int LiveLocalHostSeat0AuthTimeoutCount;
        public int LiveLocalHostSeat0RejectedCount;
        public double FrameTimeP50Ms;
        public double FrameTimeP95Ms;
        public double FrameTimeMaxMs;
        public int FrameSamplesCount;
        public List<M205SentisSampleReport> Samples;
    }

    public static class M205SentisPreflightRunner
    {
        private const float MaskedLogitValue = -1000.0f;
        private const float ReferenceTolerance = 1e-4f;

        private sealed class ControllableMonotonicClock : IMonotonicClockWaiter
        {
            private readonly object _gate = new object();
            private readonly List<(long Target, TaskCompletionSource<bool> Tcs)> _waiters =
                new List<(long Target, TaskCompletionSource<bool> Tcs)>();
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
                var due = new List<TaskCompletionSource<bool>>();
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
            private readonly IModelInferenceSession _inner;
            private readonly TaskCompletionSource<bool> _entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<bool> _release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public DelayedWrapperSession(IModelInferenceSession inner) => _inner = inner;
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
                return await _inner.RunAsync(buffers, cancelHandle, CancellationToken.None).ConfigureAwait(false);
            }
        }

        private sealed class RecordingDatasetObserver : ILocalAiDatasetObserver
        {
            private readonly object _gate = new object();
            public List<LocalAiDatasetWindowTrace> Windows { get; } = new List<LocalAiDatasetWindowTrace>();
            public void OnWindowEvaluated(LocalAiDatasetWindowTrace trace) { lock (_gate) Windows.Add(trace); }
            public void OnRequestReconciled(LocalAiDatasetReconcileTrace trace) { }
        }

        internal sealed class ExpectedOriginalAction
        {
            public string Kind;
            public string KanKind;
            public string AbortiveDraw;
            public int? Tile;
            public string OptionId;
            public int? Seat;
            public int[] Tiles;
            public bool HasTile;
            public bool HasOptionId;
            public bool HasKanKind;
            public bool HasAbortiveDraw;
            public bool HasTiles;

            public static ExpectedOriginalAction FromCompleteCandidate(LegalActionOption candidate, BasicAiContext basicContext)
            {
                BasicCandidateFacts candidateFacts = null;
                if (basicContext != null && basicContext.TryGetFacts(candidate, out BasicCandidateFacts facts)) candidateFacts = facts;
                return new ExpectedOriginalAction
                {
                    Kind = candidate.Kind.ToString(),
                    Seat = candidate.Seat,
                    Tile = candidate.Tile.HasValue ? candidate.Tile.Value.Value : (int?)null,
                    OptionId = candidate.OptionId,
                    Tiles = candidate.Tiles.Select(t => t.Value).ToArray(),
                    HasTile = true,
                    HasOptionId = true,
                    HasTiles = true,
                    KanKind = candidateFacts != null ? candidateFacts.KanKind?.ToString() : null,
                    AbortiveDraw = candidateFacts != null ? candidateFacts.AbortiveDraw?.ToString() : null,
                    HasKanKind = candidate.Kind == LegalActionKind.Kan && candidateFacts != null && candidateFacts.KanKind.HasValue,
                    HasAbortiveDraw = candidate.Kind == LegalActionKind.Other && candidateFacts != null
                };
            }
        }

        private sealed class SampleCaseData
        {
            public string SampleId;
            public bool IsOrdinary;
            public bool SkipModelInference;
            public AiObservation Observation;
            public int ViewerSeat;
            public AiCheatOpportunity Opportunity;
            public ScoredCheatVisibleContext CheatVisibleContext;
            public int SpentThisRound;
            public AiEncodingTableContext EncodingContext;
            public AiCheatPolicy CheatPolicy;
            public CharacterStyle Style;
            public AiEncodedBuffers EncodedBuffers;
            public int? ExpectedOrdSlot;
            public int? ExpectedCheatSlot;
            public int? ReferenceOrdinaryArgmaxSlot;
            public int? ReferenceCheatArgmaxSlot;
            public int? FrozenSelectedIndex;
            public string FrozenSelectedOptionId;
            public ExpectedOriginalAction FrozenAction;
            public float[] RefOrdLogits;
            public float[] RefCheatLogits;
            public float[] RefValue;
            public ExpectedOriginalAction ExpectedAction;
            public ExpectedOriginalAction ReferenceSelectedAction;
            public string ExpectedSelectedOptionId;
        }

        private sealed class SampleAccuracyRow
        {
            public string SampleId;
            public bool SkipModelInference;
            public string Head;
            public float MaxAbsDiffOrdinary;
            public float MaxAbsDiffCheat;
            public float MaxAbsDiffValue;
            public int SelectedSlot;
            public string InactiveHeadReason;
            public string RecoveredActionKind;
            public string RecoveredOptionId;
            public bool Passed;
        }

#if UNITY_EDITOR
        internal static string GetEditorOnnxSourcePath(ModelAsset modelAsset)
        {
            if (modelAsset == null) throw new FileNotFoundException("Missing M2-05 imported ModelAsset.");
            string path = UnityEditor.AssetDatabase.GetAssetPath(modelAsset);
            if (!string.Equals(Path.GetExtension(path), ".onnx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("M2-05 ModelAsset must be imported from an ONNX file.");
            return Path.GetFullPath(Path.Combine(Application.dataPath, "..", path));
        }

        public static bool VerifyEditorOnnxAssetImport(string assetPath)
        {
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<ModelAsset>(assetPath);
            if (asset == null) return false;
            Model model = ModelLoader.Load(asset);
            return model != null && model.inputs.Count == 7 && model.outputs.Count == 3 && model.layers.Count > 0;
        }
#endif

        internal const string DefaultResourceDirectory = "M205Preflight";
        internal const string ModelResourcePath = "M205Preflight/mahjong_preflight_v1";
        internal const string ManifestResourcePath = "M205Preflight/model_manifest.v1";
        internal const string OnnxStreamingAssetPath = ModelResourcePath + ".onnx";
        private const int OnnxReadTimeoutSeconds = 10;

        public static IEnumerator RunCoroutine(
            string outputDirectory,
            string environmentMode,
            int benchmarkIterations,
            bool runAsyncSchedulerAndLiveHost,
            Action<M205SentisPreflightSummary> onCompleted)
        {
            return RunCoroutine(
                outputDirectory,
                environmentMode,
                benchmarkIterations,
                runAsyncSchedulerAndLiveHost,
                DefaultResourceDirectory,
                onCompleted);
        }

        public static IEnumerator RunCoroutine(
            string outputDirectory,
            string environmentMode,
            int benchmarkIterations,
            bool runAsyncSchedulerAndLiveHost,
            string resourceDirectory,
            Action<M205SentisPreflightSummary> onCompleted)
        {
            return RunCoroutine(
                outputDirectory,
                environmentMode,
                benchmarkIterations,
                runAsyncSchedulerAndLiveHost,
                resourceDirectory,
                runSchedulerBenchmark: false,
                onCompleted);
        }

        public static IEnumerator RunCoroutine(
            string outputDirectory,
            string environmentMode,
            int benchmarkIterations,
            bool runAsyncSchedulerAndLiveHost,
            string resourceDirectory,
            bool runSchedulerBenchmark,
            Action<M205SentisPreflightSummary> onCompleted)
        {
            string normalizedResourceDir = M205PreflightArgParser.ValidateRelativeResourceDirectory(
                string.IsNullOrWhiteSpace(resourceDirectory) ? DefaultResourceDirectory : resourceDirectory,
                out string resDirErr);

            var summary = new M205SentisPreflightSummary
            {
                Passed = false,
                EnvironmentMode = environmentMode,
                ResourceDirectory = normalizedResourceDir ?? resourceDirectory,
                SchedulerBenchmarkEnabled = runSchedulerBenchmark,
                OutputDirectory = outputDirectory,
                UniqueOperators = new List<string>(),
                Samples = new List<M205SentisSampleReport>()
            };

            if (resDirErr != null)
            {
                summary.FailureReason = resDirErr;
                onCompleted?.Invoke(summary);
                yield break;
            }

            var frameTimesMs = new List<double>(256);

            // Collect baseline frames before preflight
            for (int f = 0; f < 10; f++)
            {
                yield return null;
                frameTimesMs.Add(Time.unscaledDeltaTime * 1000.0);
            }

            Task<M205SentisPreflightSummary> task = RunCoreAsync(
                outputDirectory,
                environmentMode,
                benchmarkIterations,
                runAsyncSchedulerAndLiveHost,
                normalizedResourceDir,
                runSchedulerBenchmark,
                frameTimesMs);

            while (!task.IsCompleted)
            {
                yield return null;
                frameTimesMs.Add(Time.unscaledDeltaTime * 1000.0);
            }

            // Collect post-preflight frames only if core run succeeded (do not overwrite existing directory on failure)
            bool coreSucceeded = false;
            try
            {
                summary = task.GetAwaiter().GetResult();
                coreSucceeded = summary != null && summary.Passed;
            }
            catch (Exception ex)
            {
                summary.Passed = false;
                summary.FailureReason = ex.GetType().Name + ": " + ex.Message;
            }

            if (coreSucceeded)
            {
                for (int f = 0; f < 10; f++)
                {
                    yield return null;
                    frameTimesMs.Add(Time.unscaledDeltaTime * 1000.0);
                }

                try
                {
                    WriteSummaryReportWithFrames(summary, frameTimesMs);
                }
                catch (Exception ex)
                {
                    summary.Passed = false;
                    summary.FailureReason = ex.GetType().Name + ": " + ex.Message;
                }
            }

            onCompleted?.Invoke(summary);
        }

        private static async Task<M205SentisPreflightSummary> RunCoreAsync(
            string outputDirectory,
            string environmentMode,
            int benchmarkIterations,
            bool runAsyncSchedulerAndLiveHost,
            string resourceDirectory,
            bool runSchedulerBenchmark,
            List<double> frameTimesMs)
        {
            if (string.IsNullOrWhiteSpace(outputDirectory))
                throw new ArgumentException("Output directory is required.", nameof(outputDirectory));

            string outDir = Path.GetFullPath(outputDirectory);
            if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            {
                throw new InvalidOperationException("REFUSE_OVERWRITE_EXISTING_OUTPUT: " + outDir);
            }

            // 1. Load Resources (4 Resources.Load calls timed separately from JSON parsing & identity checks, matching M2-06 cold boundary)
            long resJsonT0 = Stopwatch.GetTimestamp();
            TextAsset manifestText = Resources.Load<TextAsset>(resourceDirectory + "/model_manifest.v1");
            TextAsset samplesText = Resources.Load<TextAsset>(resourceDirectory + "/samples.v1");
            TextAsset refText = Resources.Load<TextAsset>(resourceDirectory + "/reference_outputs.v1");
            long resJsonT1 = Stopwatch.GetTimestamp();
            if (manifestText == null || samplesText == null || refText == null)
            {
                throw new FileNotFoundException(
                    $"Missing preflight Resources under '{resourceDirectory}': manifest={(manifestText != null)}, samples={(samplesText != null)}, ref={(refText != null)}");
            }

            long parseT0 = Stopwatch.GetTimestamp();
            JsonNode manifestRoot = M205SentisJson.Parse(manifestText.text);
            JsonNode samplesRoot = M205SentisJson.Parse(samplesText.text);
            JsonNode refRoot = M205SentisJson.Parse(refText.text);
            string onnxFileName = ResolveOnnxArtifactFileName(manifestRoot);
            string onnxStem = Path.GetFileNameWithoutExtension(onnxFileName);
            long parseT1 = Stopwatch.GetTimestamp();

            long resModelT0 = Stopwatch.GetTimestamp();
            ModelAsset modelAsset = Resources.Load<ModelAsset>(resourceDirectory + "/" + onnxStem);
            long resModelT1 = Stopwatch.GetTimestamp();

            double resourcesLoadMs = ((resJsonT1 - resJsonT0) + (resModelT1 - resModelT0)) * 1000.0 / Stopwatch.Frequency;
            double fixtureParseMs = (parseT1 - parseT0) * 1000.0 / Stopwatch.Frequency;

            if (modelAsset == null)
            {
                throw new FileNotFoundException(
                    $"Missing preflight ModelAsset at Resources/{resourceDirectory}/{onnxStem}");
            }

            long idVerifyT0 = Stopwatch.GetTimestamp();
            string actualManifestSha = Sha256Bytes(manifestText.bytes);
            string actualSamplesSha = Sha256Bytes(samplesText.bytes);
            string actualRefSha = Sha256Bytes(refText.bytes);
            ValidateManifestAndReferenceIdentities(manifestRoot, samplesRoot, refRoot, actualSamplesSha, actualRefSha);

#if UNITY_EDITOR
            string onnxSource = GetEditorOnnxSourcePath(modelAsset);
#else
            string onnxSource = Application.streamingAssetsPath.TrimEnd('/', '\\') + "/" + resourceDirectory + "/" + onnxFileName;
#endif
            if (!string.Equals(Path.GetFileName(onnxSource), onnxFileName, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Packaged ONNX filename mismatch: expected={onnxFileName}, actual={Path.GetFileName(onnxSource)}");
            }
            byte[] onnxBytes = await LoadPackagedOnnxBytesAsync(onnxSource);
            VerifyOnnxBytesAgainstManifest(onnxBytes, manifestRoot);
            string actualOnnxSha = Sha256Bytes(onnxBytes);
            long idVerifyT1 = Stopwatch.GetTimestamp();
            double identityVerifyMs = (idVerifyT1 - idVerifyT0) * 1000.0 / Stopwatch.Frequency;
            string modelVersion = manifestRoot.GetProperty("model_id").GetString();
            string modelPurpose = manifestRoot.TryGetProperty("purpose", out JsonNode purposeEl) && purposeEl.Kind == JsonKind.String
                ? purposeEl.GetString()
                : string.Empty;

            bool mahjongAiClean = !typeof(AiFeatureEncoder).Assembly.GetReferencedAssemblies()
                .Any(a => a.Name != null &&
                          (a.Name.IndexOf("InferenceEngine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           a.Name.IndexOf("Sentis", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           a.Name.IndexOf("OnnxRuntime", StringComparison.OrdinalIgnoreCase) >= 0 ||
                           a.Name.IndexOf("UnityEngine", StringComparison.OrdinalIgnoreCase) >= 0));
            if (!mahjongAiClean)
            {
                throw new InvalidOperationException("Mahjong.Ai assembly must remain pure managed.");
            }

            ITimedModelInferenceSession session;
            double coldModelLoadMs;
            double coldWorkerCreateMs;
            string backendLabel;
            int layerCount = 0;
            List<string> uniqueOperators = new List<string>();
            if (IsOrtPreflightRequested())
            {
                long tOrt0 = Stopwatch.GetTimestamp();
                var ortSession = new OrtModelInferenceSession(
                    onnxBytes,
                    modelVersion,
                    SentisModelInferenceSession.ComputeModelFingerprint(modelAsset));
                coldModelLoadMs = (Stopwatch.GetTimestamp() - tOrt0) * 1000.0 / Stopwatch.Frequency;
                coldWorkerCreateMs = 0.0;
                backendLabel = $"Microsoft.ML.OnnxRuntime {ortSession.RuntimeVersion} CPUExecutionProvider (IntraOp=1)";
                session = ortSession;
            }
            else
            {
                var sentisSession = new SentisModelInferenceSession(modelAsset, modelVersion);
                coldModelLoadMs = sentisSession.Inspection.ModelLoadMs;
                coldWorkerCreateMs = sentisSession.Inspection.WorkerCreateMs;
                backendLabel = "Unity.InferenceEngine (Sentis 2.4.1) BackendType.CPU";
                layerCount = sentisSession.Inspection.LayerCount;
                uniqueOperators = new List<string>(sentisSession.Inspection.UniqueOperators);
                session = sentisSession;
            }
            using (session)
            {
            double coldTotalMs = resourcesLoadMs + coldModelLoadMs + coldWorkerCreateMs;

            // 2. Build all 14 contract samples via production AiFeatureEncoder
            var refById = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
            foreach (JsonNode r in refRoot.GetProperty("samples").EnumerateArray())
            {
                refById[r.GetProperty("sample_id").GetString()] = r;
            }

            var cases = new List<SampleCaseData>();
            foreach (JsonNode sample in samplesRoot.GetProperty("samples").EnumerateArray())
            {
                string sid = sample.GetProperty("sample_id").GetString();
                JsonNode vis = sample.GetProperty("visible_input");
                JsonNode expDec = sample.GetProperty("expected_decode_and_fallback");
                JsonNode expTensors = sample.GetProperty("expected_tensors");
                bool skipInf = expDec.TryGetProperty("skip_model_inference", out JsonNode sk) && !sk.IsNull && sk.GetBoolean();
                bool isOrdinary = string.Equals(expDec.GetProperty("head").GetString(), "ordinary", StringComparison.Ordinal);

                var buffers = new AiEncodedBuffers();
                AiFeatureEncodingResult encRes;
                AiObservation obs = null;
                AiCheatOpportunity opp = null;
                ScoredCheatVisibleContext visCtx = null;
                int spent = 0;
                AiEncodingTableContext encCtx = null;
                AiCheatPolicy policy = null;
                CharacterStyle style;

                AiTensorContractVersion expectedVer = string.Equals(sid, "S11_version_and_capability_incompatibility", StringComparison.Ordinal)
                    ? new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1)
                    : AiTensorContractVersion.Current;

                if (isOrdinary)
                {
                    (obs, encCtx, style) = BuildOrdinaryInput(sample, vis);
                    encRes = AiFeatureEncoder.EncodeOrdinary(obs, buffers.AsInputSpans(), encCtx, style, expectedVer);
                }
                else
                {
                    (opp, visCtx, spent, encCtx, policy, style) = BuildCheatInput(sample, vis);
                    encRes = AiFeatureEncoder.EncodeCheat(opp, visCtx, spent, buffers.AsInputSpans(), encCtx, policy, style, expectedVer);
                }

                if (skipInf)
                {
                    if (!encRes.SkipModelInference)
                    {
                        throw new InvalidOperationException("Expected SkipModelInference=true for " + sid);
                    }
                }
                else
                {
                    if (!encRes.IsSuccess)
                    {
                        throw new InvalidOperationException($"AiFeatureEncoder failed for {sid}: {encRes.ReasonCode}");
                    }
                    VerifyEncodedTensorSha(sid, "board_features", buffers.BoardFeatures, expTensors);
                    VerifyEncodedTensorSha(sid, "legal_action_features", buffers.LegalActionFeatures, expTensors);
                    VerifyEncodedTensorSha(sid, "legal_action_mask", buffers.LegalActionMask, expTensors);
                    VerifyEncodedTensorSha(sid, "cheat_context", buffers.CheatContext, expTensors);
                    VerifyEncodedTensorSha(sid, "character_style", buffers.CharacterStyle, expTensors);
                    VerifyEncodedTensorSha(sid, "cheat_option_features", buffers.CheatOptionFeatures, expTensors);
                    VerifyEncodedTensorSha(sid, "cheat_option_mask", buffers.CheatOptionMask, expTensors);
                }

                JsonNode refItem = refById[sid];
                JsonNode refOuts = refItem.GetProperty("outputs");
                JsonNode frozenRefActionNode = refItem.TryGetProperty("selected_original_action", out JsonNode actionRefNode) && !actionRefNode.IsNull
                    ? actionRefNode : null;
                ExpectedOriginalAction referenceSelectedAction = frozenRefActionNode != null ? ParseExpectedOriginalAction(refItem) : null;
                int? expOrdSlot = !refItem.GetProperty("ordinary_selected_slot").IsNull ? (int?)refItem.GetProperty("ordinary_selected_slot").GetInt32() : null;
                int? expCheatSlot = !refItem.GetProperty("cheat_selected_slot").IsNull ? (int?)refItem.GetProperty("cheat_selected_slot").GetInt32() : null;
                string expOptId = refItem.GetProperty("selected_original_option_id").IsNull ? null : refItem.GetProperty("selected_original_option_id").GetString();
                JsonNode frozenDecode = expDec;
                int? frozenIndex = frozenDecode.TryGetProperty("selected_index", out JsonNode frozenIndexNode) && !frozenIndexNode.IsNull ? frozenIndexNode.GetInt32() : (int?)null;
                string frozenOptionId = OptStr(frozenDecode, "expected_original_option_id");
                ExpectedOriginalAction frozenAction = frozenDecode.TryGetProperty("expected_original_action", out JsonNode frozenActionNode) && !frozenActionNode.IsNull
                    ? ParseFrozenOriginalAction(frozenActionNode) : null;
                int? ordinaryReferenceArgmax = isOrdinary ? ReferenceArgmax(refOuts.GetProperty("ordinary_logits"), buffers.LegalActionMask) : null;
                int? cheatReferenceArgmax = !isOrdinary ? ReferenceArgmax(refOuts.GetProperty("cheat_logits"), buffers.CheatOptionMask) : null;
                if (!skipInf && (!frozenIndex.HasValue || frozenIndex.Value < 0 ||
                    (isOrdinary ? !expOrdSlot.HasValue : !expCheatSlot.HasValue)))
                    throw new InvalidOperationException($"Required frozen selected_index missing/out of range on {sid}");
                ValidateExpectedHeadSelection(sid, isOrdinary, skipInf, expOrdSlot ?? -1, expCheatSlot ?? -1,
                    buffers.LegalActionMask, buffers.CheatOptionMask);
                if (!skipInf)
                {
                    if (!frozenIndex.HasValue) throw new InvalidOperationException($"Missing frozen selected_index on {sid}");
                    if (isOrdinary)
                    {
                        if (frozenIndex.Value < 0 || frozenIndex.Value >= obs.LegalActions.Count)
                            throw new InvalidOperationException($"Frozen ordinary selected_index out of range on {sid}");
                        if (buffers.LegalActionMask[frozenIndex.Value] != 1.0f)
                        throw new InvalidOperationException($"Frozen ordinary selected_index inactive on {sid}");
                    ExpectedOriginalAction completeFrozen = ExpectedOriginalAction.FromCompleteCandidate(obs.LegalActions[frozenIndex.Value], obs.BasicContext);
                    AssertFrozenOrdinaryIdentity(sid, obs.LegalActions[frozenIndex.Value], obs.BasicContext, frozenAction, completeFrozen);
                    }
                    else
                    {
                        string actualFrozenId = frozenIndex.Value == 0 ? null : (frozenIndex.Value > 0 && frozenIndex.Value - 1 < opp.Options.Count ? opp.Options[frozenIndex.Value - 1].OptionId : null);
                        if (frozenIndex.Value < 0 || frozenIndex.Value >= buffers.CheatOptionMask.Length || buffers.CheatOptionMask[frozenIndex.Value] != 1.0f ||
                            !string.Equals(actualFrozenId, frozenOptionId, StringComparison.Ordinal))
                            throw new InvalidOperationException($"Frozen cheat selected_index/OptionId mismatch on {sid}");
                    }
                }

                cases.Add(new SampleCaseData
                {
                    SampleId = sid,
                    IsOrdinary = isOrdinary,
                    SkipModelInference = skipInf,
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
                    ReferenceOrdinaryArgmaxSlot = ordinaryReferenceArgmax,
                    ReferenceCheatArgmaxSlot = cheatReferenceArgmax,
                    FrozenSelectedIndex = frozenIndex,
                    FrozenSelectedOptionId = frozenOptionId,
                    FrozenAction = frozenAction,
                    RefOrdLogits = ReadAndValidateReferenceTensor(sid, "ordinary_logits", refOuts, AiFeatureEncoder.OrdinaryMaxActions),
                    RefCheatLogits = ReadAndValidateReferenceTensor(sid, "cheat_logits", refOuts, AiFeatureEncoder.CheatTotalSlots),
                    RefValue = ReadAndValidateReferenceTensor(sid, "value", refOuts, 1),
                    ExpectedAction = ParseExpectedOriginalAction(refItem),
                    ReferenceSelectedAction = referenceSelectedAction,
                    ExpectedSelectedOptionId = expOptId,
                });
            }

            SampleCaseData[] validCases = cases.Where(c => !c.SkipModelInference).ToArray();

            // 3. Warmup (5 samples)
            UnityEngine.Debug.Log("[M205] Stage 3: Warmup");
            long warmT0 = Stopwatch.GetTimestamp();
            for (int w = 0; w < 5; w++)
            {
                using IModelInferenceCancelHandle h = session.CreateCancelHandle();
                SampleCaseData c = validCases[w % validCases.Length];
                ModelInferenceOutcome outc = await session.RunAsync(c.EncodedBuffers, h, CancellationToken.None);
                if (outc.Status != ModelInferenceStatus.Succeeded)
                {
                    throw new InvalidOperationException($"Sentis warmup failed on {c.SampleId}: {outc.ReasonCode}");
                }
            }
            long warmT1 = Stopwatch.GetTimestamp();
            double warmup5Ms = (warmT1 - warmT0) * 1000.0 / Stopwatch.Frequency;

            // 4. Contract Sample Verification (outputs vs ref <= 1e-4, masks, padding -1000, inactive head, candidate recovery, PAIR-01)
            UnityEngine.Debug.Log("[M205] Stage 4: Contract Sample Verification");
            double globalMaxAbsDiff = 0.0;
            byte[] s09aOut = null;
            byte[] s09bOut = null;
            var sampleReports = new List<M205SentisSampleReport>(cases.Count);

            foreach (SampleCaseData c in cases)
            {
                if (c.SkipModelInference)
                {
                    bool ordOk = AiLogitDecoder.TrySelectOrdinaryIndex(c.RefOrdLogits, c.EncodedBuffers.LegalActionMask, null, out _, out string ordErr);
                    bool cheatOk = AiLogitDecoder.TrySelectCheatSlot(c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask, null, out _, out string cheatErr);
                    if (ordOk || cheatOk)
                    {
                        throw new InvalidOperationException("Decoder unexpectedly accepted boundary skip sample " + c.SampleId);
                    }
                    AssertMaskedLogitsStrict(c.SampleId, "ref_ordinary", c.RefOrdLogits, c.EncodedBuffers.LegalActionMask);
                    AssertMaskedLogitsStrict(c.SampleId, "ref_cheat", c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask);
                    sampleReports.Add(new M205SentisSampleReport
                    {
                        SampleId = c.SampleId,
                        SkipModelInference = true,
                        Head = c.IsOrdinary ? "ordinary" : "cheat",
                        InactiveHeadReason = ordErr,
                        Passed = true
                    });
                    continue;
                }

                c.EncodedBuffers.ClearOutputs();
                using IModelInferenceCancelHandle cancelHandle = session.CreateCancelHandle();
                ModelInferenceOutcome res = await session.RunAsync(c.EncodedBuffers, cancelHandle, CancellationToken.None);
                if (res.Status != ModelInferenceStatus.Succeeded)
                {
                    throw new InvalidOperationException($"Sentis inference failed on {c.SampleId}: {res.ReasonCode}");
                }

                AssertOutputVector(c.SampleId, "ordinary_logits", c.EncodedBuffers.OrdinaryLogits, AiFeatureEncoder.OrdinaryMaxActions);
                AssertOutputVector(c.SampleId, "cheat_logits", c.EncodedBuffers.CheatLogits, AiFeatureEncoder.CheatTotalSlots);
                AssertOutputVector(c.SampleId, "value", c.EncodedBuffers.Value, 1);

                float dOrd = MaxAbsDiff(c.EncodedBuffers.OrdinaryLogits, c.RefOrdLogits, c.SampleId, "ordinary_logits");
                float dCheat = MaxAbsDiff(c.EncodedBuffers.CheatLogits, c.RefCheatLogits, c.SampleId, "cheat_logits");
                float dVal = MaxAbsDiff(c.EncodedBuffers.Value, c.RefValue, c.SampleId, "value");
                float dMax = Math.Max(dOrd, Math.Max(dCheat, dVal));
                globalMaxAbsDiff = Math.Max(globalMaxAbsDiff, dMax);
                if (dMax > ReferenceTolerance)
                {
                    throw new InvalidOperationException($"Sentis reference diff exceeded tolerance on {c.SampleId}: {dMax} (ord={dOrd}, cheat={dCheat}, val={dVal})");
                }

                AssertMaskedLogitsStrict(c.SampleId, "ordinary", c.EncodedBuffers.OrdinaryLogits, c.EncodedBuffers.LegalActionMask);
                AssertMaskedLogitsStrict(c.SampleId, "cheat", c.EncodedBuffers.CheatLogits, c.EncodedBuffers.CheatOptionMask);
                AssertMaskedLogitsStrict(c.SampleId, "ref_ordinary", c.RefOrdLogits, c.EncodedBuffers.LegalActionMask);
                AssertMaskedLogitsStrict(c.SampleId, "ref_cheat", c.RefCheatLogits, c.EncodedBuffers.CheatOptionMask);

                bool ordDecoded = AiLogitDecoder.TrySelectOrdinaryIndex(c.EncodedBuffers.OrdinaryLogits, c.EncodedBuffers.LegalActionMask, res.SelectedSlot, out int ordIdx, out string ordReason);
                bool cheatDecoded = AiLogitDecoder.TrySelectCheatSlot(c.EncodedBuffers.CheatLogits, c.EncodedBuffers.CheatOptionMask, res.SelectedSlot, out int cheatIdx, out string cheatReason);

                int chosenSlot;
                string inactiveReason;
                string recKind = null;
                string recOptionId = null;

                if (c.IsOrdinary)
                {
                    if (!ordDecoded || cheatDecoded || cheatReason != "NO_VALID_MASK_SLOT")
                    {
                        throw new InvalidOperationException($"Ordinary model-reference argmax failed to decode on {c.SampleId}: ord={ordDecoded}/{ordIdx}, cheat={cheatDecoded}/{cheatReason}");
                    }
                    LegalActionOption chosen = c.Observation.LegalActions[ordIdx];
                    if (!c.ExpectedOrdSlot.HasValue)
                        throw new InvalidOperationException($"Reference ordinary selected slot missing on {c.SampleId}");
                    ValidateReferenceCandidateBinding(c.SampleId, c.Observation.LegalActions,
                        c.EncodedBuffers.LegalActionMask, c.ExpectedOrdSlot.Value, ordIdx);
                    ValidateReferenceArgmaxIndex(c.SampleId, c.ReferenceOrdinaryArgmaxSlot ?? -1, ordIdx);
                    AssertReferenceOrdinaryCandidateIdentity(c.SampleId, chosen, c.Observation.BasicContext,
                        c.Observation.LegalActions[c.ExpectedOrdSlot.Value], c.ExpectedOrdSlot.Value, ordIdx);
                    ExpectedOriginalAction completeModelAction = ExpectedOriginalAction.FromCompleteCandidate(chosen, c.Observation.BasicContext);
                    if (!SameCompleteOriginalAction(c.ReferenceSelectedAction, completeModelAction))
                        throw new InvalidOperationException($"Model-reference selected_original_action mismatch on {c.SampleId}");
                    if (chosen.Seat != c.ViewerSeat)
                        throw new InvalidOperationException($"Model-reference candidate Seat does not match frozen viewer seat on {c.SampleId}");
                    if (!c.FrozenSelectedIndex.HasValue || c.FrozenSelectedIndex.Value < 0 || c.FrozenSelectedIndex.Value >= c.Observation.LegalActions.Count)
                        throw new InvalidOperationException($"Frozen ordinary selected_index is missing/out of range on {c.SampleId}");
                    if (c.EncodedBuffers.LegalActionMask[c.FrozenSelectedIndex.Value] != 1.0f)
                        throw new InvalidOperationException($"Frozen ordinary selected_index is inactive on {c.SampleId}");
                    ExpectedOriginalAction completeFrozenCandidate = ExpectedOriginalAction.FromCompleteCandidate(
                        c.Observation.LegalActions[c.FrozenSelectedIndex.Value], c.Observation.BasicContext);
                    AssertFrozenOrdinaryIdentity(c.SampleId, c.Observation.LegalActions[c.FrozenSelectedIndex.Value],
                        c.Observation.BasicContext, c.FrozenAction, completeFrozenCandidate);
                    chosenSlot = ordIdx;
                    inactiveReason = cheatReason;
                    recKind = chosen.Kind.ToString();
                    recOptionId = chosen.OptionId;
                }
                else
                {
                    if (c.ExpectedAction != null)
                    {
                        throw new InvalidOperationException($"Expected null selected_original_action on cheat sample {c.SampleId}");
                    }
                    if (!cheatDecoded || ordDecoded || ordReason != "NO_VALID_MASK_SLOT")
                    {
                        throw new InvalidOperationException($"Cheat model-reference argmax failed to decode on {c.SampleId}: cheat={cheatDecoded}/{cheatIdx}, ord={ordDecoded}/{ordReason}");
                    }
                    ValidateReferenceArgmaxIndex(c.SampleId, c.ReferenceCheatArgmaxSlot ?? -1, cheatIdx);
                    if (cheatIdx != c.ExpectedCheatSlot)
                        throw new InvalidOperationException($"Reference cheat slot mismatch on {c.SampleId}: model={cheatIdx}, slot={c.ExpectedCheatSlot}");
                    if (c.FrozenSelectedIndex.HasValue)
                    {
                        int frozenSlot = c.FrozenSelectedIndex.Value;
                        string frozenId = frozenSlot == 0 ? null : (frozenSlot > 0 && frozenSlot - 1 < c.Opportunity.Options.Count ? c.Opportunity.Options[frozenSlot - 1].OptionId : null);
                        if (frozenSlot < 0 || frozenSlot >= c.EncodedBuffers.CheatOptionMask.Length || c.EncodedBuffers.CheatOptionMask[frozenSlot] != 1.0f ||
                            !string.Equals(frozenId, c.FrozenSelectedOptionId, StringComparison.Ordinal))
                            throw new InvalidOperationException($"Frozen cheat selected candidate identity mismatch on {c.SampleId}");
                    }
                    if (cheatIdx >= 1)
                    {
                        string optId = c.Opportunity.Options[cheatIdx - 1].OptionId;
                        if (!string.Equals(optId, c.ExpectedSelectedOptionId, StringComparison.Ordinal))
                        {
                            throw new InvalidOperationException($"Cheat option ID mismatch on {c.SampleId}: got={optId}, expected={c.ExpectedSelectedOptionId}");
                        }
                        recOptionId = optId;
                    }
                    else if (c.ExpectedSelectedOptionId != null)
                    {
                        throw new InvalidOperationException($"Cheat slot 0 selected on {c.SampleId}, expected non-null option {c.ExpectedSelectedOptionId}");
                    }
                    chosenSlot = cheatIdx;
                    inactiveReason = ordReason;
                }

                sampleReports.Add(new M205SentisSampleReport
                {
                    SampleId = c.SampleId,
                    SkipModelInference = false,
                    Head = c.IsOrdinary ? "ordinary" : "cheat",
                    MaxAbsDiffOrdinary = dOrd,
                    MaxAbsDiffCheat = dCheat,
                    MaxAbsDiffValue = dVal,
                    SelectedSlot = chosenSlot,
                    InactiveHeadReason = inactiveReason,
                    RecoveredActionKind = recKind,
                    RecoveredOptionId = recOptionId,
                    Passed = true
                });

                if (c.SampleId == "S09A_hidden_state_invariance_world_a") s09aOut = CombineOutputs(c.EncodedBuffers);
                else if (c.SampleId == "S09B_hidden_state_invariance_world_b") s09bOut = CombineOutputs(c.EncodedBuffers);
            }

            if (s09aOut == null || s09bOut == null || !s09aOut.AsSpan().SequenceEqual(s09bOut))
            {
                throw new InvalidOperationException("PAIR-01 S09A vs S09B Sentis outputs are not bit-identical.");
            }
            bool pair01BitIdentical = true;

            // 5. Negative Matrix
            UnityEngine.Debug.Log("[M205] Stage 5: Negative Matrix");
            await VerifyNegativeMatrixAsync(modelAsset, validCases[0]);

            // 6. M2-03 Scheduler + Live LocalTableHost Round
            UnityEngine.Debug.Log("[M205] Stage 6: M2-03 Scheduler");
            int liveWallAssigned = 0;
            int liveSeat0TotalWindows = 0;
            int liveSeat0ModelAccepted = 0;
            int liveSeat0FallbackCount = 0;
            int liveSeat0SoftTimeoutCount = 0;
            int liveSeat0AuthTimeoutCount = 0;
            int liveSeat0RejectedCount = 0;
            bool liveHostPassed = false;
            await VerifyM203SchedulerAsync(session, validCases, runAsyncSchedulerAndLiveHost);
            if (runAsyncSchedulerAndLiveHost)
            {
                UnityEngine.Debug.Log("[M205] Stage 6b: Live LocalTableHost");
                (liveWallAssigned, liveSeat0TotalWindows, liveSeat0ModelAccepted, liveSeat0FallbackCount, liveSeat0SoftTimeoutCount, liveSeat0AuthTimeoutCount, liveSeat0RejectedCount) =
                    await VerifyLiveLocalHostAsync(session);
                liveHostPassed = true;
            }

            // 7. Steady-State Benchmark (Forward-only & End-to-end)
            UnityEngine.Debug.Log("[M205] Stage 7: Steady-State Benchmark");
            for (int w = 0; w < 10; w++)
            {
                using IModelInferenceCancelHandle h = session.CreateCancelHandle();
                await session.RunAsync(validCases[w % validCases.Length].EncodedBuffers, h, CancellationToken.None);
            }

            double[] forwardLatencies = new double[benchmarkIterations];
            double[] e2eLatencies = new double[benchmarkIterations];
            var benchBuffers = new AiEncodedBuffers();

            AllocCounterProbe allocProbe = ProbeAllocationCounter();
            int startThreadIdFwd = Thread.CurrentThread.ManagedThreadId;

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int gen0BeforeFwd = GC.CollectionCount(0);
            int gen1BeforeFwd = GC.CollectionCount(1);
            int gen2BeforeFwd = GC.CollectionCount(2);
            long memBeforeFwd = GC.GetTotalMemory(false);
            long monoBeforeFwd = Profiler.GetMonoUsedSizeLong();
            long allocBeforeFwd = allocProbe.CanUseThreadAllocatedBytes ? GC.GetAllocatedBytesForCurrentThread() : 0L;
                int fwdProfilerSamples = 0;
                long fwdProfilerAllocatedBytes = 0;
                using (ProfilerRecorder? fwdRec = allocProbe.UseProfilerRecorder ? ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 512) : (ProfilerRecorder?)null)
                {
                for (int i = 0; i < benchmarkIterations; i++)
                {
                    SampleCaseData c = validCases[i % validCases.Length];
                    using IModelInferenceCancelHandle h = session.CreateCancelHandle();
                    long t0 = Stopwatch.GetTimestamp();
                    ModelInferenceOutcome outc = await session.RunAsync(c.EncodedBuffers, h, CancellationToken.None);
                    long t1 = Stopwatch.GetTimestamp();
                    if (outc.Status != ModelInferenceStatus.Succeeded)
                    {
                        throw new InvalidOperationException($"Benchmark forward failed at {i}: {outc.ReasonCode}");
                    }
                    forwardLatencies[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                    if (allocProbe.UseProfilerRecorder && fwdRec.HasValue && fwdRec.Value.Valid)
                    {
                        long frameBytes = fwdRec.Value.CurrentValue;
                        if (frameBytes >= 0) { fwdProfilerAllocatedBytes += frameBytes; fwdProfilerSamples++; }
                    }
                }

                long allocAfterFwd = allocProbe.CanUseThreadAllocatedBytes
                    ? GC.GetAllocatedBytesForCurrentThread()
                    : (fwdProfilerSamples == benchmarkIterations ? fwdProfilerAllocatedBytes : -1L);
                long monoAfterFwd = Profiler.GetMonoUsedSizeLong();
                long memAfterFwd = GC.GetTotalMemory(false);
                int gen0AfterFwd = GC.CollectionCount(0);
                int gen1AfterFwd = GC.CollectionCount(1);
                int gen2AfterFwd = GC.CollectionCount(2);
                int endThreadIdFwd = Thread.CurrentThread.ManagedThreadId;

                long forwardAllocRawDelta = allocProbe.CanUseThreadAllocatedBytes
                    ? ProfiledAllocationBytes(allocAfterFwd - allocBeforeFwd, benchmarkIterations, 0, "forward_only")
                    : allocAfterFwd;
                if (!allocProbe.UseProfilerRecorder && startThreadIdFwd != endThreadIdFwd) forwardAllocRawDelta = -1;
                M205LatencyStats forwardStats = ComputeLatencyStats(
                    forwardLatencies,
                    allocProbe,
                    startThreadIdFwd,
                    endThreadIdFwd,
                    forwardAllocRawDelta,
                    memAfterFwd - memBeforeFwd,
                    monoAfterFwd - monoBeforeFwd,
                    gen0AfterFwd - gen0BeforeFwd,
                    gen1AfterFwd - gen1BeforeFwd,
                    gen2AfterFwd - gen2BeforeFwd,
                    benchmarkIterations);

                int startThreadIdE2e = Thread.CurrentThread.ManagedThreadId;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                int gen0BeforeE2e = GC.CollectionCount(0);
                int gen1BeforeE2e = GC.CollectionCount(1);
                int gen2BeforeE2e = GC.CollectionCount(2);
                long memBeforeE2e = GC.GetTotalMemory(false);
                long monoBeforeE2e = Profiler.GetMonoUsedSizeLong();
                long allocBeforeE2e = allocProbe.CanUseThreadAllocatedBytes ? GC.GetAllocatedBytesForCurrentThread() : 0L;

                    int e2eProfilerSamples = 0;
                    long e2eProfilerAllocatedBytes = 0;
                    using (ProfilerRecorder? e2eRec = allocProbe.UseProfilerRecorder ? ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 512) : (ProfilerRecorder?)null)
                    {
                    for (int i = 0; i < benchmarkIterations; i++)
                    {
                        SampleCaseData c = validCases[i % validCases.Length];
                        using IModelInferenceCancelHandle h = session.CreateCancelHandle();
                        long t0 = Stopwatch.GetTimestamp();
                        AiFeatureEncodingResult enc = c.IsOrdinary
                            ? AiFeatureEncoder.EncodeOrdinary(c.Observation, benchBuffers.AsInputSpans(), c.EncodingContext, c.Style)
                            : AiFeatureEncoder.EncodeCheat(c.Opportunity, c.CheatVisibleContext, c.SpentThisRound, benchBuffers.AsInputSpans(), c.EncodingContext, c.CheatPolicy, c.Style);
                        if (!enc.IsSuccess) throw new InvalidOperationException("E2E encode failed: " + enc.ReasonCode);

                        ModelInferenceOutcome outc = await session.RunAsync(benchBuffers, h, CancellationToken.None);
                        if (outc.Status != ModelInferenceStatus.Succeeded) throw new InvalidOperationException("E2E forward failed: " + outc.ReasonCode);

                        if (c.IsOrdinary)
                        {
                            if (!AiLogitDecoder.TrySelectOrdinaryIndex(benchBuffers.OrdinaryLogits, benchBuffers.LegalActionMask, outc.SelectedSlot, out int idx, out _))
                                throw new InvalidOperationException("E2E ordinary decode failed");
                            _ = c.Observation.LegalActions[idx];
                        }
                        else
                        {
                            if (!AiLogitDecoder.TrySelectCheatSlot(benchBuffers.CheatLogits, benchBuffers.CheatOptionMask, outc.SelectedSlot, out int slot, out _))
                                throw new InvalidOperationException("E2E cheat decode failed");
                            if (slot >= 1) _ = c.Opportunity.Options[slot - 1];
                        }
                        long t1 = Stopwatch.GetTimestamp();
                        e2eLatencies[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                        if (allocProbe.UseProfilerRecorder && e2eRec.HasValue && e2eRec.Value.Valid)
                        {
                            long frameBytes = e2eRec.Value.CurrentValue;
                            if (frameBytes >= 0) { e2eProfilerAllocatedBytes += frameBytes; e2eProfilerSamples++; }
                        }
                    }

                    long allocAfterE2e = allocProbe.CanUseThreadAllocatedBytes
                        ? GC.GetAllocatedBytesForCurrentThread()
                        : (e2eProfilerSamples == benchmarkIterations ? e2eProfilerAllocatedBytes : -1L);
                    long monoAfterE2e = Profiler.GetMonoUsedSizeLong();
                    long memAfterE2e = GC.GetTotalMemory(false);
                    int gen0AfterE2e = GC.CollectionCount(0);
                    int gen1AfterE2e = GC.CollectionCount(1);
                    int gen2AfterE2e = GC.CollectionCount(2);
                    int endThreadIdE2e = Thread.CurrentThread.ManagedThreadId;

                    long e2eAllocRawDelta = allocProbe.CanUseThreadAllocatedBytes
                        ? ProfiledAllocationBytes(allocAfterE2e - allocBeforeE2e, benchmarkIterations, 0, "end_to_end")
                        : allocAfterE2e;
                    if (!allocProbe.UseProfilerRecorder && startThreadIdE2e != endThreadIdE2e) e2eAllocRawDelta = -1;
                    M205LatencyStats e2eStats = ComputeLatencyStats(
                        e2eLatencies,
                        allocProbe,
                        startThreadIdE2e,
                        endThreadIdE2e,
                        e2eAllocRawDelta,
                        memAfterE2e - memBeforeE2e,
                        monoAfterE2e - monoBeforeE2e,
                        gen0AfterE2e - gen0BeforeE2e,
                        gen1AfterE2e - gen1BeforeE2e,
                        gen2AfterE2e - gen2BeforeE2e,
                        benchmarkIterations);

                    M205LatencyStats schedulerStats = null;
                    if (runSchedulerBenchmark)
                    {
                        schedulerStats = await BenchmarkSchedulerEvaluateAsync(session, validCases, benchmarkIterations, allocProbe);
                    }

                    return new M205SentisPreflightSummary
                    {
                        Passed = true,
                        EnvironmentMode = environmentMode,
                        ResourceDirectory = resourceDirectory,
                        ModelId = modelVersion,
                        ModelPurpose = modelPurpose,
                        OnnxFileName = onnxFileName,
                        OnnxBytes = onnxBytes.Length,
                        OnnxSha256 = actualOnnxSha,
                        ManifestSha256 = actualManifestSha,
                        SamplesSha256 = actualSamplesSha,
                        ReferenceSha256 = actualRefSha,
                        OutputDirectory = outDir,
                        GlobalMaxAbsDiff = globalMaxAbsDiff,
                        Pair01BitIdentical = pair01BitIdentical,
                        ColdResourcesLoadMs = resourcesLoadMs,
                        ColdFixtureParseMs = fixtureParseMs,
                        ColdIdentityVerifyMs = identityVerifyMs,
                        ColdModelLoadMs = coldModelLoadMs,
                        ColdWorkerCreateMs = coldWorkerCreateMs,
                        ColdTotalMs = coldTotalMs,
                        Backend = backendLabel,
                        Warmup5SamplesMs = warmup5Ms,
                        SchedulerBenchmarkEnabled = runSchedulerBenchmark,
                        ForwardStats = forwardStats,
                        EndToEndStats = e2eStats,
                        SchedulerStats = schedulerStats,
                        ValidSampleCount = validCases.Length,
                        BoundaryNegativeCount = cases.Count - validCases.Length,
                        LayerCount = layerCount,
                        UniqueOperators = uniqueOperators,
                        LiveLocalHostPassed = liveHostPassed,
                        LiveLocalHostWallAssigned = liveWallAssigned,
                        LiveLocalHostSeat0TotalWindows = liveSeat0TotalWindows,
                        LiveLocalHostSeat0ModelAccepted = liveSeat0ModelAccepted,
                        LiveLocalHostSeat0FallbackCount = liveSeat0FallbackCount,
                        LiveLocalHostSeat0SoftTimeoutCount = liveSeat0SoftTimeoutCount,
                        LiveLocalHostSeat0AuthTimeoutCount = liveSeat0AuthTimeoutCount,
                        LiveLocalHostSeat0RejectedCount = liveSeat0RejectedCount,
                        FrameSamplesCount = frameTimesMs != null ? frameTimesMs.Count : 0,
                        Samples = sampleReports
                    };
                }
            }
            }
        }

        private static void WriteSummaryReportWithFrames(M205SentisPreflightSummary summary, List<double> frameTimesMs)
        {
            if (frameTimesMs != null && frameTimesMs.Count > 0)
            {
                double[] arr = frameTimesMs.ToArray();
                Array.Sort(arr);
                summary.FrameSamplesCount = arr.Length;
                summary.FrameTimeP50Ms = Percentile(arr, 0.50);
                summary.FrameTimeP95Ms = Percentile(arr, 0.95);
                summary.FrameTimeMaxMs = arr[arr.Length - 1];
            }

            string outDir = Path.GetFullPath(summary.OutputDirectory);
            if (Directory.Exists(outDir) && Directory.EnumerateFileSystemEntries(outDir).Any())
            {
                throw new InvalidOperationException("REFUSE_OVERWRITE_EXISTING_OUTPUT: " + outDir);
            }
            Directory.CreateDirectory(outDir);

            string jsonPath = Path.Combine(outDir, "sentis-preflight-summary.json");
            string shaPath = Path.Combine(outDir, "sha256.txt");
            string statusPath = Path.Combine(outDir, "preflight-status.txt");

            var sb = new StringBuilder();
            sb.AppendLine("{");
            sb.AppendLine($"  \"schema_version\": \"m205-sentis-preflight-report-v2\",");
            sb.AppendLine($"  \"status\": \"{(summary.Passed ? "PASS" : "FAIL")}\",");
            sb.AppendLine($"  \"environment_mode\": {M205SentisJson.EscapeString(summary.EnvironmentMode)},");
            sb.AppendLine($"  \"resource_directory\": {M205SentisJson.EscapeString(summary.ResourceDirectory)},");
            sb.AppendLine($"  \"model_id\": {M205SentisJson.EscapeString(summary.ModelId)},");
            sb.AppendLine($"  \"model_purpose\": {M205SentisJson.EscapeString(summary.ModelPurpose)},");
            sb.AppendLine($"  \"onnx_file\": {M205SentisJson.EscapeString(summary.OnnxFileName)},");
            sb.AppendLine($"  \"onnx_bytes\": {summary.OnnxBytes},");
            sb.AppendLine($"  \"onnx_sha256\": {M205SentisJson.EscapeString(summary.OnnxSha256)},");
            sb.AppendLine($"  \"manifest_sha256\": {M205SentisJson.EscapeString(summary.ManifestSha256)},");
            sb.AppendLine($"  \"samples_sha256\": {M205SentisJson.EscapeString(summary.SamplesSha256)},");
            sb.AppendLine($"  \"reference_sha256\": {M205SentisJson.EscapeString(summary.ReferenceSha256)},");
            sb.AppendLine($"  \"unity_version\": {M205SentisJson.EscapeString(Application.unityVersion)},");
            sb.AppendLine($"  \"platform\": {M205SentisJson.EscapeString(Application.platform.ToString())},");
            sb.AppendLine($"  \"device_model\": {M205SentisJson.EscapeString(SystemInfo.deviceModel)},");
            sb.AppendLine($"  \"processor_type\": {M205SentisJson.EscapeString(SystemInfo.processorType)},");
            sb.AppendLine($"  \"processor_count\": {SystemInfo.processorCount},");
            sb.AppendLine($"  \"backend\": {M205SentisJson.EscapeString(string.IsNullOrEmpty(summary.Backend) ? "Unity.InferenceEngine (Sentis 2.4.1) BackendType.CPU" : summary.Backend)},");
            sb.AppendLine($"  \"mahjong_ai_pure_managed\": true,");
            sb.AppendLine($"  \"global_max_abs_diff\": {summary.GlobalMaxAbsDiff.ToString("G9", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"pair01_bit_identical\": {(summary.Pair01BitIdentical ? "true" : "false")},");
            sb.AppendLine($"  \"valid_sample_count\": {summary.ValidSampleCount},");
            sb.AppendLine($"  \"boundary_negative_count\": {summary.BoundaryNegativeCount},");
            sb.AppendLine($"  \"layer_count\": {summary.LayerCount},");
            sb.Append("  \"unique_operators\": [");
            for (int i = 0; i < summary.UniqueOperators.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(M205SentisJson.EscapeString(summary.UniqueOperators[i]));
            }
            sb.AppendLine("],");
            sb.AppendLine($"  \"cold_resources_load_ms\": {summary.ColdResourcesLoadMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"cold_fixture_parse_ms\": {summary.ColdFixtureParseMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"cold_identity_verify_ms\": {summary.ColdIdentityVerifyMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"cold_model_load_ms\": {summary.ColdModelLoadMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"cold_worker_create_ms\": {summary.ColdWorkerCreateMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"cold_total_ms\": {summary.ColdTotalMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"warmup_5_samples_ms\": {summary.Warmup5SamplesMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"scheduler_benchmark_enabled\": {(summary.SchedulerBenchmarkEnabled ? "true" : "false")},");
            AppendStatsJson(sb, "forward_only", summary.ForwardStats, trailingComma: true);
            AppendStatsJson(sb, "end_to_end_frozen_to_candidate", summary.EndToEndStats, trailingComma: true);
            if (summary.SchedulerStats != null)
            {
                AppendStatsJson(sb, "scheduler_evaluate_without_actor_persist", summary.SchedulerStats, trailingComma: true);
            }
            sb.AppendLine($"  \"live_local_host_passed\": {(summary.LiveLocalHostPassed ? "true" : "false")},");
            sb.AppendLine($"  \"live_local_host_wall_assigned\": {summary.LiveLocalHostWallAssigned},");
            sb.AppendLine($"  \"live_local_host_seat0_total_windows\": {summary.LiveLocalHostSeat0TotalWindows},");
            sb.AppendLine($"  \"live_local_host_seat0_model_accepted\": {summary.LiveLocalHostSeat0ModelAccepted},");
            sb.AppendLine($"  \"live_local_host_seat0_fallback_count\": {summary.LiveLocalHostSeat0FallbackCount},");
            sb.AppendLine($"  \"live_local_host_seat0_soft_timeout_count\": {summary.LiveLocalHostSeat0SoftTimeoutCount},");
            sb.AppendLine($"  \"live_local_host_seat0_auth_timeout_count\": {summary.LiveLocalHostSeat0AuthTimeoutCount},");
            sb.AppendLine($"  \"live_local_host_seat0_rejected_count\": {summary.LiveLocalHostSeat0RejectedCount},");
            sb.AppendLine($"  \"frame_samples_count\": {summary.FrameSamplesCount},");
            sb.AppendLine($"  \"frame_p50_ms\": {summary.FrameTimeP50Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"frame_p95_ms\": {summary.FrameTimeP95Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"  \"frame_max_ms\": {summary.FrameTimeMaxMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine("  \"samples\": [");
            List<M205SentisSampleReport> samples = summary.Samples ?? new List<M205SentisSampleReport>();
            for (int i = 0; i < samples.Count; i++)
            {
                M205SentisSampleReport sr = samples[i];
                string slotJson = sr.SelectedSlot.HasValue ? sr.SelectedSlot.Value.ToString(CultureInfo.InvariantCulture) : "null";
                string comma = (i + 1 < samples.Count) ? "," : string.Empty;
                sb.AppendLine(
                    $"    {{\"sample_id\": {M205SentisJson.EscapeString(sr.SampleId)}, " +
                    $"\"skip_model_inference\": {(sr.SkipModelInference ? "true" : "false")}, " +
                    $"\"head\": {M205SentisJson.EscapeString(sr.Head)}, " +
                    $"\"max_abs_diff_ordinary\": {sr.MaxAbsDiffOrdinary.ToString("G9", CultureInfo.InvariantCulture)}, " +
                    $"\"max_abs_diff_cheat\": {sr.MaxAbsDiffCheat.ToString("G9", CultureInfo.InvariantCulture)}, " +
                    $"\"max_abs_diff_value\": {sr.MaxAbsDiffValue.ToString("G9", CultureInfo.InvariantCulture)}, " +
                    $"\"selected_slot\": {slotJson}, " +
                    $"\"inactive_head_reason\": {M205SentisJson.EscapeString(sr.InactiveHeadReason)}, " +
                    $"\"recovered_action_kind\": {M205SentisJson.EscapeString(sr.RecoveredActionKind)}, " +
                    $"\"recovered_option_id\": {M205SentisJson.EscapeString(sr.RecoveredOptionId)}, " +
                    $"\"passed\": {(sr.Passed ? "true" : "false")}}}{comma}");
            }
            sb.AppendLine("  ]");
            sb.AppendLine("}");

            byte[] utf8 = new UTF8Encoding(false).GetBytes(sb.ToString());
            WriteBytesCreateNew(jsonPath, utf8);
            string sha = Sha256Bytes(utf8);
            WriteTextCreateNew(shaPath, sha + "  sentis-preflight-summary.json\n");
            WriteTextCreateNew(statusPath,
                $"STATUS={(summary.Passed ? "PASS" : "FAIL")}\n" +
                $"ENVIRONMENT={summary.EnvironmentMode}\n" +
                $"SUMMARY_FILE=sentis-preflight-summary.json\n" +
                $"SUMMARY_SHA256={sha}\n");

            summary.SummaryJsonPath = jsonPath;
            summary.SummaryJsonSha256 = sha;
            summary.StatusFilePath = statusPath;
        }

        private static void WriteBytesCreateNew(string path, byte[] bytes)
        {
            using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            fs.Write(bytes, 0, bytes.Length);
        }

        private static void WriteTextCreateNew(string path, string text)
        {
            WriteBytesCreateNew(path, new UTF8Encoding(false).GetBytes(text));
        }

        private static void AppendStatsJson(StringBuilder sb, string key, M205LatencyStats s, bool trailingComma)
        {
            if (s == null) return;
            string allocPerCallJson = s.GcAllocatedBytesPerCall.HasValue
                ? s.GcAllocatedBytesPerCall.Value.ToString("F1", CultureInfo.InvariantCulture)
                : "null";
            sb.AppendLine($"  \"{key}\": {{");
            sb.AppendLine($"    \"p50_ms\": {s.P50Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"p95_ms\": {s.P95Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"p99_ms\": {s.P99Ms.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"mean_ms\": {s.MeanMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"max_ms\": {s.MaxMs.ToString("F3", CultureInfo.InvariantCulture)},");
            sb.AppendLine($"    \"alloc_counter_name\": {M205SentisJson.EscapeString(s.AllocCounterName)},");
            sb.AppendLine($"    \"alloc_counter_status\": {M205SentisJson.EscapeString(s.AllocCounterStatus)},");
            sb.AppendLine($"    \"alloc_counter_reason\": {M205SentisJson.EscapeString(s.AllocCounterReason)},");
            sb.AppendLine($"    \"alloc_thread_scope\": {M205SentisJson.EscapeString(s.AllocThreadScope)},");
            sb.AppendLine($"    \"alloc_positive_control_expected_min_bytes\": {s.AllocPositiveControlExpectedMinBytes},");
            sb.AppendLine($"    \"alloc_positive_control_measured_bytes\": {s.AllocPositiveControlMeasuredBytes},");
            sb.AppendLine($"    \"alloc_positive_control_passed\": {(s.AllocPositiveControlPassed ? "true" : "false")},");
            sb.AppendLine($"    \"gc_allocated_bytes_per_call\": {allocPerCallJson},");
            sb.AppendLine($"    \"net_heap_growth_bytes_total\": {s.NetHeapGrowthBytesTotal},");
            sb.AppendLine($"    \"mono_used_growth_bytes_total\": {s.MonoUsedGrowthBytesTotal},");
            sb.AppendLine($"    \"gc_gen0_collections\": {s.GcGen0Collections},");
            sb.AppendLine($"    \"gc_gen1_collections\": {s.GcGen1Collections},");
            sb.AppendLine($"    \"gc_gen2_collections\": {s.GcGen2Collections},");
            sb.AppendLine($"    \"sampling_window_call_count\": {s.SamplingWindowCallCount},");
            sb.AppendLine($"    \"frame_recorder_bytes_per_call\": {(s.FrameRecorderBytesPerCall.HasValue ? s.FrameRecorderBytesPerCall.Value.ToString("F1", CultureInfo.InvariantCulture) : "null")}");
            sb.AppendLine(trailingComma ? "  }," : "  }");
        }

        private static async Task VerifyNegativeMatrixAsync(ModelAsset modelAsset, SampleCaseData baseCase)
        {
            float[] nanLogits = (float[])baseCase.RefOrdLogits.Clone();
            nanLogits[0] = float.NaN;
            if (AiLogitDecoder.TrySelectOrdinaryIndex(nanLogits, baseCase.EncodedBuffers.LegalActionMask, null, out _, out string nanErr) ||
                nanErr != "NON_FINITE_MODEL_OUTPUT")
                throw new InvalidOperationException("Failed to reject NaN: " + nanErr);

            int firstMasked = Array.IndexOf(baseCase.EncodedBuffers.LegalActionMask, 0.0f);
            if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, baseCase.EncodedBuffers.LegalActionMask, firstMasked, out _, out string maskErr) ||
                maskErr != "MODEL_SELECTED_MASKED_SLOT")
                throw new InvalidOperationException("Failed to reject masked slot: " + maskErr);

            if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, baseCase.EncodedBuffers.LegalActionMask, 99, out _, out string rangeErr) ||
                rangeErr != "MODEL_SLOT_OUT_OF_RANGE")
                throw new InvalidOperationException("Failed to reject out of range: " + rangeErr);

            float[] badMask = (float[])baseCase.EncodedBuffers.LegalActionMask.Clone();
            badMask[0] = 0.5f;
            if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, badMask, null, out _, out string badMaskErr) ||
                badMaskErr != "INVALID_MASK_VALUE")
                throw new InvalidOperationException("Failed to reject non-binary mask: " + badMaskErr);

            float[] zeroMask = new float[AiFeatureEncoder.OrdinaryMaxActions];
            if (AiLogitDecoder.TrySelectOrdinaryIndex(baseCase.RefOrdLogits, zeroMask, null, out _, out string zeroMaskErr) ||
                zeroMaskErr != "NO_VALID_MASK_SLOT")
                throw new InvalidOperationException("Failed to reject zero mask: " + zeroMaskErr);

            using var badVerSession = new SentisModelInferenceSession(
                modelAsset,
                modelVersion: "bad-layout-v2",
                contractVersion: new AiTensorContractVersion(AiFeatureEncoder.SchemaVersion, 2, 1, 1));
            var clock = new ControllableMonotonicClock(1_000L);
            using var scheduler = new AiInferenceScheduler(badVerSession, clock);
            var captured = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, baseCase.Observation);
            var binding = AiWindowBinding.FromObservation(captured);
            var profile = CharacterAiProfile.CreateModel("bad-ver", modelVersion: "bad-layout-v2");
            AiScheduledOrdinaryOutcome verOut = await scheduler.EvaluateOrdinaryAsync(
                captured, binding, profile, o => o.LegalActions[0], CancellationToken.None).ConfigureAwait(false);
            if (verOut.Kind != AiScheduledDecisionKind.Fallback ||
                (verOut.ReasonCode != "LAYOUT_VERSION_INCOMPATIBLE" && verOut.ReasonCode != "CONTRACT_VERSION_MISMATCH"))
                throw new InvalidOperationException($"Expected contract version fallback, got {verOut.Kind}/{verOut.ReasonCode}");

            // Additional D-1-01 negative validations: NaN/Inf on value, ref length/shape mismatch, 1-ULP padding drift, wrong ordinary candidate identity
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("neg", "value", new[] { float.NaN })))
                throw new InvalidOperationException("Failed to reject NaN value.");
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("neg", "value", new[] { float.PositiveInfinity })))
                throw new InvalidOperationException("Failed to reject +Infinity value.");
            if (!AssertThrowsInvalidOp(() => MaxAbsDiff(new[] { float.NaN }, new[] { 0.0f }, "neg", "value")))
                throw new InvalidOperationException("MaxAbsDiff failed to reject NaN.");
            if (!AssertThrowsInvalidOp(() => MaxAbsDiff(new[] { 0.0f }, new[] { 0.0f, 0.0f }, "neg", "value")))
                throw new InvalidOperationException("MaxAbsDiff failed to reject reference length mismatch.");

            float[] oneUlpShift = (float[])baseCase.RefOrdLogits.Clone();
            byte[] bits = BitConverter.GetBytes(MaskedLogitValue);
            int rawInt = BitConverter.ToInt32(bits, 0) - 1;
            oneUlpShift[firstMasked] = BitConverter.ToSingle(BitConverter.GetBytes(rawInt), 0);
            if (!AssertThrowsInvalidOp(() => AssertMaskedLogitsStrict("neg", "ordinary", oneUlpShift, baseCase.EncodedBuffers.LegalActionMask)))
                throw new InvalidOperationException("Failed to reject 1-ULP masked padding drift.");

            if (!baseCase.IsOrdinary || baseCase.ExpectedAction == null || baseCase.ExpectedOrdSlot < 0 ||
                baseCase.ExpectedOrdSlot >= baseCase.Observation.LegalActions.Count)
                throw new InvalidOperationException("Sentis negative base fixture is not a valid ordinary sample.");
            var wrongIdentity = new ExpectedOriginalAction
            {
                Kind = baseCase.ExpectedAction.Kind,
                KanKind = baseCase.ExpectedAction.KanKind,
                AbortiveDraw = baseCase.ExpectedAction.AbortiveDraw,
                Tile = baseCase.ExpectedAction.Tile.HasValue ? baseCase.ExpectedAction.Tile.Value ^ 1 : 99,
                OptionId = baseCase.ExpectedAction.OptionId,
                Tiles = baseCase.ExpectedAction.Tiles,
                HasTile = true,
                HasOptionId = true,
                HasKanKind = baseCase.ExpectedAction.HasKanKind,
                HasAbortiveDraw = baseCase.ExpectedAction.HasAbortiveDraw,
                HasTiles = baseCase.ExpectedAction.HasTiles
            };
            int baseOrdSlot = baseCase.ExpectedOrdSlot ?? throw new InvalidOperationException("Missing ordinary slot in Sentis negative fixture.");
            if (!AssertThrowsInvalidOp(() => AssertOrdinaryCandidateIdentity(
                    "neg", baseCase.Observation.LegalActions[baseOrdSlot], baseCase.Observation.BasicContext, wrongIdentity)))
                throw new InvalidOperationException("Failed to reject mismatched ordinary candidate entity identity.");
            int wrongSlot = -1;
            for (int i = 0; i < baseCase.Observation.LegalActions.Count; i++)
                if (i != baseOrdSlot && baseCase.EncodedBuffers.LegalActionMask[i] == 1.0f) { wrongSlot = i; break; }
            if (wrongSlot < 0 || SameCandidateIdentity(baseCase.Observation.LegalActions[baseOrdSlot], baseCase.Observation.LegalActions[wrongSlot]))
                throw new InvalidOperationException("Could not construct a distinct active Sentis canonical-slot negative.");
            if (!AssertThrowsInvalidOp(() => ValidateReferenceCandidateBinding("neg", baseCase.Observation.LegalActions,
                    baseCase.EncodedBuffers.LegalActionMask, baseOrdSlot, wrongSlot)))
                throw new InvalidOperationException("Model-reference candidate verifier accepted a wrong canonical slot.");
        }

        private static bool IsOrtPreflightRequested()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i + 1 < args.Length; i++)
            {
                if (string.Equals(args[i], "-m205-backend", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(args[i + 1], "ort", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static async Task VerifyM203SchedulerAsync(
            ITimedModelInferenceSession session,
            SampleCaseData[] validCases,
            bool runAsyncSoftTimeoutAndInvalidation)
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

            var ordObs = CloneObservationWithDeadline(ordCase.Observation, clock.MonotonicMillis + 60_000L);
            var ordCap = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, ordObs, default, 0L, ordCase.EncodingContext);
            var ordBinding = AiWindowBinding.FromObservation(ordCap);
            var ordProfile = CharacterAiProfile.CreateModel("m205-ord", style: ordCase.Style, modelVersion: session.ModelVersion);
            AiScheduledOrdinaryOutcome ordOut = await sched.EvaluateOrdinaryAsync(
                ordCap, ordBinding, ordProfile, o => o.LegalActions[0], CancellationToken.None).ConfigureAwait(false);
            if (ordOut.Kind != AiScheduledDecisionKind.ModelSelected || ordOut.SelectedSlot != ordCase.ExpectedOrdSlot)
                throw new InvalidOperationException($"Scheduler ordinary mismatch: {ordOut.Kind}/{ordOut.SelectedSlot}");

            var cheatOpp = CloneOpportunityWithDeadline(cheatCase.Opportunity, clock.MonotonicMillis + 60_000L);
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
            var cheatProfile = CharacterAiProfile.CreateModel("m205-cheat", style: cheatCase.Style, cheatPolicy: cheatCase.CheatPolicy, modelVersion: session.ModelVersion);
            AiScheduledCheatOutcome cheatOut = await sched.EvaluateCheatAsync(
                cheatOpp, cheatCase.CheatVisibleContext, cheatCase.SpentThisRound, cheatCase.EncodingContext,
                cheatBinding, cheatProfile, cheatCase.CheatPolicy ?? new AiCheatPolicy(enabled: true), CancellationToken.None).ConfigureAwait(false);
            if (cheatOut.Kind != AiScheduledDecisionKind.ModelSelected || cheatOut.SelectedSlot != cheatCase.ExpectedCheatSlot)
                throw new InvalidOperationException($"Scheduler cheat mismatch: {cheatOut.Kind}/{cheatOut.SelectedSlot}");

            var expObs = CloneObservationWithDeadline(ordCase.Observation, clock.MonotonicMillis - 1L);
            var expCap = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, expObs, default, 0L, ordCase.EncodingContext);
            AiScheduledOrdinaryOutcome expOut = await sched.EvaluateOrdinaryAsync(
                expCap, AiWindowBinding.FromObservation(expCap), ordProfile, o => o.LegalActions[0], CancellationToken.None).ConfigureAwait(false);
            if (expOut.Kind != AiScheduledDecisionKind.AuthoritativeDeadlineReached)
                throw new InvalidOperationException($"Expected AuthoritativeDeadlineReached, got {expOut.Kind}/{expOut.ReasonCode}");

            if (!runAsyncSoftTimeoutAndInvalidation) return;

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
            await WaitWithTimeoutAsync(delayedSession.Entered, 5000).ConfigureAwait(false);
            clock.Advance(40L);
            AiScheduledOrdinaryOutcome softOut = await WaitWithTimeoutAsync(softTask, 5000).ConfigureAwait(false);
            if (softOut.Kind != AiScheduledDecisionKind.Fallback || softOut.ReasonCode != "SOFT_TIMEOUT")
                throw new InvalidOperationException($"Expected SOFT_TIMEOUT fallback, got {softOut.Kind}/{softOut.ReasonCode}");

            delayedSession.Release();
            for (int spin = 0; spin < 100 && delaySched.GetMetrics().CancelledPendingExitSlotCount > 0; spin++)
                await Task.Delay(10).ConfigureAwait(false);
            AiInferenceMetricsSnapshot delayMetrics = delaySched.GetMetrics();
            if (delayMetrics.LateResultDiscardedCount < 1 || delayMetrics.CancelledPendingExitSlotCount != 0)
                throw new InvalidOperationException($"Late discard failed: late={delayMetrics.LateResultDiscardedCount} pending={delayMetrics.CancelledPendingExitSlotCount}");

            var delayedSession2 = new DelayedWrapperSession(session);
            using var invSched = new AiInferenceScheduler(delayedSession2, clock, new AiInferenceSchedulerOptions
            {
                MaxConcurrentWorkers = 1,
                MaxSoftBudgetMs = 30.0,
                MinRemainingMsForInference = 15L,
                SubmitReserveMs = 20.0,
                ShutdownWaitTimeoutMs = 500,
            });
            var ordObs2 = CloneObservationWithDeadline(ordCase.Observation, clock.MonotonicMillis + 60_000L);
            var ordCap2 = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, ordObs2, default, 0L, ordCase.EncodingContext);
            Task<AiScheduledOrdinaryOutcome> invTask = invSched.EvaluateOrdinaryAsync(
                ordCap2, AiWindowBinding.FromObservation(ordCap2), ordProfile, o => o.LegalActions[0], CancellationToken.None);
            await WaitWithTimeoutAsync(delayedSession2.Entered, 5000).ConfigureAwait(false);
            invSched.InvalidateAll(reasonCode: "CONTROL_OR_ROUND_CHANGED");
            AiScheduledOrdinaryOutcome invOut = await WaitWithTimeoutAsync(invTask, 5000).ConfigureAwait(false);
            delayedSession2.Release();
            for (int spin = 0; spin < 100 && invSched.GetMetrics().CancelledPendingExitSlotCount > 0; spin++)
                await Task.Delay(10).ConfigureAwait(false);
            if (invOut.Kind != AiScheduledDecisionKind.Invalidated || invSched.GetMetrics().InvalidatedResultDiscardedCount < 1)
                throw new InvalidOperationException("Window invalidation discard failed");
        }

        private static async Task<M205LatencyStats> BenchmarkSchedulerEvaluateAsync(
            ITimedModelInferenceSession session,
            SampleCaseData[] validCases,
            int benchmarkIterations,
            AllocCounterProbe allocProbe)
        {
            var clock = new ControllableMonotonicClock(1_000L);
            using var sched = new AiInferenceScheduler(session, clock, new AiInferenceSchedulerOptions
            {
                MaxConcurrentWorkers = 1,
                MaxSoftBudgetMs = 30.0,
                MinRemainingMsForInference = 15L,
                SubmitReserveMs = 20.0,
                ShutdownWaitTimeoutMs = 500,
            });
            double[] latencies = new double[benchmarkIterations];
            int startTid = Thread.CurrentThread.ManagedThreadId;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            int gen0Before = GC.CollectionCount(0);
            int gen1Before = GC.CollectionCount(1);
            int gen2Before = GC.CollectionCount(2);
            long memBefore = GC.GetTotalMemory(false);
            long monoBefore = Profiler.GetMonoUsedSizeLong();
            long allocBefore = allocProbe.CanUseThreadAllocatedBytes ? GC.GetAllocatedBytesForCurrentThread() : 0L;

            for (int i = 0; i < benchmarkIterations; i++)
            {
                SampleCaseData c = validCases[i % validCases.Length];
                long deadline = clock.MonotonicMillis + 60_000L;
                if (c.IsOrdinary)
                {
                    AiObservation obs = CloneObservationWithDeadline(c.Observation, deadline);
                    var cap = new TableAiObservationResult(TableAiObservationStatus.Captured, "", "", true, obs, default, 0L, c.EncodingContext);
                    AiWindowBinding binding = AiWindowBinding.FromObservation(cap);
                    var profile = CharacterAiProfile.CreateModel("m205-sched-bench", style: c.Style, modelVersion: session.ModelVersion);
                    long t0 = Stopwatch.GetTimestamp();
                    AiScheduledOrdinaryOutcome outc = await sched.EvaluateOrdinaryAsync(
                        cap, binding, profile, o => o.LegalActions[0], CancellationToken.None);
                    long t1 = Stopwatch.GetTimestamp();
                    if (outc.Kind != AiScheduledDecisionKind.ModelSelected)
                        throw new InvalidOperationException($"Scheduler benchmark ordinary failed at {i}: {outc.Kind}/{outc.ReasonCode}");
                    latencies[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                }
                else
                {
                    AiCheatOpportunity opp = CloneOpportunityWithDeadline(c.Opportunity, deadline);
                    var binding = new AiWindowBinding(
                        "m205-sched-bench",
                        opp.RoundId,
                        opp.Seat,
                        opp.IsOfferChoice ? AiEncodingWindowKind.CheatPaidOffer : AiEncodingWindowKind.CheatOptionalActivation,
                        RoundPhase.CheatWindow,
                        new StateVersion(checked((ulong)opp.StateVersion)),
                        opp.ControlEpoch,
                        default,
                        0L,
                        decisionId: opp.DecisionId,
                        offerId: opp.OfferId,
                        decisionDeadlineMillis: opp.DeadlineMillis);
                    var policy = c.CheatPolicy ?? new AiCheatPolicy(enabled: true);
                    var profile = CharacterAiProfile.CreateModel("m205-sched-bench", style: c.Style, cheatPolicy: policy, modelVersion: session.ModelVersion);
                    long t0 = Stopwatch.GetTimestamp();
                    AiScheduledCheatOutcome outc = await sched.EvaluateCheatAsync(
                        opp, c.CheatVisibleContext, c.SpentThisRound, c.EncodingContext,
                        binding, profile, policy, CancellationToken.None);
                    long t1 = Stopwatch.GetTimestamp();
                    if (outc.Kind != AiScheduledDecisionKind.ModelSelected)
                        throw new InvalidOperationException($"Scheduler benchmark cheat failed at {i}: {outc.Kind}/{outc.ReasonCode}");
                    latencies[i] = (t1 - t0) * 1000.0 / Stopwatch.Frequency;
                }
            }

            long allocAfter = allocProbe.CanUseThreadAllocatedBytes ? GC.GetAllocatedBytesForCurrentThread() : -1L;
            long monoAfter = Profiler.GetMonoUsedSizeLong();
            long memAfter = GC.GetTotalMemory(false);
            int gen0After = GC.CollectionCount(0);
            int gen1After = GC.CollectionCount(1);
            int gen2After = GC.CollectionCount(2);
            int endTid = Thread.CurrentThread.ManagedThreadId;
            long rawDelta = allocProbe.CanUseThreadAllocatedBytes
                ? ProfiledAllocationBytes(allocAfter - allocBefore, benchmarkIterations, 0, "scheduler_evaluate")
                : -1L;
            if (!allocProbe.UseProfilerRecorder && startTid != endTid) rawDelta = -1;

            return ComputeLatencyStats(
                latencies,
                allocProbe,
                startTid,
                endTid,
                rawDelta,
                memAfter - memBefore,
                monoAfter - monoBefore,
                gen0After - gen0Before,
                gen1After - gen1Before,
                gen2After - gen2Before,
                benchmarkIterations);
        }

        private static async Task<(int WallAssigned, int Seat0TotalWindows, int Seat0ModelAccepted, int Seat0Fallback, int Seat0SoftTimeout, int Seat0AuthTimeout, int Seat0Rejected)>
            VerifyLiveLocalHostAsync(ITimedModelInferenceSession session)
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "m205-sentis-host-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var observer = new RecordingDatasetObserver();
                var hostOptions = new LocalTableHostOptions
                {
                    SaveDirectory = tempDir,
                    RoomId = "m205-sentis-room",
                    RulesetVersion = 1,
                    OwnerInstanceId = "m205-sentis-host",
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
                            CharacterAiProfile.CreateModel("m205-sentis-s0", cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 30, reservePoints: 10), modelVersion: session.ModelVersion, seed: 101UL),
                            CharacterAiProfile.CreateBasic(seed: 102UL),
                            CharacterAiProfile.CreateBasic(seed: 103UL),
                            CharacterAiProfile.CreateBasic(seed: 104UL),
                        },
                        InferenceScheduler = new AiInferenceSchedulerOptions
                        {
                            MaxConcurrentWorkers = 1,
                            MaxSoftBudgetMs = 40.0,
                            MinRemainingMsForInference = 15L,
                            SubmitReserveMs = 20.0,
                        },
                    },
                    AiDatasetObserver = observer,
                    AiDatasetAuthorizedSeats = new[] { true, false, false, false },
                };

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                LocalRoundSummary summary = null;
                LocalTableRoom room = await LocalTableHost.OpenRoomAsync(hostOptions, cts.Token).ConfigureAwait(false);
                try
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
                finally
                {
                    await room.DisposeAsync().ConfigureAwait(false);
                }

                if (summary == null || !summary.Finished || !summary.WallConserved || summary.WallAssignedCount != 136)
                    throw new InvalidOperationException("Live Sentis LocalTableHost round failed conservation or did not finish.");

                int seat0Total = observer.Windows.Count(w => w.Seat == 0);
                int seat0Accepted = observer.Windows.Count(w => w.Seat == 0 && w.PolicyKind == "model" && w.AuthoritativeAccepted);
                int seat0Fallback = observer.Windows.Count(w => w.Seat == 0 && w.IsFallback);
                int seat0SoftTimeout = observer.Windows.Count(w => w.Seat == 0 && w.IsSoftTimeout);
                int seat0AuthTimeout = observer.Windows.Count(w => w.Seat == 0 && w.IsAuthoritativeTimeout);
                int seat0Rejected = observer.Windows.Count(w => w.Seat == 0 && w.IsRejected);
                if (seat0Accepted <= 0)
                    throw new InvalidOperationException("Expected positive seat 0 model accepted windows.");

                return (summary.WallAssignedCount, seat0Total, seat0Accepted, seat0Fallback, seat0SoftTimeout, seat0AuthTimeout, seat0Rejected);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        private static async Task WaitWithTimeoutAsync(Task task, int timeoutMs)
        {
            Task done = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (!ReferenceEquals(done, task)) throw new TimeoutException("Task timed out after " + timeoutMs + "ms");
            await task.ConfigureAwait(false);
        }

        private static async Task<T> WaitWithTimeoutAsync<T>(Task<T> task, int timeoutMs)
        {
            Task done = await Task.WhenAny(task, Task.Delay(timeoutMs)).ConfigureAwait(false);
            if (!ReferenceEquals(done, task)) throw new TimeoutException("Task timed out after " + timeoutMs + "ms");
            return await task.ConfigureAwait(false);
        }

        private static (AiObservation Observation, AiEncodingTableContext Context, CharacterStyle Style)
            BuildOrdinaryInput(JsonNode sample, JsonNode vis)
        {
            JsonNode binding = sample.GetProperty("host_binding");
            int seat = vis.GetProperty("ViewerSeat").GetInt32();
            string sessionId = binding.GetProperty("session_id").GetString();
            string roundId = binding.GetProperty("round_id").GetString();
            string decisionId = binding.GetProperty("decision_id").GetString();
            long stateVersion = binding.GetProperty("state_version").GetInt64();
            long controlEpoch = binding.GetProperty("control_epoch").GetInt64();
            long deadline = binding.GetProperty("decision_deadline_millis").GetInt64();
            RoundPhase phase = (RoundPhase)Enum.Parse(typeof(RoundPhase), vis.GetProperty("Phase").GetString());

            TileId[] myHand = vis.GetProperty("MyHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : (TileId?)null;

            var myMelds = new List<AiVisibleMeld>();
            var visibleMelds = new List<AiVisibleMeld>();
            foreach (JsonNode m in vis.GetProperty("VisibleMelds").EnumerateArray())
            {
                int mSeat = m.GetProperty("Seat").GetInt32();
                bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
                if (mSeat != seat && isClosedKan) continue;
                TileId[] tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var meld = new AiVisibleMeld(mSeat, tiles);
                if (mSeat == seat) myMelds.Add(meld);
                visibleMelds.Add(meld);
            }

            var visibleDiscards = new List<AiVisibleDiscard>();
            var tsumogiriFlags = new List<bool>();
            foreach (JsonNode disc in vis.GetProperty("VisibleDiscards").EnumerateArray())
            {
                visibleDiscards.Add(new AiVisibleDiscard(
                    disc.GetProperty("Seat").GetInt32(),
                    new TileId(disc.GetProperty("Tile").GetInt32()),
                    disc.GetProperty("IsRiichi").GetBoolean(),
                    disc.GetProperty("IsClaimed").GetBoolean()));
                tsumogiriFlags.Add(disc.GetProperty("IsTsumogiri").GetBoolean());
            }

            TileId[] dora = vis.GetProperty("VisibleDoraIndicators").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            long[] scores = vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray();

            var legalActions = new List<LegalActionOption>();
            var facts = new List<BasicCandidateFacts>();
            foreach (JsonNode a in vis.GetProperty("LegalActions").EnumerateArray())
            {
                var kind = (LegalActionKind)Enum.Parse(typeof(LegalActionKind), a.GetProperty("Kind").GetString());
                TileId? tile = OptInt(a, "Tile") is int tv ? new TileId(tv) : (TileId?)null;
                string optId = OptStr(a, "OptionId");
                TileId[] tiles = a.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var opt = new LegalActionOption(kind, seat, tile, optId, tiles);
                legalActions.Add(opt);

                if (kind == LegalActionKind.Kan)
                {
                    var kk = (BasicKanKind)Enum.Parse(typeof(BasicKanKind), a.GetProperty("KanKind").GetString());
                    facts.Add(new BasicCandidateFacts(opt, kanKind: kk));
                }
                else if (kind == LegalActionKind.Other)
                {
                    string ab = OptStr(a, "AbortiveDraw");
                    BasicAbortiveDrawKind? abKind = ab != null ? (BasicAbortiveDrawKind)Enum.Parse(typeof(BasicAbortiveDrawKind), ab) : (BasicAbortiveDrawKind?)null;
                    facts.Add(new BasicCandidateFacts(opt, abortiveDraw: abKind));
                }
            }

            bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
            int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            TileId? lastDiscard = OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : (TileId?)null;
            var basic = new BasicAiContext(seat, seatRiichi[seat], lastDiscard, facts);

            var obs = new AiObservation(
                sessionId,
                new DecisionKey(roundId, seat, decisionId),
                controlEpoch,
                stateVersion,
                deadline,
                phase,
                vis.GetProperty("DealerSeat").GetInt32(),
                vis.GetProperty("RoundWind").GetInt32(),
                vis.GetProperty("RoundNumber").GetInt32(),
                vis.GetProperty("HonbaSticks").GetInt32(),
                vis.GetProperty("RiichiSticks").GetInt32(),
                vis.GetProperty("RemainingWallCount").GetInt32(),
                myHand,
                drawn,
                myMelds,
                visibleMelds,
                visibleDiscards,
                dora,
                scores,
                legalActions,
                basic);

            var ctx = new AiEncodingTableContext(
                discardTsumogiriFlags: tsumogiriFlags,
                seatRiichi: seatRiichi,
                concealedKanCounts: closedKans,
                selfFuriten: vis.GetProperty("SelfFuriten").GetBoolean(),
                activeTileMarkGroups: BuildMarkGroups(vis, roundId),
                roundNumber: obs.RoundNumber,
                honbaSticks: obs.HonbaSticks,
                riichiSticks: obs.RiichiSticks,
                phase: obs.Phase,
                lastDiscard: lastDiscard,
                characterId: vis.GetProperty("CharacterId").GetString(),
                characterTraitsVersion: vis.GetProperty("CharacterTraitsVersion").GetInt32(),
                isTakeoverSeat: vis.GetProperty("IsTakeoverSeat").GetBoolean());

            return (obs, ctx, ParseStyle(vis));
        }

        private static (
            AiCheatOpportunity Opportunity,
            ScoredCheatVisibleContext VisibleContext,
            int SpentThisRound,
            AiEncodingTableContext EncodingContext,
            AiCheatPolicy Policy,
            CharacterStyle Style)
            BuildCheatInput(JsonNode sample, JsonNode vis)
        {
            JsonNode binding = sample.GetProperty("host_binding");
            int seat = vis.GetProperty("ViewerSeat").GetInt32();
            string roundId = binding.GetProperty("round_id").GetString();
            long stateVersion = binding.GetProperty("state_version").GetInt64();
            long controlEpoch = binding.GetProperty("control_epoch").GetInt64();
            string decisionId = OptStr(binding, "decision_id");
            long? decisionDeadline = OptLong(binding, "decision_deadline_millis");
            string offerId = OptStr(binding, "offer_id");

            IReadOnlyList<AiTileMarkGroupFacts> markGroups = BuildMarkGroups(vis, roundId);
            var options = new List<AiCheatOption>();
            foreach (JsonNode o in vis.GetProperty("CheatOptions").EnumerateArray())
            {
                AiBeamSwapSlotFacts? targetSlot = null;
                string slotKindStr = OptStr(o, "TargetSlotKind");
                int? slotIdx = OptInt(o, "TargetSlotIndex");
                if (slotKindStr != null && slotIdx.HasValue)
                {
                    targetSlot = new AiBeamSwapSlotFacts(
                        (AiBeamSwapSlotKind)Enum.Parse(typeof(AiBeamSwapSlotKind), slotKindStr),
                        slotIdx.Value);
                }

                TileId[] optTiles = o.GetProperty("TileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                TileId? targetTile = OptInt(o, "TargetTileId") is int tt ? new TileId(tt) : (TileId?)null;

                options.Add(new AiCheatOption(
                    o.GetProperty("OptionId").GetString(),
                    o.GetProperty("CapabilityId").GetString(),
                    o.GetProperty("Cost").GetInt32(),
                    o.GetProperty("IsSafeDefault").GetBoolean(),
                    o.GetProperty("IsOfferChoice").GetBoolean(),
                    optTiles,
                    targetSlot,
                    o.GetProperty("TargetMarked").GetBoolean(),
                    targetTile));
            }

            var beamCands = new List<AiBeamSwapCandidateFacts>();
            foreach (JsonNode bc in vis.GetProperty("BeamCandidates").EnumerateArray())
            {
                var slot = new AiBeamSwapSlotFacts(
                    (AiBeamSwapSlotKind)Enum.Parse(typeof(AiBeamSwapSlotKind), bc.GetProperty("SlotKind").GetString()),
                    bc.GetProperty("SlotIndex").GetInt32());
                beamCands.Add(new AiBeamSwapCandidateFacts(slot, bc.GetProperty("Marked").GetBoolean(), OptInt(bc, "TileId")));
            }

            AiSleeveBloomDrawKind? sleeveDraw = OptStr(vis, "SleeveDrawKind") is string sdk
                ? (AiSleeveBloomDrawKind)Enum.Parse(typeof(AiSleeveBloomDrawKind), sdk)
                : (AiSleeveBloomDrawKind?)null;
            AiBeamSwapWindow? beamWin = OptStr(vis, "BeamWindow") is string bw
                ? (AiBeamSwapWindow)Enum.Parse(typeof(AiBeamSwapWindow), bw)
                : (AiBeamSwapWindow?)null;

            var opp = new AiCheatOpportunity(
                seat,
                roundId,
                stateVersion,
                controlEpoch,
                vis.GetProperty("CheatPoints").GetInt32(),
                vis.GetProperty("IsOfferChoice").GetBoolean(),
                options,
                decisionId: decisionId,
                decisionDeadlineMillis: decisionDeadline,
                offerId: offerId,
                sleeveDrawKind: sleeveDraw,
                sleeveFirstTileId: OptInt(vis, "SleeveFirstTileId") is int s1 ? new TileId(s1) : (TileId?)null,
                sleeveSecondTileId: OptInt(vis, "SleeveSecondTileId") is int s2 ? new TileId(s2) : (TileId?)null,
                sleeveThirdTileId: OptInt(vis, "SleeveThirdTileId") is int s3 ? new TileId(s3) : (TileId?)null,
                beamWindow: beamWin,
                beamCandidates: beamCands,
                markableHandTileIds: vis.GetProperty("MarkableHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray(),
                activeTileMarkGroups: markGroups);

            TileId[] myHand = vis.GetProperty("MyHandTileIds").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
            TileId? drawn = OptInt(vis, "MyDrawnTileId") is int d ? new TileId(d) : (TileId?)null;

            var ownMelds = new List<AiVisibleMeld>();
            var visibleMelds = new List<AiVisibleMeld>();
            foreach (JsonNode m in vis.GetProperty("VisibleMelds").EnumerateArray())
            {
                int mSeat = m.GetProperty("Seat").GetInt32();
                bool isClosedKan = m.GetProperty("IsClosedKan").GetBoolean();
                if (mSeat != seat && isClosedKan) continue;
                TileId[] tiles = m.GetProperty("Tiles").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray();
                var meld = new AiVisibleMeld(mSeat, tiles);
                if (mSeat == seat) ownMelds.Add(meld);
                else visibleMelds.Add(meld);
            }

            var visibleDiscards = new List<AiVisibleDiscard>();
            var tsumogiriFlags = new List<bool>();
            foreach (JsonNode disc in vis.GetProperty("VisibleDiscards").EnumerateArray())
            {
                visibleDiscards.Add(new AiVisibleDiscard(
                    disc.GetProperty("Seat").GetInt32(),
                    new TileId(disc.GetProperty("Tile").GetInt32()),
                    disc.GetProperty("IsRiichi").GetBoolean(),
                    disc.GetProperty("IsClaimed").GetBoolean()));
                tsumogiriFlags.Add(disc.GetProperty("IsTsumogiri").GetBoolean());
            }

            bool[] seatRiichi = vis.GetProperty("SeatRiichi").EnumerateArray().Select(x => x.GetBoolean()).ToArray();
            int[] closedKans = vis.GetProperty("ConcealedKanCounts").EnumerateArray().Select(x => x.GetInt32()).ToArray();
            var visCtx = new ScoredCheatVisibleContext(
                ownHandTileIds: myHand,
                ownDrawnTileId: drawn,
                ownMelds: ownMelds,
                visibleMelds: visibleMelds,
                visibleDiscards: visibleDiscards,
                visibleDoraIndicators: vis.GetProperty("VisibleDoraIndicators").EnumerateArray().Select(x => new TileId(x.GetInt32())).ToArray(),
                scores: vis.GetProperty("Scores").EnumerateArray().Select(x => x.GetInt64()).ToArray(),
                isRiichi: seatRiichi[seat],
                remainingWallCount: vis.GetProperty("RemainingWallCount").GetInt32(),
                dealerSeat: vis.GetProperty("DealerSeat").GetInt32(),
                roundWind: vis.GetProperty("RoundWind").GetInt32(),
                characterId: vis.GetProperty("CharacterId").GetString());

            var encCtx = new AiEncodingTableContext(
                discardTsumogiriFlags: tsumogiriFlags,
                seatRiichi: seatRiichi,
                concealedKanCounts: closedKans,
                selfFuriten: vis.GetProperty("SelfFuriten").GetBoolean(),
                activeTileMarkGroups: markGroups,
                roundNumber: vis.GetProperty("RoundNumber").GetInt32(),
                honbaSticks: vis.GetProperty("HonbaSticks").GetInt32(),
                riichiSticks: vis.GetProperty("RiichiSticks").GetInt32(),
                phase: (RoundPhase)Enum.Parse(typeof(RoundPhase), vis.GetProperty("Phase").GetString()),
                lastDiscard: OptInt(vis, "LastDiscard") is int ld ? new TileId(ld) : (TileId?)null,
                characterId: vis.GetProperty("CharacterId").GetString(),
                characterTraitsVersion: vis.GetProperty("CharacterTraitsVersion").GetInt32(),
                isTakeoverSeat: vis.GetProperty("IsTakeoverSeat").GetBoolean());

            var policy = new AiCheatPolicy(
                enabled: vis.GetProperty("PolicyEnabled").GetBoolean(),
                maxSpendPerRound: vis.GetProperty("PolicyMaxSpendPerRound").GetInt32(),
                reservePoints: vis.GetProperty("PolicyReservePoints").GetInt32(),
                takeoverMaySpend: vis.GetProperty("PolicyTakeoverMaySpend").GetBoolean());

            int spent = vis.GetProperty("SpentThisRound").GetInt32();
            return (opp, visCtx, spent, encCtx, policy, ParseStyle(vis));
        }

        private static IReadOnlyList<AiTileMarkGroupFacts> BuildMarkGroups(JsonNode vis, string roundId)
        {
            int groupCount = vis.GetProperty("ActiveTileMarkGroupCount").GetInt32();
            List<JsonNode> markedList = vis.GetProperty("ActiveMarkedTiles").EnumerateArray();
            if (groupCount == 0 && markedList.Count == 0) return Array.Empty<AiTileMarkGroupFacts>();

            var usedIds = new HashSet<int>(markedList.Select(m => m.GetProperty("TileId").GetInt32()));
            var result = new List<AiTileMarkGroupFacts>();
            int cursor = 0;
            int filler = 135;
            for (int g = 0; g < Math.Max(groupCount, (markedList.Count + 3) / 4); g++)
            {
                var groupTiles = new List<AiMarkedTileFacts>(4);
                for (int k = 0; k < 4; k++)
                {
                    if (cursor < markedList.Count)
                    {
                        JsonNode m = markedList[cursor++];
                        int tid = m.GetProperty("TileId").GetInt32();
                        var area = (AiTileMarkArea)Enum.Parse(typeof(AiTileMarkArea), m.GetProperty("Area").GetString());
                        int? mSeat = OptInt(m, "Seat");
                        AiRiverPositionFacts river = area == AiTileMarkArea.Discard && mSeat.HasValue
                            ? new AiRiverPositionFacts(roundId, mSeat.Value, 0)
                            : null;
                        groupTiles.Add(new AiMarkedTileFacts(tid, area, mSeat, river));
                    }
                    else
                    {
                        while (usedIds.Contains(filler)) filler--;
                        usedIds.Add(filler);
                        groupTiles.Add(new AiMarkedTileFacts(filler, AiTileMarkArea.NotVisible));
                    }
                }
                result.Add(new AiTileMarkGroupFacts("grp-" + g, roundId, 1, 4, 2, false, groupTiles));
            }
            return result;
        }

        private static CharacterStyle ParseStyle(JsonNode vis)
        {
            double[] s = vis.GetProperty("CharacterStyle").EnumerateArray().Select(x => x.GetDouble()).ToArray();
            return new CharacterStyle(s[0], s[1], s[2], s[3], s[4]);
        }

        private static int? OptInt(JsonNode el, string prop) =>
            el.TryGetProperty(prop, out JsonNode val) && val.Kind == JsonKind.Number ? val.GetInt32() : (int?)null;

        private static long? OptLong(JsonNode el, string prop) =>
            el.TryGetProperty(prop, out JsonNode val) && val.Kind == JsonKind.Number ? val.GetInt64() : (long?)null;

        private static string OptStr(JsonNode el, string prop) =>
            el.TryGetProperty(prop, out JsonNode val) && val.Kind == JsonKind.String ? val.GetString() : null;

        private static AiObservation CloneObservationWithDeadline(AiObservation o, long deadlineMillis) =>
            new AiObservation(
                o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion, deadlineMillis,
                o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks, o.RiichiSticks,
                o.RemainingWallCount, o.MyHandTileIds, o.MyDrawnTileId, o.MyMelds, o.VisibleMelds,
                o.VisibleDiscards, o.VisibleDoraIndicators, o.Scores, o.LegalActions, o.BasicContext);

        private static AiCheatOpportunity CloneOpportunityWithDeadline(AiCheatOpportunity o, long deadlineMillis) =>
            new AiCheatOpportunity(
                o.Seat, o.RoundId, o.StateVersion, o.ControlEpoch, o.CheatPoints, o.IsOfferChoice,
                o.Options, decisionId: o.DecisionId, decisionDeadlineMillis: deadlineMillis,
                offerId: o.OfferId, windowId: o.WindowId, offerDeadlineMillis: o.OfferDeadlineMillis,
                recoveryGeneration: o.RecoveryGeneration, sleeveDrawKind: o.SleeveDrawKind,
                sleeveFirstTileId: o.SleeveFirstTileId, sleeveSecondTileId: o.SleeveSecondTileId,
                sleeveThirdTileId: o.SleeveThirdTileId, beamWindow: o.BeamWindow,
                beamDrawnTileId: o.BeamDrawnTileId, beamEligibleHandTileIds: o.BeamEligibleHandTileIds,
                beamCandidates: o.BeamCandidates, markableHandTileIds: o.MarkableHandTileIds,
                activeTileMarkGroups: o.ActiveTileMarkGroups);

        private static void VerifyEncodedTensorSha(string sid, string name, float[] data, JsonNode expTensors)
        {
            string expected = expTensors.GetProperty(name).GetProperty("dense_float32_le_sha256").GetString();
            byte[] bytes = new byte[data.Length * 4];
            Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
            string actual = Sha256Bytes(bytes);
            if (!string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Encoded tensor SHA mismatch on {sid}/{name}: expected={expected} actual={actual}");
            }
        }

        private struct AllocCounterProbe
        {
            public bool CanUseThreadAllocatedBytes;
            public bool UseProfilerRecorder;
            public string CounterName;
            public string Status;
            public string Reason;
            public long ExpectedMinBytes;
            public long MeasuredBytes;
            public bool Passed;
        }

        private static long ProfiledAllocationBytes(long rawDelta, int iterations, int expectedMinPerIteration, string label)
        {
            if (iterations <= 0) throw new ArgumentOutOfRangeException(nameof(iterations));
            if (rawDelta < 0) throw new InvalidOperationException($"Allocation counter regressed during {label}: {rawDelta}");
            long minimum = checked((long)iterations * expectedMinPerIteration);
            if (rawDelta < minimum)
                throw new InvalidOperationException($"Allocation counter positive control under-reported during {label}: {rawDelta} < {minimum}");
            return rawDelta;
        }

        private static AllocCounterProbe ProbeAllocationCounter()
        {
            const int probeChunks = 16;
            const int chunkSize = 4096;
            const long expectedMin = probeChunks * chunkSize;

            try
            {
                var sink = new byte[probeChunks][];
                long start = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < probeChunks; i++)
                {
                    sink[i] = new byte[chunkSize];
                    sink[i][0] = (byte)(i + 1);
                }
                long end = GC.GetAllocatedBytesForCurrentThread();
                GC.KeepAlive(sink);
                long delta = end - start;
                if (delta >= expectedMin)
                {
                    return new AllocCounterProbe
                    {
                        CanUseThreadAllocatedBytes = true,
                        UseProfilerRecorder = false,
                        CounterName = "System.GC.GetAllocatedBytesForCurrentThread",
                        Status = "MEASURED",
                        Reason = "Positive control passed on current managed thread.",
                        ExpectedMinBytes = expectedMin,
                        MeasuredBytes = delta,
                        Passed = true
                    };
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[M205] GC.GetAllocatedBytesForCurrentThread unavailable: " + ex.GetType().Name + ": " + ex.Message);
            }

            try
            {
                using var rec = ProfilerRecorder.StartNew(ProfilerCategory.Memory, "GC Allocated In Frame", 128);
                if (rec.Valid)
                {
                    var sink = new byte[probeChunks][];
                    long start = rec.CurrentValue;
                    for (int i = 0; i < probeChunks; i++)
                    {
                        sink[i] = new byte[chunkSize];
                        sink[i][0] = (byte)(i + 1);
                    }
                    long end = rec.CurrentValue;
                    GC.KeepAlive(sink);
                    long delta = end - start;
                    if (delta >= expectedMin)
                    {
                        return new AllocCounterProbe
                        {
                            CanUseThreadAllocatedBytes = false,
                            UseProfilerRecorder = true,
                            CounterName = "Unity.Profiling.ProfilerRecorder(GC Allocated In Frame)",
                            Status = "MEASURED",
                            Reason = "Positive control passed via ProfilerRecorder.",
                            ExpectedMinBytes = expectedMin,
                            MeasuredBytes = delta,
                            Passed = true
                        };
                    }
                }
            }
            catch (Exception ex)
            {
                UnityEngine.Debug.LogWarning("[M205] ProfilerRecorder GC Allocated In Frame unavailable: " + ex.GetType().Name + ": " + ex.Message);
            }

            return new AllocCounterProbe
            {
                CanUseThreadAllocatedBytes = false,
                UseProfilerRecorder = false,
                CounterName = "NONE",
                Status = "UNMEASURED",
                Reason = "Neither GC.GetAllocatedBytesForCurrentThread nor ProfilerRecorder(GC Allocated In Frame) passed the 65536B positive control probe.",
                ExpectedMinBytes = expectedMin,
                MeasuredBytes = 0L,
                Passed = false
            };
        }

        public static void RunSelfCheckNegativeValidators()
        {
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("self", "value", new[] { float.NaN })))
                throw new InvalidOperationException("Failed to reject NaN value.");
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("self", "value", new[] { float.PositiveInfinity })))
                throw new InvalidOperationException("Failed to reject +Infinity value.");
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("self", "ordinary_logits", new[] { float.NaN })))
                throw new InvalidOperationException("Failed to reject NaN ordinary logit.");
            if (!AssertThrowsInvalidOp(() => AssertAllFinite("self", "cheat_logits", new[] { float.PositiveInfinity })))
                throw new InvalidOperationException("Failed to reject infinite cheat logit.");
            if (!AssertThrowsInvalidOp(() => AssertOutputVector("self", "value", new[] { 0.0f, 1.0f }, 1)))
                throw new InvalidOperationException("Failed to reject actual output shape mismatch.");
            if (!AssertThrowsInvalidOp(() => ProfiledAllocationBytes(-1, 1, 0, "negative-counter")))
                throw new InvalidOperationException("Allocation counter accepted a negative delta.");
            if (!AssertThrowsInvalidOp(() => ProfiledAllocationBytes(1024, 1, 8192, "under-counted-positive-control")))
                throw new InvalidOperationException("Allocation counter accepted an under-reported positive allocation control.");
            if (!AssertThrowsInvalidOp(() => MaxAbsDiff(new[] { float.NaN }, new[] { 0.0f }, "self", "value")))
                throw new InvalidOperationException("MaxAbsDiff failed to reject NaN.");
            if (!AssertThrowsInvalidOp(() => MaxAbsDiff(new[] { 0.0f }, new[] { 0.0f, 0.0f }, "self", "value")))
                throw new InvalidOperationException("MaxAbsDiff failed to reject length mismatch.");
            if (!AssertThrowsInvalidOp(() => ValidateExpectedHeadSelection("self", true, false, 48, -1,
                    new float[AiFeatureEncoder.OrdinaryMaxActions], new float[AiFeatureEncoder.CheatTotalSlots])))
                throw new InvalidOperationException("Frozen ordinary slot validator accepted out-of-range slot.");
            if (!AssertThrowsInvalidOp(() => ValidateExpectedHeadSelection("self", true, false, 0, -1,
                    new float[AiFeatureEncoder.OrdinaryMaxActions], new float[AiFeatureEncoder.CheatTotalSlots])))
                throw new InvalidOperationException("Frozen ordinary slot validator accepted inactive candidate.");
            var frozenBrief = new ExpectedOriginalAction { Kind = "Discard", Tile = 17, Tiles = Array.Empty<int>(), HasTile = true };
            var completeAction = new ExpectedOriginalAction { Kind = "Discard", Tile = 17, Tiles = new[] { 17 }, HasTile = true, HasTiles = true };
            if (!MatchesDeclaredFields(frozenBrief, completeAction))
                throw new InvalidOperationException("Abbreviated expected action must compare only fields it declares.");
            var completeReferenceNoSeat = new ExpectedOriginalAction { Kind = "Kan", Tile = 127, OptionId = "added-kan-31", KanKind = "Added", HasKanKind = true, AbortiveDraw = null, Tiles = new[] { 127, 124, 125, 126 } };
            var candidateWithSeat = new ExpectedOriginalAction { Kind = "Kan", Seat = 1, Tile = 127, OptionId = "added-kan-31", KanKind = "Added", HasKanKind = true, AbortiveDraw = null, Tiles = new[] { 127, 124, 125, 126 } };
            if (!SameCompleteOriginalAction(completeReferenceNoSeat, candidateWithSeat))
                throw new InvalidOperationException("Reference identity comparison must not require the observer Seat field.");

            RunReferenceSchemaNegativeChecks();
            RunManifestAndReferenceIdentityNegativeChecks();

            var referenceActions = new List<LegalActionOption>
            {
                new LegalActionOption(LegalActionKind.Discard, 1, new TileId(16), tiles: new[] { new TileId(16) }),
                new LegalActionOption(LegalActionKind.Discard, 1, new TileId(19), tiles: new[] { new TileId(19) }),
                new LegalActionOption(LegalActionKind.Discard, 1, new TileId(17), tiles: new[] { new TileId(17) }),
                new LegalActionOption(LegalActionKind.Discard, 1, new TileId(108), tiles: new[] { new TileId(108) })
            };
            if (!AssertThrowsInvalidOp(() => ValidateReferenceCandidateBinding("S01-self", referenceActions, new[] { 1f, 1f, 1f, 1f }, 3, 2)))
                throw new InvalidOperationException("Reference model index negative was accepted.");
            if (!AssertThrowsInvalidOp(() => ValidateReferenceCandidateBinding("S01-self", referenceActions, new[] { 1f, 1f, 1f, 0f }, 3, 3)))
                throw new InvalidOperationException("Inactive reference candidate negative was accepted.");
            ValidateReferenceCandidateBinding("S01-self", referenceActions, new[] { 1f, 1f, 1f, 1f }, 3, 3);

            var kanReferenceNoSeat = new ExpectedOriginalAction
            {
                Kind = "Kan", Tile = 127, OptionId = "added-kan-31", KanKind = "Added",
                Tiles = new[] { 127, 124, 125, 126 }, HasTile = true, HasOptionId = true,
                HasKanKind = true, HasAbortiveDraw = true, HasTiles = true
            };
            var kanCandidateWithSeat = new ExpectedOriginalAction
            {
                Kind = "Kan", Seat = 1, Tile = 127, OptionId = "added-kan-31", KanKind = "Added",
                Tiles = new[] { 127, 124, 125, 126 }, HasTile = true, HasOptionId = true,
                HasKanKind = true, HasAbortiveDraw = false, HasTiles = true
            };
            if (!SameCompleteOriginalAction(kanReferenceNoSeat, kanCandidateWithSeat))
                throw new InvalidOperationException("Model reference identity comparison incorrectly required an absent Seat field.");

            JsonNode longRef = M205SentisJson.Parse("{\"value\":{\"shape\":[1],\"dtype\":\"float32\",\"values\":[0.1,0.0]}}");
            if (!AssertThrowsInvalidOp(() => ReadAndValidateReferenceTensor("self", "value", longRef, 1)))
                throw new InvalidOperationException("ReadAndValidateReferenceTensor failed to reject long_reference_value.");

            JsonNode badShapeRef = M205SentisJson.Parse("{\"value\":{\"shape\":[2],\"dtype\":\"float32\",\"values\":[0.1]}}");
            if (!AssertThrowsInvalidOp(() => ReadAndValidateReferenceTensor("self", "value", badShapeRef, 1)))
                throw new InvalidOperationException("ReadAndValidateReferenceTensor failed to reject wrong shape.");
            JsonNode shortRef = M205SentisJson.Parse("{\"value\":{\"shape\":[1],\"dtype\":\"float32\",\"values\":[]}}");
            if (!AssertThrowsInvalidOp(() => ReadAndValidateReferenceTensor("self", "value", shortRef, 1)))
                throw new InvalidOperationException("ReadAndValidateReferenceTensor failed to reject short reference values.");

            float[] logits = new float[AiFeatureEncoder.OrdinaryMaxActions];
            float[] mask = new float[AiFeatureEncoder.OrdinaryMaxActions];
            mask[0] = 1.0f;
            logits[0] = 0.25f;
            for (int i = 1; i < logits.Length; i++) logits[i] = MaskedLogitValue;
            byte[] bits = BitConverter.GetBytes(MaskedLogitValue);
            int rawInt = BitConverter.ToInt32(bits, 0) - 1;
            logits[1] = BitConverter.ToSingle(BitConverter.GetBytes(rawInt), 0);
            if (!AssertThrowsInvalidOp(() => AssertMaskedLogitsStrict("self", "ordinary", logits, mask)))
                throw new InvalidOperationException("AssertMaskedLogitsStrict failed to reject 1-ULP padding drift.");
        }

        private static void RunReferenceSchemaNegativeChecks()
        {
            JsonNode valid = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127,124,125,126],\"OptionId\":\"added-kan-31\",\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
            JsonNode missingOption = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127,124,125,126],\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
            JsonNode missingTiles = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"OptionId\":\"added-kan-31\",\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
            JsonNode wrongType = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Kan\",\"Tile\":127,\"Tiles\":[127],\"OptionId\":31,\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
            JsonNode explicitNull = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":null,\"AbortiveDraw\":null}}");
            JsonNode wrongInapplicableKanKind = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":\"Added\",\"AbortiveDraw\":null}}");
            JsonNode wrongInapplicableAbortive = M205SentisJson.Parse("{\"selected_original_action\":{\"Kind\":\"Discard\",\"Tile\":17,\"Tiles\":[17],\"OptionId\":null,\"KanKind\":null,\"AbortiveDraw\":\"Kyuushu\"}}");
            ExpectedOriginalAction parsed = ParseExpectedOriginalAction(valid);
            if (parsed == null || parsed.OptionId != "added-kan-31" || parsed.KanKind != "Added")
                throw new InvalidOperationException("Valid complete model reference selected action did not parse.");
            if (!AssertThrowsInvalidOp(() => ParseExpectedOriginalAction(missingOption)))
                throw new InvalidOperationException("Model reference schema accepted missing OptionId.");
            if (!AssertThrowsInvalidOp(() => ParseExpectedOriginalAction(missingTiles)))
                throw new InvalidOperationException("Model reference schema accepted missing Tiles.");
            if (!AssertThrowsInvalidOp(() => ParseExpectedOriginalAction(wrongType)))
                throw new InvalidOperationException("Model reference schema accepted OptionId with wrong type.");
            ExpectedOriginalAction nullValues = ParseExpectedOriginalAction(explicitNull);
            if (nullValues == null || nullValues.OptionId != null || !nullValues.HasOptionId || nullValues.KanKind != null || !nullValues.HasKanKind)
                throw new InvalidOperationException("Allowed explicit nulls were not preserved as present reference fields.");
            var canonicalDiscard = new ExpectedOriginalAction
            {
                Kind = "Discard", Tile = 17, Tiles = new[] { 17 }, HasTile = true, HasTiles = true,
                HasOptionId = true, HasKanKind = true, HasAbortiveDraw = true
            };
            if (SameCompleteOriginalAction(ParseExpectedOriginalAction(wrongInapplicableKanKind), canonicalDiscard))
                throw new InvalidOperationException("Complete reference identity accepted inapplicable non-null KanKind on Discard.");
            if (SameCompleteOriginalAction(ParseExpectedOriginalAction(wrongInapplicableAbortive), canonicalDiscard))
                throw new InvalidOperationException("Complete reference identity accepted inapplicable non-null AbortiveDraw on Discard.");
        }

        private static bool AssertThrowsInvalidOp(Action action)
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

        private static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

        internal static void AssertOutputVector(string sid, string tensorName, float[] values, int expectedLength)
        {
            if (values == null || values.Length != expectedLength)
                throw new InvalidOperationException($"Actual output shape mismatch on {sid}/{tensorName}: got={values?.Length ?? -1}, expected=[{expectedLength}]");
            AssertAllFinite(sid, tensorName, values);
        }

        internal static void AssertAllFinite(string sid, string tensorName, float[] values)
        {
            for (int i = 0; i < values.Length; i++)
            {
                if (!IsFinite(values[i]))
                {
                    throw new InvalidOperationException($"Non-finite float detected on {sid}/{tensorName}[{i}]: {values[i]}");
                }
            }
        }

        internal static void ValidateExpectedHeadSelection(
            string sid,
            bool isOrdinary,
            bool skipInference,
            int ordinarySlot,
            int cheatSlot,
            float[] ordinaryMask,
            float[] cheatMask)
        {
            if (ordinaryMask.Any(v => v != 0.0f && v != 1.0f) || cheatMask.Any(v => v != 0.0f && v != 1.0f))
                throw new InvalidOperationException($"Non-binary candidate mask on {sid}");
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

        internal static void AssertMaskedLogitsStrict(string sid, string headName, float[] logits, float[] mask)
        {
            if (logits.Length != mask.Length)
            {
                throw new InvalidOperationException($"Mask/logit length mismatch on {sid}/{headName}: logits={logits.Length}, mask={mask.Length}");
            }
            AssertAllFinite(sid, headName, logits);
            for (int i = 0; i < logits.Length; i++)
            {
                if (!IsFinite(logits[i]))
                    throw new InvalidOperationException($"Non-finite output on {sid}/{headName}[{i}]");
                if (mask[i] != 0.0f && mask[i] != 1.0f)
                    throw new InvalidOperationException($"Non-binary mask value on {sid}/{headName}[{i}]: {mask[i]}");
                if (mask[i] == 0.0f && logits[i] != MaskedLogitValue)
                    throw new InvalidOperationException($"Masked slot strict equality failed on {sid}/{headName}[{i}]: expected={MaskedLogitValue}, actual={logits[i]}");
            }
        }

        private static ExpectedOriginalAction ParseFrozenOriginalAction(JsonNode action)
        {
            return new ExpectedOriginalAction
            {
                Kind = action.GetProperty("kind").GetString(),
                Seat = OptInt(action, "seat"),
                KanKind = OptStr(action, "kan_kind"),
                AbortiveDraw = OptStr(action, "abortive_draw"),
                Tile = OptInt(action, "tile"),
                OptionId = OptStr(action, "option_id"),
                Tiles = action.TryGetProperty("tiles", out JsonNode tiles) && !tiles.IsNull
                    ? tiles.EnumerateArray().Select(x => x.GetInt32()).ToArray() : Array.Empty<int>(),
                HasTile = action.TryGetProperty("tile", out _),
                HasOptionId = action.TryGetProperty("option_id", out _),
                HasKanKind = action.TryGetProperty("kan_kind", out _),
                HasAbortiveDraw = action.TryGetProperty("abortive_draw", out _),
                HasTiles = action.TryGetProperty("tiles", out _)
            };
        }

        internal static ExpectedOriginalAction ParseExpectedOriginalAction(JsonNode refItem)
        {
            if (!refItem.TryGetProperty("selected_original_action", out JsonNode actEl) || actEl.IsNull)
                return null;
            RequireReferenceProperty(actEl, "Kind", JsonKind.String);
            RequireReferenceProperty(actEl, "Tile", JsonKind.Number, JsonKind.Null);
            RequireReferenceProperty(actEl, "Tiles", JsonKind.Array);
            RequireReferenceProperty(actEl, "OptionId", JsonKind.String, JsonKind.Null);
            RequireReferenceProperty(actEl, "KanKind", JsonKind.String, JsonKind.Null);
            RequireReferenceProperty(actEl, "AbortiveDraw", JsonKind.String, JsonKind.Null);
            return new ExpectedOriginalAction
            {
                Kind = actEl.GetProperty("Kind").GetString(),
                KanKind = OptStr(actEl, "KanKind"),
                AbortiveDraw = OptStr(actEl, "AbortiveDraw"),
                Tile = OptInt(actEl, "Tile"),
                OptionId = OptStr(actEl, "OptionId"),
                Tiles = actEl.GetProperty("Tiles").EnumerateArray().Select(x => x.GetInt32()).ToArray(),
                HasTile = true,
                HasOptionId = true,
                HasKanKind = true,
                HasAbortiveDraw = true,
                HasTiles = true,
            };
        }

        private static void RequireReferenceProperty(JsonNode parent, string name, params JsonKind[] allowedKinds)
        {
            if (!parent.TryGetProperty(name, out JsonNode value))
                throw new InvalidOperationException($"Reference selected_original_action missing required field '{name}'");
            if (!allowedKinds.Contains(value.Kind))
                throw new InvalidOperationException($"Reference selected_original_action field '{name}' has invalid type {value.Kind}");
        }

        internal static bool SameCompleteOriginalAction(ExpectedOriginalAction reference, ExpectedOriginalAction candidate)
        {
            if (reference == null || candidate == null ||
                !string.Equals(reference.Kind, candidate.Kind, StringComparison.Ordinal) ||
                reference.Tile != candidate.Tile ||
                !string.Equals(reference.OptionId, candidate.OptionId, StringComparison.Ordinal) ||
                reference.Tiles == null || candidate.Tiles == null || !reference.Tiles.AsSpan().SequenceEqual(candidate.Tiles))
                return false;

            if (string.Equals(reference.Kind, LegalActionKind.Kan.ToString(), StringComparison.Ordinal))
                return reference.HasKanKind && candidate.HasKanKind &&
                    string.Equals(reference.KanKind, candidate.KanKind, StringComparison.Ordinal) &&
                    reference.AbortiveDraw == null && candidate.AbortiveDraw == null;
            if (string.Equals(reference.Kind, LegalActionKind.Other.ToString(), StringComparison.Ordinal))
                return reference.HasAbortiveDraw && candidate.HasAbortiveDraw &&
                    string.Equals(reference.AbortiveDraw, candidate.AbortiveDraw, StringComparison.Ordinal) &&
                    reference.KanKind == null && candidate.KanKind == null;
            return reference.KanKind == null && candidate.KanKind == null &&
                reference.AbortiveDraw == null && candidate.AbortiveDraw == null;
        }

        private static bool MatchesDeclaredFields(ExpectedOriginalAction left, ExpectedOriginalAction right)
        {
            return left != null && right != null &&
                string.Equals(left.Kind, right.Kind, StringComparison.Ordinal) &&
                (!left.Seat.HasValue || left.Seat == right.Seat) &&
                (!left.HasTile || left.Tile == right.Tile) &&
                (!left.HasOptionId || string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal)) &&
                (!left.HasKanKind || string.Equals(left.KanKind, right.KanKind, StringComparison.Ordinal)) &&
                (!left.HasAbortiveDraw || string.Equals(left.AbortiveDraw, right.AbortiveDraw, StringComparison.Ordinal)) &&
                (!left.HasTiles || left.Tiles.AsSpan().SequenceEqual(right.Tiles));
        }

        internal static bool SameOriginalAction(ExpectedOriginalAction left, ExpectedOriginalAction right)
        {
            return left != null && right != null &&
                string.Equals(left.Kind, right.Kind, StringComparison.Ordinal) &&
                (!left.Seat.HasValue || left.Seat == right.Seat) &&
                (!left.HasTile || left.Tile == right.Tile) &&
                (!left.HasOptionId || string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal)) &&
                (!left.HasKanKind || string.Equals(left.KanKind, right.KanKind, StringComparison.Ordinal)) &&
                (!left.HasAbortiveDraw || string.Equals(left.AbortiveDraw, right.AbortiveDraw, StringComparison.Ordinal)) &&
                (!left.HasTiles || left.Tiles != null && right.Tiles != null && left.Tiles.AsSpan().SequenceEqual(right.Tiles));
        }

        internal static void AssertFrozenOrdinaryIdentity(
            string sid,
            LegalActionOption chosen,
            BasicAiContext basicContext,
            ExpectedOriginalAction frozen,
            ExpectedOriginalAction completeReference)
        {
            if (frozen == null || completeReference == null ||
                !string.Equals(frozen.Kind, completeReference.Kind, StringComparison.Ordinal) ||
                (frozen.Seat.HasValue && frozen.Seat != completeReference.Seat) ||
                (frozen.HasTile && frozen.Tile != completeReference.Tile) ||
                (frozen.HasOptionId && !string.Equals(frozen.OptionId, completeReference.OptionId, StringComparison.Ordinal)) ||
                (frozen.HasKanKind && !string.Equals(frozen.KanKind, completeReference.KanKind, StringComparison.Ordinal)) ||
                (frozen.HasAbortiveDraw && !string.Equals(frozen.AbortiveDraw, completeReference.AbortiveDraw, StringComparison.Ordinal)) ||
                (frozen.HasTiles && !frozen.Tiles.AsSpan().SequenceEqual(completeReference.Tiles)))
                throw new InvalidOperationException($"Frozen abbreviated identity disagrees with the corresponding complete candidate on {sid}.");
            AssertOrdinaryCandidateIdentity(sid, chosen, basicContext, frozen);
            if (!SameCompleteOriginalAction(completeReference, ExpectedOriginalAction.FromCompleteCandidate(chosen, basicContext)))
                throw new InvalidOperationException($"Complete candidate differs from its canonical reference slot on {sid}");
        }

        private static bool SameCandidateIdentity(LegalActionOption left, LegalActionOption right)
        {
            if (left == null || right == null || left.Kind != right.Kind || left.Seat != right.Seat ||
                left.Tile != right.Tile || !string.Equals(left.OptionId, right.OptionId, StringComparison.Ordinal) ||
                left.Tiles.Count != right.Tiles.Count) return false;
            for (int i = 0; i < left.Tiles.Count; i++) if (left.Tiles[i] != right.Tiles[i]) return false;
            return true;
        }

        internal static void ValidateReferenceCandidateBinding(
            string sampleId,
            IReadOnlyList<LegalActionOption> actions,
            float[] mask,
            int expectedSlot,
            int actualSlot)
        {
            ValidateReferenceArgmaxIndex(sampleId, expectedSlot, actualSlot);
            if (expectedSlot < 0 || expectedSlot >= actions.Count || expectedSlot >= mask.Length || mask[expectedSlot] != 1.0f)
                throw new InvalidOperationException($"Reference candidate slot missing/inactive on {sampleId}");
            if (actualSlot < 0 || actualSlot >= actions.Count || !SameCandidateIdentity(actions[actualSlot], actions[expectedSlot]))
                throw new InvalidOperationException($"Reference candidate identity mismatch on {sampleId}");
        }

        private static void AssertReferenceOrdinaryCandidateIdentity(
            string sid,
            LegalActionOption chosen,
            BasicAiContext basicContext,
            LegalActionOption canonicalReferenceSlot,
            int expectedSlot,
            int actualSlot)
        {
            ValidateReferenceArgmaxIndex(sid, expectedSlot, actualSlot);
            if (!SameCandidateIdentity(chosen, canonicalReferenceSlot))
                throw new InvalidOperationException($"Model-reference selected candidate differs from its canonical slot on {sid}");
            AssertOrdinaryCandidateIdentity(sid, chosen, basicContext,
                ExpectedOriginalAction.FromCompleteCandidate(canonicalReferenceSlot, basicContext));
        }

        internal static void AssertOrdinaryCandidateIdentity(
            string sid,
            LegalActionOption chosen,
            BasicAiContext basicContext,
            ExpectedOriginalAction expected)
        {
            if (expected == null)
            {
                throw new InvalidOperationException($"Missing selected_original_action in reference outputs for ordinary sample {sid}");
            }

            if (expected.Seat.HasValue && chosen.Seat != expected.Seat.Value)
                throw new InvalidOperationException($"Ordinary candidate seat mismatch on {sid}: got={chosen.Seat}, expected={expected.Seat}");
            if (!string.Equals(chosen.Kind.ToString(), expected.Kind, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Ordinary candidate Kind mismatch on {sid}: got={chosen.Kind}, expected={expected.Kind}");
            }
            int? actualTile = chosen.Tile.HasValue ? chosen.Tile.Value.Value : (int?)null;
            if (expected.HasTile && actualTile != expected.Tile)
                throw new InvalidOperationException($"Ordinary candidate Tile mismatch on {sid}: got={actualTile}, expected={expected.Tile}");
            if (expected.HasOptionId && !string.Equals(chosen.OptionId, expected.OptionId, StringComparison.Ordinal))
                throw new InvalidOperationException($"Ordinary candidate OptionId mismatch on {sid}: got={chosen.OptionId}, expected={expected.OptionId}");
            int[] actualTiles = chosen.Tiles.Select(t => t.Value).ToArray();
            if (expected.HasTiles && !actualTiles.AsSpan().SequenceEqual(expected.Tiles))
                throw new InvalidOperationException($"Ordinary candidate Tiles mismatch on {sid}: got=[{string.Join(",", actualTiles)}], expected=[{string.Join(",", expected.Tiles)}]");

            string actualKanKind = null;
            string actualAbortive = null;
            if ((expected.HasKanKind || expected.HasAbortiveDraw) && basicContext != null && basicContext.TryGetFacts(chosen, out BasicCandidateFacts facts))
            {
                actualKanKind = facts.KanKind.HasValue ? facts.KanKind.Value.ToString() : null;
                actualAbortive = facts.AbortiveDraw.HasValue ? facts.AbortiveDraw.Value.ToString() : null;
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

        internal static void ValidateReferenceArgmaxIndex(string sampleId, int referenceIndex, int actualIndex)
        {
            if (referenceIndex < 0 || actualIndex != referenceIndex)
                throw new InvalidOperationException($"Model-reference argmax index mismatch on {sampleId}: actual={actualIndex}, expected={referenceIndex}");
        }

        private static int? ReferenceArgmax(JsonNode tensor, float[] mask)
        {
            List<JsonNode> values = tensor.GetProperty("values").EnumerateArray();
            if (values.Count != mask.Length) throw new InvalidOperationException("Reference argmax tensor shape mismatch.");
            int best = -1;
            float bestValue = float.NegativeInfinity;
            for (int i = 0; i < mask.Length; i++)
            {
                float value = values[i].GetSingle();
                if (!IsFinite(value)) throw new InvalidOperationException($"Non-finite reference argmax slot {i}");
                if (mask[i] == 1.0f && (best < 0 || value > bestValue)) { best = i; bestValue = value; }
            }
            return best >= 0 ? best : (int?)null;
        }

        internal static float[] ReadAndValidateReferenceTensor(string sid, string name, JsonNode refOuts, int expectedLength)
        {
            if (!refOuts.TryGetProperty(name, out JsonNode tensorEl) || tensorEl.IsNull)
            {
                throw new InvalidOperationException($"Reference output missing '{name}' on {sid}");
            }
            string dtype = OptStr(tensorEl, "dtype");
            if (!string.Equals(dtype, "float32", StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Reference output '{name}' dtype mismatch on {sid}: got={dtype}");
            }
            List<JsonNode> shapeItems = tensorEl.GetProperty("shape").EnumerateArray();
            if (shapeItems.Count != 1 || shapeItems[0].GetInt32() != expectedLength)
            {
                throw new InvalidOperationException($"Reference output '{name}' shape mismatch on {sid}: expected=[{expectedLength}]");
            }
            List<JsonNode> items = tensorEl.GetProperty("values").EnumerateArray();
            if (items.Count != expectedLength)
            {
                throw new InvalidOperationException($"Reference output '{name}' element count mismatch on {sid}: got={items.Count}, expected={expectedLength}");
            }
            var arr = new float[expectedLength];
            for (int i = 0; i < expectedLength; i++)
            {
                float v = items[i].GetSingle();
                if (!IsFinite(v))
                {
                    throw new InvalidOperationException($"Non-finite reference float on {sid}/{name}[{i}]: {v}");
                }
                arr[i] = v;
            }
            return arr;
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

        internal static float MaxAbsDiff(float[] a, float[] b, string sid, string tensorName)
        {
            if (a.Length != b.Length)
            {
                throw new InvalidOperationException($"Tensor length mismatch on {sid}/{tensorName}: actual={a.Length}, reference={b.Length}");
            }
            float max = 0.0f;
            for (int i = 0; i < a.Length; i++)
            {
                if (!IsFinite(a[i]))
                    throw new InvalidOperationException($"Non-finite actual value on {sid}/{tensorName}[{i}]: {a[i]}");
                if (!IsFinite(b[i]))
                    throw new InvalidOperationException($"Non-finite reference value on {sid}/{tensorName}[{i}]: {b[i]}");
                float d = Math.Abs(a[i] - b[i]);
                if (!IsFinite(d))
                    throw new InvalidOperationException($"Non-finite diff on {sid}/{tensorName}[{i}]");
                if (d > max) max = d;
            }
            return max;
        }

        private static M205LatencyStats ComputeLatencyStats(
            double[] values,
            AllocCounterProbe allocProbe,
            int startThreadId,
            int endThreadId,
            long threadAllocDeltaBytes,
            long memDeltaBytes,
            long monoDeltaBytes,
            int gen0Delta,
            int gen1Delta,
            int gen2Delta,
            int iterations)
        {
            double[] sorted = (double[])values.Clone();
            Array.Sort(sorted);
            double sum = 0.0;
            for (int i = 0; i < sorted.Length; i++) sum += sorted[i];

            bool sameThread = startThreadId == endThreadId;
            bool validMeasurement = allocProbe.Passed && (allocProbe.UseProfilerRecorder || sameThread) && threadAllocDeltaBytes >= 0;
            string status = validMeasurement ? allocProbe.Status : "UNMEASURED";
            string reason = !allocProbe.Passed
                ? allocProbe.Reason
                : (allocProbe.UseProfilerRecorder
                    ? "ProfilerRecorder positive control detects frame allocations but cannot attribute them to each awaited call; per-call allocation is UNMEASURED."
                    : (threadAllocDeltaBytes < 0
                        ? "Allocation counter returned an invalid/regressed sample during the measurement window."
                        : $"Managed thread changed during sampling window ({startThreadId} -> {endThreadId}); cross-thread counter rejected."));
            double? allocPerCall = (status == "MEASURED") ? (threadAllocDeltaBytes / (double)iterations) : (double?)null;

            return new M205LatencyStats
            {
                P50Ms = Percentile(sorted, 0.50),
                P95Ms = Percentile(sorted, 0.95),
                P99Ms = Percentile(sorted, 0.99),
                MeanMs = sum / sorted.Length,
                MaxMs = sorted[sorted.Length - 1],
                AllocCounterName = allocProbe.CounterName,
                AllocCounterStatus = status,
                AllocCounterReason = reason,
                AllocThreadScope = allocProbe.UseProfilerRecorder
                    ? "Unity frame recorder used only for positive-control diagnostics; not attributed per call because awaited work can span frames/threads."
                    : $"CallingThreadOnly (StartTid={startThreadId}, EndTid={endThreadId}), calls={iterations}",
                AllocPositiveControlExpectedMinBytes = allocProbe.ExpectedMinBytes,
                AllocPositiveControlMeasuredBytes = allocProbe.MeasuredBytes,
                AllocPositiveControlPassed = allocProbe.Passed,
                GcAllocatedBytesPerCall = allocPerCall,
                NetHeapGrowthBytesTotal = memDeltaBytes,
                MonoUsedGrowthBytesTotal = monoDeltaBytes,
                GcGen0Collections = gen0Delta,
                GcGen1Collections = gen1Delta,
                GcGen2Collections = gen2Delta,
                SamplingWindowCallCount = iterations,
                FrameRecorderBytesPerCall = null
            };
        }

        private static double Percentile(double[] sorted, double p)
        {
            if (sorted.Length == 0) return 0.0;
            int idx = (int)Math.Ceiling(p * sorted.Length) - 1;
            if (idx < 0) idx = 0;
            if (idx >= sorted.Length) idx = sorted.Length - 1;
            return sorted[idx];
        }

        private static async Task<byte[]> LoadPackagedOnnxBytesAsync(string path)
        {
            if (!path.Contains("://", StringComparison.Ordinal))
            {
                if (!File.Exists(path)) throw new FileNotFoundException("Missing packaged ONNX bytes for SHA verification.", path);
                return File.ReadAllBytes(path);
            }

            using var request = UnityWebRequest.Get(path);
            request.timeout = OnnxReadTimeoutSeconds;
            request.redirectLimit = 0;
            var elapsed = Stopwatch.StartNew();
            UnityWebRequestAsyncOperation operation = request.SendWebRequest();
            while (!operation.isDone)
            {
                if (elapsed.Elapsed.TotalSeconds >= OnnxReadTimeoutSeconds)
                {
                    request.Abort();
                    throw new TimeoutException($"Timed out reading packaged ONNX bytes after {OnnxReadTimeoutSeconds}s: {path}");
                }
                await Awaitable.NextFrameAsync(Application.exitCancellationToken);
            }
            if (request.result != UnityWebRequest.Result.Success)
                throw new IOException($"Could not read packaged ONNX bytes ({request.result}): {path}: {request.error}");
            return request.downloadHandler.data;
        }

        internal static string ResolveOnnxArtifactFileName(JsonNode manifestRoot)
        {
            JsonNode onnxArtifactEl = manifestRoot.GetProperty("onnx_artifact");
            string fileName = onnxArtifactEl.TryGetProperty("file", out JsonNode fileEl) && !fileEl.IsNull
                ? fileEl.GetString()
                : "mahjong_preflight_v1.onnx";
            if (string.IsNullOrWhiteSpace(fileName) ||
                Path.IsPathRooted(fileName) ||
                !string.Equals(Path.GetFileName(fileName), fileName, StringComparison.Ordinal) ||
                !fileName.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Unsafe or invalid onnx_artifact.file in manifest: {fileName}");
            }
            return fileName;
        }

        internal static void ValidateManifestAndReferenceIdentities(
            JsonNode manifestRoot,
            JsonNode samplesRoot,
            JsonNode refRoot,
            string actualSamplesSha,
            string actualRefSha)
        {
            JsonNode contractEl = manifestRoot.GetProperty("contract");
            string schemaVer = contractEl.GetProperty("schema_version").GetString();
            int layoutVer = contractEl.GetProperty("layout_version").GetInt32();
            int featureVer = contractEl.GetProperty("feature_version").GetInt32();
            int capVer = contractEl.GetProperty("capability_contract_version").GetInt32();
            if (!string.Equals(schemaVer, AiFeatureEncoder.SchemaVersion, StringComparison.Ordinal) ||
                layoutVer != AiFeatureEncoder.LayoutVersion ||
                featureVer != AiFeatureEncoder.FeatureVersion ||
                capVer != AiFeatureEncoder.CapabilityContractVersion)
            {
                throw new InvalidOperationException(
                    $"Model manifest contract mismatch: schema={schemaVer}, layout={layoutVer}, feature={featureVer}, capability={capVer}");
            }

            string purpose = manifestRoot.TryGetProperty("purpose", out JsonNode purposeEl) && purposeEl.Kind == JsonKind.String
                ? purposeEl.GetString()
                : null;
            bool hasRulesetStr = contractEl.TryGetProperty("ruleset_version", out JsonNode rulesetStrEl);
            bool hasRulesetNum = contractEl.TryGetProperty("ruleset_version_number", out JsonNode rulesetNumEl);
            if (hasRulesetStr != hasRulesetNum)
            {
                throw new InvalidOperationException(
                    $"Model manifest contract partial ruleset version fields (ruleset_version={hasRulesetStr}, ruleset_version_number={hasRulesetNum}).");
            }
            if (!hasRulesetStr && !hasRulesetNum)
            {
                bool isLegacyM205 = string.Equals(purpose, "preflight_random_weights_only", StringComparison.Ordinal) &&
                                    !manifestRoot.TryGetProperty("source_checkpoint", out _);
                if (!isLegacyM205)
                {
                    throw new InvalidOperationException(
                        $"Model manifest contract missing required ruleset_version and ruleset_version_number for purpose='{purpose ?? "<missing>"}'.");
                }
            }
            else
            {
                string rulesetStr = rulesetStrEl.Kind == JsonKind.String ? rulesetStrEl.GetString() : null;
                int rulesetNum = rulesetNumEl.Kind == JsonKind.Number ? rulesetNumEl.GetInt32() : -1;
                if (!string.Equals(rulesetStr, "v5-riichi-standard-1", StringComparison.Ordinal) ||
                    rulesetNum != (int)ProtocolConstants.RulesetVersion)
                {
                    throw new InvalidOperationException(
                        $"Model manifest ruleset version mismatch: ruleset_version='{rulesetStr ?? "<invalid>"}', ruleset_version_number={rulesetNum}");
                }
            }

            string modelId = manifestRoot.GetProperty("model_id").GetString();
            if (string.IsNullOrWhiteSpace(modelId))
            {
                throw new InvalidOperationException("Model manifest missing non-empty model_id.");
            }

            ResolveOnnxArtifactFileName(manifestRoot);

            string expectedSamplesSha = contractEl.GetProperty("samples_sha256").GetString();
            if (!string.Equals(expectedSamplesSha, actualSamplesSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"samples.v1.json SHA mismatch: expected={expectedSamplesSha}, actual={actualSamplesSha}");
            }

            string expectedRefSha = manifestRoot.GetProperty("reference_outputs").GetProperty("sha256").GetString();
            if (!string.Equals(expectedRefSha, actualRefSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"reference_outputs.v1.json SHA mismatch: expected={expectedRefSha}, actual={actualRefSha}");
            }

            string expectedOnnxSha = manifestRoot.GetProperty("onnx_artifact").GetProperty("sha256").GetString();
            string refModelId = refRoot.GetProperty("model_id").GetString();
            string refModelSha = refRoot.GetProperty("model_sha256").GetString();
            string refSamplesSha = refRoot.GetProperty("samples_sha256").GetString();
            if (!string.Equals(refModelId, modelId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Reference model_id mismatch: manifest={modelId}, reference={refModelId}");
            }
            if (!string.Equals(refModelSha, expectedOnnxSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Reference model_sha256 mismatch: manifest={expectedOnnxSha}, reference={refModelSha}");
            }
            if (!string.Equals(refSamplesSha, actualSamplesSha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Reference samples_sha256 mismatch: samples={actualSamplesSha}, reference={refSamplesSha}");
            }

            int sampleCount = samplesRoot.GetProperty("samples").EnumerateArray().Count;
            int refSampleCount = refRoot.GetProperty("samples").EnumerateArray().Count;
            if (refSampleCount != sampleCount)
            {
                throw new InvalidOperationException($"Reference sample count mismatch: samples={sampleCount}, reference={refSampleCount}");
            }
            if (refRoot.TryGetProperty("sample_count", out JsonNode declaredCountEl) && !declaredCountEl.IsNull &&
                declaredCountEl.GetInt32() != sampleCount)
            {
                throw new InvalidOperationException($"Reference declared sample_count mismatch: declared={declaredCountEl.GetInt32()}, samples={sampleCount}");
            }
        }

        internal static void VerifyOnnxBytesAgainstManifest(byte[] onnxBytes, JsonNode manifestRoot)
        {
            if (onnxBytes == null) throw new ArgumentNullException(nameof(onnxBytes));
            JsonNode onnxArtifactEl = manifestRoot.GetProperty("onnx_artifact");
            if (onnxArtifactEl.TryGetProperty("size_bytes", out JsonNode sizeEl) && !sizeEl.IsNull)
            {
                long expectedSize = sizeEl.GetInt64();
                if (onnxBytes.LongLength != expectedSize)
                {
                    throw new InvalidOperationException(
                        $"ONNX artifact byte length mismatch: expected={expectedSize}, actual={onnxBytes.LongLength}");
                }
            }
            string expectedSha = onnxArtifactEl.GetProperty("sha256").GetString();
            VerifyOnnxSha(onnxBytes, expectedSha);
        }

        public static void RunManifestAndReferenceIdentityNegativeChecks()
        {
            byte[] dummyOnnx = new byte[] { 1, 2, 3, 4 };
            string dummyOnnxSha = Sha256Bytes(dummyOnnx);
            const string dummySamplesSha = "1111111111111111111111111111111111111111111111111111111111111111";
            const string dummyRefSha = "2222222222222222222222222222222222222222222222222222222222222222";

            string MakeManifest(
                string modelId = "mahjong-l1-bc-short-v1",
                string purpose = "l1_no_cheat_bc_short_train_cpu",
                string onnxFile = "mahjong_l1_bc_v1.onnx",
                long onnxBytes = 4,
                string onnxSha = null,
                string samplesSha = dummySamplesSha,
                string refSha = dummyRefSha,
                int layoutVer = 1,
                string rulesetBlock = ",\"ruleset_version\":\"v5-riichi-standard-1\",\"ruleset_version_number\":1")
            {
                onnxSha ??= dummyOnnxSha;
                return "{" +
                    $"\"model_id\":{M205SentisJson.EscapeString(modelId)}," +
                    $"\"purpose\":{M205SentisJson.EscapeString(purpose)}," +
                    "\"contract\":{" +
                        "\"schema_version\":\"ai-tensor-contract-v1\"," +
                        $"\"layout_version\":{layoutVer},\"feature_version\":1,\"capability_contract_version\":1," +
                        $"\"samples_sha256\":{M205SentisJson.EscapeString(samplesSha)}" + rulesetBlock +
                    "}," +
                    "\"onnx_artifact\":{" +
                        $"\"file\":{M205SentisJson.EscapeString(onnxFile)}," +
                        $"\"size_bytes\":{onnxBytes}," +
                        $"\"sha256\":{M205SentisJson.EscapeString(onnxSha)}" +
                    "}," +
                    "\"reference_outputs\":{" +
                        $"\"sha256\":{M205SentisJson.EscapeString(refSha)}" +
                    "}" +
                "}";
            }

            string MakeRef(
                string modelId = "mahjong-l1-bc-short-v1",
                string modelSha = null,
                string samplesSha = dummySamplesSha,
                int sampleCount = 1)
            {
                modelSha ??= dummyOnnxSha;
                return "{" +
                    $"\"model_id\":{M205SentisJson.EscapeString(modelId)}," +
                    $"\"model_sha256\":{M205SentisJson.EscapeString(modelSha)}," +
                    $"\"samples_sha256\":{M205SentisJson.EscapeString(samplesSha)}," +
                    $"\"sample_count\":{sampleCount}," +
                    "\"samples\":[{}]" +
                "}";
            }

            JsonNode samples = M205SentisJson.Parse("{\"samples\":[{}]}");
            JsonNode validManifest = M205SentisJson.Parse(MakeManifest());
            JsonNode validRef = M205SentisJson.Parse(MakeRef());
            ValidateManifestAndReferenceIdentities(validManifest, samples, validRef, dummySamplesSha, dummyRefSha);
            VerifyOnnxBytesAgainstManifest(dummyOnnx, validManifest);

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                validManifest, samples, M205SentisJson.Parse(MakeRef(modelId: "mahjong-preflight-small-fp32-v1")), dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject reference model_id mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                validManifest, samples, M205SentisJson.Parse(MakeRef(modelSha: "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")), dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject reference model_sha256 mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                validManifest, samples, M205SentisJson.Parse(MakeRef(samplesSha: "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb")), dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject reference samples_sha256 mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                validManifest, samples, validRef, dummySamplesSha, "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc")))
                throw new InvalidOperationException("Failed to reject reference_outputs.v1.json SHA mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                M205SentisJson.Parse(MakeManifest(layoutVer: 2)), samples, validRef, dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject contract layout_version mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                M205SentisJson.Parse(MakeManifest(rulesetBlock: ",\"ruleset_version\":\"v5-riichi-standard-2\",\"ruleset_version_number\":2")),
                samples, validRef, dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject ruleset version mismatch.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                M205SentisJson.Parse(MakeManifest(rulesetBlock: string.Empty)),
                samples, validRef, dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject missing ruleset on non-legacy trained manifest.");

            if (!AssertThrowsInvalidOp(() => ValidateManifestAndReferenceIdentities(
                M205SentisJson.Parse(MakeManifest(onnxFile: "../evil.onnx")),
                samples, validRef, dummySamplesSha, dummyRefSha)))
                throw new InvalidOperationException("Failed to reject unsafe onnx_artifact.file path.");

            if (!AssertThrowsInvalidOp(() => VerifyOnnxBytesAgainstManifest(new byte[] { 1, 2, 3 }, validManifest)))
                throw new InvalidOperationException("Failed to reject ONNX byte size mismatch.");

            if (!AssertThrowsInvalidOp(() => VerifyOnnxBytesAgainstManifest(new byte[] { 1, 2, 3, 9 }, validManifest)))
                throw new InvalidOperationException("Failed to reject ONNX byte SHA mismatch.");
        }

        internal static void VerifyOnnxSha(byte[] bytes, string expectedSha)
        {
            string actualSha = Sha256Bytes(bytes);
            if (!string.Equals(expectedSha, actualSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"ONNX artifact SHA mismatch: expected={expectedSha}, actual={actualSha}");
        }

        private static string Sha256Bytes(byte[] bytes)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2", CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
    }
}
