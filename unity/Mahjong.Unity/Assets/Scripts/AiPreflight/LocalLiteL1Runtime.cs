#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.LocalHost;
using Unity.InferenceEngine;
using UnityEngine;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class LocalLiteL1TrustedBinding
    {
        public string SchemaVersion { get; set; } = "local-lite-l1-build-binding-v1";
        public bool L1Included { get; set; } = true;
        public string ResourceDirectory { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public string ContractManifestSha256 { get; set; } = string.Empty;
        public string OnnxFileName { get; set; } = string.Empty;
        public long OnnxSizeBytes { get; set; }
        public string OnnxSha256 { get; set; } = string.Empty;
        public string ManifestSha256 { get; set; } = string.Empty;
        public string CompiledModelFingerprintSha256 { get; set; } = string.Empty;
    }

    public sealed class LocalLiteL1Config
    {
        public bool Enabled { get; set; }
        public string ResourceDirectory { get; set; } = "LocalLiteL1";
        public string? ExpectedModelVersion { get; set; }
        public double MaxSoftBudgetMs { get; set; } = 30.0;
        public double SubmitReserveMs { get; set; } = 22.0;
        public long MinRemainingMsForInference { get; set; } = 15L;
        public long SlotAcquireWaitMs { get; set; } = 2L;
        public bool AllowFaultInjection { get; set; }
        public int InjectTimeoutCount { get; set; }
        public int InjectTimeoutDelayMs { get; set; }
        public string BackendPreference { get; set; } = string.Empty;
        public bool RequireTrustedBinding { get; set; }
        public LocalLiteL1TrustedBinding? TrustedBindingOverride { get; set; }
        public string? StreamingAssetsRootOverrideForTest { get; set; }
    }

    public sealed class LocalLiteL1SeatBindingInfo
    {
        public int Seat { get; set; }
        public string ProfileId { get; set; } = string.Empty;
        public string RequestedStrategyId { get; set; } = string.Empty;
        public string EffectiveStrategyId { get; set; } = string.Empty;
        public string ModelVersion { get; set; } = string.Empty;
        public string FallbackStrategyId { get; set; } = string.Empty;
        public bool UsesModelInference { get; set; }
        public bool IsDegradedFallback { get; set; }
        public string FallbackReason { get; set; } = string.Empty;
        public bool CheatsEnabled { get; set; }
    }

    public sealed class LocalLiteL1LatencyPercentiles
    {
        public int Count { get; set; }
        public double MinMs { get; set; }
        public double P50Ms { get; set; }
        public double P95Ms { get; set; }
        public double P99Ms { get; set; }
        public double MeanMs { get; set; }
        public double MaxMs { get; set; }
    }

    public sealed class LocalLiteL1TimingSample
    {
        public string RoundId { get; set; } = string.Empty;
        public int Seat { get; set; }
        public string Phase { get; set; } = string.Empty;
        public long StateVersion { get; set; }
        public string DecisionId { get; set; } = string.Empty;
        public string RequestId { get; set; } = string.Empty;
        public string PolicyKind { get; set; } = string.Empty;
        public bool IsFallback { get; set; }
        public bool IsSoftTimeout { get; set; }
        public bool IsAuthoritativeTimeout { get; set; }
        public string ReasonCode { get; set; } = string.Empty;
        public bool AuthoritativeAccepted { get; set; }
        public string ReceiptStatus { get; set; } = string.Empty;
        public double TableActorCaptureMs { get; set; }
        public double FrozenToSelectedCandidateMs { get; set; }
        public double SchedulerEvaluateMs { get; set; }
        public double EncodeMs { get; set; }
        public double InferenceRunMs { get; set; }
        public double SentisExecuteWithUploadReadbackMs { get; set; }
        public double SyncDispatchWaitMs { get; set; }
        public double DecodeAndResolveMs { get; set; }
        public double PreSubmitPersistMs { get; set; }
        public double RevalidateMs { get; set; }
        public double AuthoritativeSubmitMs { get; set; }
        public double PostSubmitPersistMs { get; set; }
        public double TotalWindowWallMs { get; set; }
        public bool HasEffectiveDeadline { get; set; }
        public long? EffectiveDeadlineMillis { get; set; }
        public long? SubmitStartClockMs { get; set; }
        public long? SubmitCompleteClockMs { get; set; }
        public long? CommitDeadlineMarginMs { get; set; }
        public long? AcceptDeadlineMarginMs { get; set; }
        public bool SubmittedToActor { get; set; }
        public bool PreSubmitInvalidated { get; set; }
    }

    public sealed class LocalLiteL1ConservationSnapshot
    {
        public string RoomId { get; set; } = string.Empty;
        public string RoundId { get; set; } = string.Empty;
        public bool Finished { get; set; }
        public string Phase { get; set; } = string.Empty;
        public long StateVersion { get; set; }
        public string OutcomeCode { get; set; } = string.Empty;
        public int WallAssignedCount { get; set; }
        public bool WallConserved { get; set; }
        public int RecoveryTileCount { get; set; }
        public int RecoveryUniqueTileCount { get; set; }
        public long TotalPointsWithRiichiSticks { get; set; }
        public long[] FinalScores { get; set; } = Array.Empty<long>();
        public int RemainingRiichiSticks { get; set; }
        public int CheatUsageCount { get; set; }
        public bool Passed { get; set; }
        public string Error { get; set; } = string.Empty;
    }

    public sealed class LocalLiteL1RoomDiagnosticsSnapshot
    {
        public bool L1Enabled { get; set; }
        public bool L1Loaded { get; set; }
        public string L1Status { get; set; } = "DISABLED";
        public string L1FallbackReason { get; set; } = string.Empty;
        public string L1Detail { get; set; } = string.Empty;
        public string ResourceDirectory { get; set; } = string.Empty;
        public string ModelId { get; set; } = string.Empty;
        public string ModelPurpose { get; set; } = string.Empty;
        public string OnnxFileName { get; set; } = string.Empty;
        public long OnnxBytes { get; set; }
        public string OnnxSha256 { get; set; } = string.Empty;
        public string ManifestSha256 { get; set; } = string.Empty;
        public string CompiledModelFingerprintSha256 { get; set; } = string.Empty;
        public bool TrustedBindingVerified { get; set; }
        public string Backend { get; set; } = string.Empty;
        public double ColdManifestLoadAndVerifyMs { get; set; }
        public double ColdModelAssetResourcesLoadMs { get; set; }
        public double ColdOnnxBytesVerifyMs { get; set; }
        public double ColdModelLoadMs { get; set; }
        public double ColdWorkerCreateMs { get; set; }
        public double ColdTotalMs { get; set; }
        public double Warmup5SamplesMs { get; set; }
        public bool SessionDisposed { get; set; }
        public long SchedulerTotalRequests { get; set; }
        public long SchedulerModelSucceededCount { get; set; }
        public long SchedulerSoftTimeoutCount { get; set; }
        public long SchedulerLateResultDiscardedCount { get; set; }
        public long SchedulerInvalidatedResultDiscardedCount { get; set; }
        public long SchedulerAuthoritativeDeadlineReachedCount { get; set; }
        public long SchedulerStaleWindowRejectedCount { get; set; }
        public long SchedulerEncodingFallbackCount { get; set; }
        public long SchedulerBackendErrorFallbackCount { get; set; }
        public long SchedulerInvalidOutputFallbackCount { get; set; }
        public long SchedulerBudgetSkippedCount { get; set; }
        public long SchedulerCircuitBreakerTripsCount { get; set; }
        public int SchedulerCancelledPendingExitSlotCount { get; set; }
        public long FaultInjectedLateCompletionsObserved { get; set; }
        public int TelemetryWindowCount { get; set; }
        public int TelemetryModelSelectedCount { get; set; }
        public int TelemetryModelAuthoritativeAcceptedCount { get; set; }
        public int TelemetryFallbackCount { get; set; }
        public int TelemetryFallbackAcceptedCount { get; set; }
        public int TelemetryBasicCount { get; set; }
        public int TelemetryBasicAcceptedCount { get; set; }
        public int TelemetryRejectedCount { get; set; }
        public int TelemetryStrategyFallbackEvents { get; set; }
        public int TelemetryTickTimeoutDefaults { get; set; }
        public List<LocalLiteL1SeatBindingInfo> SeatBindings { get; set; } = new List<LocalLiteL1SeatBindingInfo>();
        public LocalLiteL1LatencyPercentiles FrozenToCandidateModelStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles SentisExecuteWithUploadReadbackStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles SyncDispatchWaitStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles EncodeStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles DecodeStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles TableActorCaptureStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles PreSubmitPersistStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles RevalidateStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles AuthoritativeSubmitStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles PostSubmitPersistStats { get; set; } = new LocalLiteL1LatencyPercentiles();
        public LocalLiteL1LatencyPercentiles TotalWindowWallStats { get; set; } = new LocalLiteL1LatencyPercentiles();
    }

    public sealed class LocalLiteL1LoadResult : IDisposable
    {
        private readonly ITimedModelInferenceSession? _timedSession;
        private readonly FaultInjectingTimeoutSession? _faultWrapper;
        private readonly IModelInferenceSession? _session;
        private readonly LocalLiteL1Config _config;
        private int _disposed;

        internal LocalLiteL1LoadResult(
            LocalLiteL1Config config,
            bool loaded,
            string status,
            string fallbackReason,
            string detail,
            ITimedModelInferenceSession? timedSession,
            FaultInjectingTimeoutSession? faultWrapper,
            IModelInferenceSession? session)
        {
            _config = config;
            Loaded = loaded;
            Status = status;
            FallbackReason = fallbackReason;
            Detail = detail;
            _timedSession = timedSession;
            _faultWrapper = faultWrapper;
            _session = session;
        }

        public bool Enabled => _config.Enabled;
        public bool Loaded { get; }
        public string Status { get; }
        public string FallbackReason { get; }
        public string Detail { get; }
        public string ResourceDirectory { get; internal set; } = string.Empty;
        public string ModelId { get; internal set; } = string.Empty;
        public string ModelPurpose { get; internal set; } = string.Empty;
        public string OnnxFileName { get; internal set; } = string.Empty;
        public long OnnxBytes { get; internal set; }
        public string OnnxSha256 { get; internal set; } = string.Empty;
        public string ManifestSha256 { get; internal set; } = string.Empty;
        public string CompiledModelFingerprintSha256 { get; internal set; } = string.Empty;
        public bool TrustedBindingVerified { get; internal set; }
        public string BackendName { get; internal set; } = "Unity.InferenceEngine (Sentis 2.4.1) BackendType.CPU";
        public double ColdManifestLoadAndVerifyMs { get; internal set; }
        public double ColdModelAssetResourcesLoadMs { get; internal set; }
        public double ColdOnnxBytesVerifyMs { get; internal set; }
        public double ColdModelLoadMs { get; internal set; }
        public double ColdWorkerCreateMs { get; internal set; }
        public double ColdTotalMs { get; internal set; }
        public double Warmup5SamplesMs { get; internal set; }

        public bool IsSessionDisposed =>
            _timedSession == null
                ? Volatile.Read(ref _disposed) != 0
                : _timedSession.IsDisposed && _timedSession.AreNativeResourcesDisposed;

        public Task<bool> WaitForNativeDrainAsync(TimeSpan timeout)
        {
            if (IsSessionDisposed)
            {
                return Task.FromResult(true);
            }

            if (_timedSession is OrtModelInferenceSession ortSession)
            {
                return ortSession.WaitForNativeDrainAsync(timeout);
            }

            return Task.FromResult(IsSessionDisposed);
        }

        internal ITimedModelInferenceSession? TimedSession => _timedSession;
        internal SentisModelInferenceSession? SentisSession => _timedSession as SentisModelInferenceSession;
        internal OrtModelInferenceSession? OrtSession => _timedSession as OrtModelInferenceSession;
        internal FaultInjectingTimeoutSession? FaultWrapper => _faultWrapper;

        public void ConfigureHostOptions(
            LocalTableHostOptions hostOptions,
            LocalLiteL1TelemetryCollector? collector = null,
            ulong? seed = null)
        {
            if (hostOptions == null) throw new ArgumentNullException(nameof(hostOptions));

            hostOptions.Ai.AllowCheats = false;
            hostOptions.Ai.FallbackProfileId = LocalAiProfiles.Basic;
            if (seed.HasValue)
            {
                hostOptions.Ai.Seed = seed.Value;
            }

            if (collector != null)
            {
                collector.AttachTimedSession(_timedSession);
                hostOptions.AiDecisionObserver = collector;
                hostOptions.AiTimingObserver = collector;
            }

            if (!_config.Enabled)
            {
                hostOptions.Ai.ProfileId = LocalAiProfiles.Basic;
                hostOptions.Ai.ModelSession = null;
                hostOptions.Ai.ModelVersion = null;
                hostOptions.Ai.DegradedFallbackReason = null;
                return;
            }

            ulong baseSeed = hostOptions.Ai.Seed;
            var noCheat = new AiCheatPolicy(enabled: false);
            hostOptions.Ai.TakeoverProfile = CharacterAiProfile.CreateTakeoverDefault();

            if (Loaded && _session != null)
            {
                hostOptions.Ai.ProfileId = LocalAiProfiles.ModelInference;
                hostOptions.Ai.ModelVersion = ModelId;
                hostOptions.Ai.DegradedFallbackReason = null;
                hostOptions.Ai.ModelSession = _session;
                hostOptions.Ai.InferenceScheduler = new AiInferenceSchedulerOptions
                {
                    MaxConcurrentWorkers = 1,
                    MaxSoftBudgetMs = _config.MaxSoftBudgetMs,
                    MinRemainingMsForInference = _config.MinRemainingMsForInference,
                    SubmitReserveMs = _config.SubmitReserveMs,
                    SlotAcquireWaitMs = _config.SlotAcquireWaitMs,
                    ConsecutiveSoftTimeoutsToBreak = 3,
                    ShutdownWaitTimeoutMs = 500
                };

                var seats = new CharacterAiProfile[4];
                for (int s = 0; s < 4; s++)
                {
                    seats[s] = CharacterAiProfile.CreateModel(
                        profileId: "local-lite-l1-seat" + s.ToString(CultureInfo.InvariantCulture),
                        style: CharacterStyle.Neutral,
                        cheatPolicy: noCheat,
                        modelVersion: ModelId,
                        fallbackStrategyId: LocalAiProfiles.Basic,
                        seed: baseSeed + (ulong)(s + 1));
                }
                hostOptions.Ai.SeatProfiles = seats;
            }
            else
            {
                hostOptions.Ai.ProfileId = LocalAiProfiles.ModelInference;
                hostOptions.Ai.ModelVersion = _config.ExpectedModelVersion;
                hostOptions.Ai.DegradedFallbackReason = string.IsNullOrWhiteSpace(FallbackReason)
                    ? "MODEL_SESSION_UNAVAILABLE"
                    : FallbackReason;
                hostOptions.Ai.ModelSession = null;

                var seats = new CharacterAiProfile[4];
                for (int s = 0; s < 4; s++)
                {
                    seats[s] = CharacterAiProfile.CreateModel(
                        profileId: "local-lite-l1-seat" + s.ToString(CultureInfo.InvariantCulture),
                        style: CharacterStyle.Neutral,
                        cheatPolicy: noCheat,
                        modelVersion: _config.ExpectedModelVersion,
                        fallbackStrategyId: LocalAiProfiles.Basic,
                        seed: baseSeed + (ulong)(s + 1));
                }
                hostOptions.Ai.SeatProfiles = seats;
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _timedSession?.Dispose();
        }
    }

    internal sealed class FaultInjectingTimeoutSession : IModelInferenceSession
    {
        private readonly IModelInferenceSession _inner;
        private readonly int _injectCount;
        private readonly int _delayMs;
        private int _calls;
        private long _lateCompletionsObserved;

        public FaultInjectingTimeoutSession(IModelInferenceSession inner, int injectCount, int delayMs)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            _injectCount = injectCount;
            _delayMs = Math.Max(1, delayMs);
        }

        public string ModelVersion => _inner.ModelVersion;
        public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
        public long LateCompletionsObserved => Interlocked.Read(ref _lateCompletionsObserved);

        public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

        public async Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _calls);
            if (idx <= _injectCount)
            {
                int firstLegal = -1;
                for (int i = 0; i < buffers.LegalActionMask.Length; i++)
                {
                    if (buffers.LegalActionMask[i] == 1.0f)
                    {
                        firstLegal = i;
                        break;
                    }
                }

                // Deliberately ignore cancellationToken to exercise late backend exit and
                // CancelledPendingExit slot reclamation without unauthorized submission.
                await Task.Delay(_delayMs).ConfigureAwait(false);
                if ((cancelHandle != null && cancelHandle.IsTerminationRequested) || cancellationToken.IsCancellationRequested)
                {
                    Interlocked.Increment(ref _lateCompletionsObserved);
                }

                return firstLegal >= 0
                    ? ModelInferenceOutcome.FromSelectedSlot(firstLegal)
                    : ModelInferenceOutcome.Cancelled("INJECTED_TIMEOUT_NO_SLOT");
            }

            return await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
        }
    }

    public sealed class LocalLiteL1TelemetryCollector : ILocalAiDecisionObserver, ILocalAiTimingObserver
    {
        private readonly object _gate = new object();
        private readonly List<LocalLiteL1TimingSample> _timings = new List<LocalLiteL1TimingSample>();
        private readonly List<LocalAiDecisionRecord> _decisions = new List<LocalAiDecisionRecord>();
        private ITimedModelInferenceSession? _timedSession;

        internal void AttachTimedSession(ITimedModelInferenceSession? session)
        {
            lock (_gate)
            {
                _timedSession = session;
            }
        }

        internal void AttachSentisSession(SentisModelInferenceSession? session) => AttachTimedSession(session);

        public void OnDecision(LocalAiDecisionRecord record)
        {
            if (record == null) return;
            lock (_gate)
            {
                _decisions.Add(record);
            }
        }

        public void OnWindowTimed(LocalAiWindowTimingRecord record)
        {
            if (record == null) return;
            double execMs = 0.0;
            double dispatchWaitMs = 0.0;
            lock (_gate)
            {
                if (_timedSession != null && string.Equals(record.PolicyKind, "model", StringComparison.Ordinal))
                {
                    execMs = _timedSession.LastExecuteWithUploadReadbackMs;
                    dispatchWaitMs = _timedSession.LastDispatchWaitMs;
                }

                _timings.Add(new LocalLiteL1TimingSample
                {
                    RoundId = record.RoundId,
                    Seat = record.Seat,
                    Phase = record.Phase,
                    StateVersion = record.StateVersion,
                    DecisionId = record.DecisionId,
                    RequestId = record.RequestId,
                    PolicyKind = record.PolicyKind,
                    IsFallback = record.IsFallback,
                    IsSoftTimeout = record.IsSoftTimeout,
                    IsAuthoritativeTimeout = record.IsAuthoritativeTimeout,
                    ReasonCode = record.ReasonCode,
                    AuthoritativeAccepted = record.AuthoritativeAccepted,
                    ReceiptStatus = record.ReceiptStatus,
                    TableActorCaptureMs = record.TableActorCaptureMs,
                    FrozenToSelectedCandidateMs = record.FrozenToSelectedCandidateMs,
                    SchedulerEvaluateMs = record.SchedulerEvaluateMs,
                    EncodeMs = record.EncodeMs,
                    InferenceRunMs = record.InferenceRunMs,
                    SentisExecuteWithUploadReadbackMs = execMs,
                    SyncDispatchWaitMs = dispatchWaitMs,
                    DecodeAndResolveMs = record.DecodeAndResolveMs,
                    PreSubmitPersistMs = record.PreSubmitPersistMs,
                    RevalidateMs = record.RevalidateMs,
                    AuthoritativeSubmitMs = record.AuthoritativeSubmitMs,
                    PostSubmitPersistMs = record.PostSubmitPersistMs,
                    TotalWindowWallMs = record.TotalWindowWallMs,
                    HasEffectiveDeadline = record.HasEffectiveDeadline,
                    EffectiveDeadlineMillis = record.EffectiveDeadlineMillis,
                    SubmitStartClockMs = record.SubmitStartClockMs,
                    SubmitCompleteClockMs = record.SubmitCompleteClockMs,
                    CommitDeadlineMarginMs = record.CommitDeadlineMarginMs,
                    AcceptDeadlineMarginMs = record.AcceptDeadlineMarginMs,
                    SubmittedToActor = record.SubmittedToActor,
                    PreSubmitInvalidated = !record.SubmittedToActor && !record.AuthoritativeAccepted
                });
            }
        }

        public LocalLiteL1TimingSample[] SnapshotTimings()
        {
            lock (_gate)
            {
                return _timings.ToArray();
            }
        }

        public LocalAiDecisionRecord[] SnapshotDecisions()
        {
            lock (_gate)
            {
                return _decisions.ToArray();
            }
        }
    }

    public static class LocalLiteL1Runtime
    {
        public static LocalLiteL1TelemetryCollector CreateTelemetryCollector() =>
            new LocalLiteL1TelemetryCollector();

        public static LocalLiteL1LoadResult LoadAndWarmup(LocalLiteL1Config config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            string rawDir = string.IsNullOrWhiteSpace(config.ResourceDirectory)
                ? "LocalLiteL1"
                : config.ResourceDirectory;

            if (!config.Enabled)
            {
                return new LocalLiteL1LoadResult(
                    config,
                    loaded: false,
                    status: "DISABLED",
                    fallbackReason: string.Empty,
                    detail: "L1 inference disabled by explicit configuration; Basic AI active.",
                    timedSession: null,
                    faultWrapper: null,
                    session: null)
                {
                    ResourceDirectory = rawDir
                };
            }

            string? normalizedDir = M205PreflightArgParser.ValidateRelativeResourceDirectory(rawDir, out string? dirErr);
            if (dirErr != null || string.IsNullOrWhiteSpace(normalizedDir))
            {
                return Degraded(config, rawDir, "INVALID_RESOURCE_DIR", dirErr ?? "Invalid resource directory.");
            }

            LocalLiteL1TrustedBinding? trusted = config.TrustedBindingOverride;
            if (trusted == null && config.RequireTrustedBinding)
            {
                if (!TryLoadEmbeddedBuildBinding(out trusted, out string bindReason, out string bindDetail))
                {
                    return Degraded(config, normalizedDir!, bindReason, bindDetail);
                }
            }

            if (trusted != null && !string.Equals(normalizedDir, trusted.ResourceDirectory, StringComparison.Ordinal))
            {
                return Degraded(
                    config,
                    normalizedDir!,
                    "TRUSTED_RESOURCE_DIR_MISMATCH",
                    $"Requested resource dir '{normalizedDir}' does not match trusted binding '{trusted.ResourceDirectory}'.");
            }

            string streamingRoot = !string.IsNullOrWhiteSpace(config.StreamingAssetsRootOverrideForTest)
                ? config.StreamingAssetsRootOverrideForTest!
                : Application.streamingAssetsPath;

            long tManifest0 = Stopwatch.GetTimestamp();
            string manifestPath = Path.Combine(
                streamingRoot,
                normalizedDir!.Replace('/', Path.DirectorySeparatorChar),
                "model_manifest.v1.json");
            byte[] manifestBytes;
            if (File.Exists(manifestPath))
            {
                try
                {
                    manifestBytes = File.ReadAllBytes(manifestPath);
                }
                catch (Exception ex)
                {
                    return Degraded(config, normalizedDir, "MANIFEST_READ_FAILED", ex.GetType().Name + ": " + ex.Message);
                }
            }
#if UNITY_EDITOR
            else if (string.IsNullOrWhiteSpace(config.StreamingAssetsRootOverrideForTest))
            {
                TextAsset? resManifest = Resources.Load<TextAsset>(normalizedDir + "/model_manifest.v1");
                if (resManifest == null)
                {
                    return Degraded(config, normalizedDir, "MANIFEST_MISSING", "Missing model_manifest.v1.json at " + manifestPath);
                }
                manifestBytes = resManifest.bytes;
            }
#endif
            else
            {
                return Degraded(config, normalizedDir, "MANIFEST_MISSING", "Missing model_manifest.v1.json at " + manifestPath);
            }

            string manifestSha = Sha256Hex(manifestBytes);
            JsonNode manifestRoot;
            try
            {
                manifestRoot = M205SentisJson.Parse(Encoding.UTF8.GetString(manifestBytes));
            }
            catch (Exception ex)
            {
                return Degraded(config, normalizedDir, "MANIFEST_INVALID", "Failed to parse manifest JSON: " + ex.Message);
            }

            if (!TryValidateManifest(manifestRoot, config.ExpectedModelVersion, out string failReason, out string failDetail,
                    out string modelId, out string modelPurpose, out string contractManifestSha, out string onnxFileName, out long? expectedOnnxBytes, out string expectedOnnxSha))
            {
                return Degraded(config, normalizedDir, failReason, failDetail, manifestSha: manifestSha);
            }

            if (trusted != null)
            {
                if (!string.Equals(modelId, trusted.ModelId, StringComparison.Ordinal))
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "MODEL_VERSION_MISMATCH",
                        $"Manifest model_id '{modelId}' does not match trusted binding '{trusted.ModelId}'.",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }

                if (!string.IsNullOrWhiteSpace(trusted.ContractManifestSha256) &&
                    !string.Equals(contractManifestSha, trusted.ContractManifestSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "CONTRACT_VERSION_INCOMPATIBLE",
                        $"Manifest contract_manifest_sha256 '{contractManifestSha}' does not match trusted binding '{trusted.ContractManifestSha256}'.",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }

                if (!string.IsNullOrWhiteSpace(trusted.ManifestSha256) &&
                    !string.Equals(manifestSha, trusted.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "TRUSTED_MANIFEST_HASH_MISMATCH",
                        $"Manifest SHA-256 '{manifestSha}' does not match trusted binding '{trusted.ManifestSha256}'.",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }

                if (!string.IsNullOrWhiteSpace(trusted.OnnxFileName) &&
                    !string.Equals(onnxFileName, trusted.OnnxFileName, StringComparison.Ordinal))
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "ONNX_ARTIFACT_MISMATCH",
                        $"Manifest onnx_artifact.file '{onnxFileName}' does not match trusted binding '{trusted.OnnxFileName}'.",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }
            }
            double manifestVerifyMs = ElapsedMs(tManifest0);

            string onnxStem = Path.GetFileNameWithoutExtension(onnxFileName);
            long tRes0 = Stopwatch.GetTimestamp();
            ModelAsset? modelAsset = Resources.Load<ModelAsset>(normalizedDir + "/" + onnxStem);
            double resLoadMs = ElapsedMs(tRes0);
            if (modelAsset == null)
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "MODEL_MISSING",
                    $"Missing Sentis ModelAsset at Resources/{normalizedDir}/{onnxStem}",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            long tVerify0 = Stopwatch.GetTimestamp();
            string onnxPath = Path.Combine(
                streamingRoot,
                normalizedDir.Replace('/', Path.DirectorySeparatorChar),
                onnxFileName);
            byte[] onnxBytes;
            if (File.Exists(onnxPath))
            {
                try
                {
                    onnxBytes = File.ReadAllBytes(onnxPath);
                }
                catch (Exception ex)
                {
                    return Degraded(config, normalizedDir, "ONNX_READ_FAILED", ex.GetType().Name + ": " + ex.Message, modelId: modelId, onnxFile: onnxFileName, manifestSha: manifestSha);
                }
            }
#if UNITY_EDITOR
            else if (string.IsNullOrWhiteSpace(config.StreamingAssetsRootOverrideForTest))
            {
                try
                {
                    string editorSource = M205SentisPreflightRunner.GetEditorOnnxSourcePath(modelAsset);
                    onnxBytes = File.ReadAllBytes(editorSource);
                }
                catch (Exception ex)
                {
                    return Degraded(config, normalizedDir, "ONNX_ARTIFACT_MISSING", ex.GetType().Name + ": " + ex.Message, modelId: modelId, onnxFile: onnxFileName, manifestSha: manifestSha);
                }
            }
#endif
            else
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "ONNX_ARTIFACT_MISSING",
                    "Missing packaged ONNX bytes at " + onnxPath,
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            if (expectedOnnxBytes.HasValue && onnxBytes.LongLength != expectedOnnxBytes.Value)
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "ONNX_SIZE_MISMATCH",
                    $"ONNX size mismatch: expected={expectedOnnxBytes.Value}, actual={onnxBytes.LongLength}",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            if (trusted != null && trusted.OnnxSizeBytes > 0 && onnxBytes.LongLength != trusted.OnnxSizeBytes)
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "ONNX_SIZE_MISMATCH",
                    $"ONNX size mismatch against trusted binding: expected={trusted.OnnxSizeBytes}, actual={onnxBytes.LongLength}",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            string actualOnnxSha = Sha256Hex(onnxBytes);
            if (!string.Equals(actualOnnxSha, expectedOnnxSha, StringComparison.OrdinalIgnoreCase))
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "ONNX_HASH_MISMATCH",
                    $"ONNX SHA-256 mismatch: expected={expectedOnnxSha}, actual={actualOnnxSha}",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            if (trusted != null &&
                !string.IsNullOrWhiteSpace(trusted.OnnxSha256) &&
                !string.Equals(actualOnnxSha, trusted.OnnxSha256, StringComparison.OrdinalIgnoreCase))
            {
                return Degraded(
                    config,
                    normalizedDir,
                    "ONNX_HASH_MISMATCH",
                    $"ONNX SHA-256 mismatch against trusted binding: expected={trusted.OnnxSha256}, actual={actualOnnxSha}",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }
            double onnxVerifyMs = ElapsedMs(tVerify0);

            string normalizedBackend = NormalizeBackendPreference(config.BackendPreference);
            bool useOrt = string.Equals(normalizedBackend, "ort", StringComparison.Ordinal) ||
                          (string.Equals(normalizedBackend, "auto", StringComparison.Ordinal) &&
                           OrtModelInferenceSession.IsNativeSupportedOnCurrentPlatform());

            string? preCheckFingerprint = null;
            if (trusted != null && !string.IsNullOrWhiteSpace(trusted.CompiledModelFingerprintSha256))
            {
                try
                {
                    preCheckFingerprint = SentisModelInferenceSession.ComputeModelFingerprint(modelAsset);
                }
                catch (Exception ex)
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "COMPILED_MODEL_MISMATCH",
                        $"Failed to compute compiled Sentis ModelAsset fingerprint: {ex.GetType().Name}: {ex.Message}",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }

                if (!string.Equals(preCheckFingerprint, trusted.CompiledModelFingerprintSha256, StringComparison.OrdinalIgnoreCase))
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "COMPILED_MODEL_MISMATCH",
                        $"Compiled Sentis ModelAsset fingerprint '{preCheckFingerprint}' does not match trusted binding '{trusted.CompiledModelFingerprintSha256}'.",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }
            }
            else if (useOrt)
            {
                try
                {
                    preCheckFingerprint = SentisModelInferenceSession.ComputeModelFingerprint(modelAsset);
                }
                catch (Exception ex)
                {
                    return Degraded(
                        config,
                        normalizedDir,
                        "COMPILED_MODEL_MISMATCH",
                        $"Failed to compute compiled Sentis ModelAsset fingerprint: {ex.GetType().Name}: {ex.Message}",
                        modelId: modelId,
                        onnxFile: onnxFileName,
                        manifestSha: manifestSha);
                }
            }

            ITimedModelInferenceSession? session = null;
            double modelLoadMs = 0.0;
            double workerCreateMs = 0.0;
            string backendLabel;
            string detailMessage;

            try
            {
                if (useOrt)
                {
                    long tOrt0 = Stopwatch.GetTimestamp();
                    var ortSession = new OrtModelInferenceSession(onnxBytes, modelId, preCheckFingerprint);
                    modelLoadMs = ElapsedMs(tOrt0);
                    workerCreateMs = 0.0;
                    backendLabel = $"Microsoft.ML.OnnxRuntime {ortSession.RuntimeVersion} CPUExecutionProvider (IntraOp=1)";
                    detailMessage = "ONNX Runtime CPU L1 model loaded off-main-thread, verified, and warmed up.";
                    session = ortSession;
                }
                else
                {
                    var sentisSession = new SentisModelInferenceSession(modelAsset, modelId);
                    modelLoadMs = sentisSession.Inspection.ModelLoadMs;
                    workerCreateMs = sentisSession.Inspection.WorkerCreateMs;
                    backendLabel = "Unity.InferenceEngine (Sentis 2.4.1) BackendType.CPU";
                    detailMessage = "Sentis CPU L1 model loaded, verified, and warmed up.";
                    session = sentisSession;
                }
            }
            catch (Exception ex)
            {
                session?.Dispose();
                return Degraded(
                    config,
                    normalizedDir,
                    "MODEL_LOAD_FAILED",
                    ex.GetType().Name + ": " + ex.Message,
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            if (trusted != null &&
                !string.IsNullOrWhiteSpace(trusted.CompiledModelFingerprintSha256) &&
                !string.Equals(session.ModelFingerprintSha256, trusted.CompiledModelFingerprintSha256, StringComparison.OrdinalIgnoreCase))
            {
                string actualFingerprint = session.ModelFingerprintSha256;
                session.Dispose();
                return Degraded(
                    config,
                    normalizedDir,
                    "COMPILED_MODEL_MISMATCH",
                    $"Compiled Sentis ModelAsset fingerprint '{actualFingerprint}' does not match trusted binding '{trusted.CompiledModelFingerprintSha256}'.",
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            double warmupMs;
            try
            {
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(AiFeatureEncoder).TypeHandle);
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(AiLogitDecoder).TypeHandle);
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(AiInferenceScheduler).TypeHandle);

                var warmupBuffers = new AiEncodedBuffers();
                warmupBuffers.LegalActionMask[0] = 1.0f;
                long tWarm0 = Stopwatch.GetTimestamp();
                for (int w = 0; w < 5; w++)
                {
                    warmupBuffers.ClearOutputs();
                    using IModelInferenceCancelHandle cancelHandle = session.CreateCancelHandle();
                    ModelInferenceOutcome outcome = session.RunAsync(warmupBuffers, cancelHandle, CancellationToken.None)
                        .GetAwaiter()
                        .GetResult();
                    if (outcome.Status != ModelInferenceStatus.Succeeded)
                    {
                        throw new InvalidOperationException("Warmup failed: " + outcome.ReasonCode);
                    }
                }
                warmupMs = ElapsedMs(tWarm0);
            }
            catch (Exception ex)
            {
                session.Dispose();
                return Degraded(
                    config,
                    normalizedDir,
                    "MODEL_WARMUP_FAILED",
                    ex.GetType().Name + ": " + ex.Message,
                    modelId: modelId,
                    onnxFile: onnxFileName,
                    manifestSha: manifestSha);
            }

            FaultInjectingTimeoutSession? faultWrapper = (config.AllowFaultInjection && config.InjectTimeoutCount > 0)
                ? new FaultInjectingTimeoutSession(session, config.InjectTimeoutCount, config.InjectTimeoutDelayMs)
                : null;
            IModelInferenceSession effectiveSession = faultWrapper != null ? (IModelInferenceSession)faultWrapper : session;

            return new LocalLiteL1LoadResult(
                config,
                loaded: true,
                status: "LOADED",
                fallbackReason: string.Empty,
                detail: detailMessage,
                timedSession: session,
                faultWrapper: faultWrapper,
                session: effectiveSession)
            {
                ResourceDirectory = normalizedDir,
                ModelId = modelId,
                ModelPurpose = modelPurpose,
                OnnxFileName = onnxFileName,
                OnnxBytes = onnxBytes.LongLength,
                OnnxSha256 = actualOnnxSha,
                ManifestSha256 = manifestSha,
                CompiledModelFingerprintSha256 = session.ModelFingerprintSha256,
                TrustedBindingVerified = trusted != null,
                BackendName = backendLabel,
                ColdManifestLoadAndVerifyMs = manifestVerifyMs,
                ColdModelAssetResourcesLoadMs = resLoadMs,
                ColdOnnxBytesVerifyMs = onnxVerifyMs,
                ColdModelLoadMs = modelLoadMs,
                ColdWorkerCreateMs = workerCreateMs,
                ColdTotalMs = resLoadMs + modelLoadMs + workerCreateMs,
                Warmup5SamplesMs = warmupMs
            };
        }

        public static LocalLiteL1RoomDiagnosticsSnapshot CaptureRoomDiagnostics(
            LocalTableRoom? room,
            LocalLiteL1LoadResult? l1Result,
            LocalLiteL1TelemetryCollector? collector)
        {
            var snap = new LocalLiteL1RoomDiagnosticsSnapshot();
            if (l1Result != null)
            {
                snap.L1Enabled = l1Result.Enabled;
                snap.L1Loaded = l1Result.Loaded;
                snap.L1Status = l1Result.Status;
                snap.L1FallbackReason = l1Result.FallbackReason;
                snap.L1Detail = l1Result.Detail;
                snap.ResourceDirectory = l1Result.ResourceDirectory;
                snap.ModelId = l1Result.ModelId;
                snap.ModelPurpose = l1Result.ModelPurpose;
                snap.OnnxFileName = l1Result.OnnxFileName;
                snap.OnnxBytes = l1Result.OnnxBytes;
                snap.OnnxSha256 = l1Result.OnnxSha256;
                snap.ManifestSha256 = l1Result.ManifestSha256;
                snap.CompiledModelFingerprintSha256 = l1Result.CompiledModelFingerprintSha256;
                snap.TrustedBindingVerified = l1Result.TrustedBindingVerified;
                snap.Backend = l1Result.BackendName;
                snap.ColdManifestLoadAndVerifyMs = l1Result.ColdManifestLoadAndVerifyMs;
                snap.ColdModelAssetResourcesLoadMs = l1Result.ColdModelAssetResourcesLoadMs;
                snap.ColdOnnxBytesVerifyMs = l1Result.ColdOnnxBytesVerifyMs;
                snap.ColdModelLoadMs = l1Result.ColdModelLoadMs;
                snap.ColdWorkerCreateMs = l1Result.ColdWorkerCreateMs;
                snap.ColdTotalMs = l1Result.ColdTotalMs;
                snap.Warmup5SamplesMs = l1Result.Warmup5SamplesMs;
                snap.SessionDisposed = l1Result.IsSessionDisposed;
                snap.FaultInjectedLateCompletionsObserved = l1Result.FaultWrapper?.LateCompletionsObserved ?? 0L;
            }

            if (room != null)
            {
                IReadOnlyList<LocalAiSeatBindingSnapshot> bindings = room.GetAiSeatBindings();
                for (int i = 0; i < bindings.Count; i++)
                {
                    LocalAiSeatBindingSnapshot b = bindings[i];
                    snap.SeatBindings.Add(new LocalLiteL1SeatBindingInfo
                    {
                        Seat = b.Seat,
                        ProfileId = b.ProfileId,
                        RequestedStrategyId = b.RequestedStrategyId,
                        EffectiveStrategyId = b.EffectiveStrategyId,
                        ModelVersion = b.ModelVersion,
                        FallbackStrategyId = b.FallbackStrategyId,
                        UsesModelInference = b.UsesModelInference,
                        IsDegradedFallback = b.IsDegradedFallback,
                        FallbackReason = b.FallbackReason,
                        CheatsEnabled = b.CheatsEnabled
                    });
                }

                AiInferenceMetricsSnapshot? metrics = room.GetAiInferenceMetrics();
                if (metrics != null)
                {
                    snap.SchedulerTotalRequests = metrics.TotalRequests;
                    snap.SchedulerModelSucceededCount = metrics.ModelSucceededCount;
                    snap.SchedulerSoftTimeoutCount = metrics.SoftTimeoutCount;
                    snap.SchedulerLateResultDiscardedCount = metrics.LateResultDiscardedCount;
                    snap.SchedulerInvalidatedResultDiscardedCount = metrics.InvalidatedResultDiscardedCount;
                    snap.SchedulerAuthoritativeDeadlineReachedCount = metrics.AuthoritativeDeadlineReachedCount;
                    snap.SchedulerStaleWindowRejectedCount = metrics.StaleWindowRejectedCount;
                    snap.SchedulerEncodingFallbackCount = metrics.EncodingFallbackCount;
                    snap.SchedulerBackendErrorFallbackCount = metrics.BackendErrorFallbackCount;
                    snap.SchedulerInvalidOutputFallbackCount = metrics.InvalidOutputFallbackCount;
                    snap.SchedulerBudgetSkippedCount = metrics.BudgetSkippedCount;
                    snap.SchedulerCircuitBreakerTripsCount = metrics.CircuitBreakerTripsCount;
                    snap.SchedulerCancelledPendingExitSlotCount = metrics.CancelledPendingExitSlotCount;
                }
            }

            if (collector != null)
            {
                LocalLiteL1TimingSample[] timings = collector.SnapshotTimings();
                LocalAiDecisionRecord[] decisions = collector.SnapshotDecisions();
                snap.TelemetryWindowCount = timings.Length;

                var frozenModel = new List<double>();
                var sentisFwd = new List<double>();
                var dispatchWait = new List<double>();
                var encode = new List<double>();
                var decode = new List<double>();
                var captureAll = new List<double>();
                var prePersist = new List<double>();
                var revalidate = new List<double>();
                var authSubmit = new List<double>();
                var postPersist = new List<double>();
                var totalWall = new List<double>();

                for (int i = 0; i < timings.Length; i++)
                {
                    LocalLiteL1TimingSample t = timings[i];
                    captureAll.Add(t.TableActorCaptureMs);
                    totalWall.Add(t.TotalWindowWallMs);

                    if (string.Equals(t.PolicyKind, "model", StringComparison.Ordinal))
                    {
                        snap.TelemetryModelSelectedCount++;
                        if (t.AuthoritativeAccepted) snap.TelemetryModelAuthoritativeAcceptedCount++;
                        else snap.TelemetryRejectedCount++;
                        frozenModel.Add(t.FrozenToSelectedCandidateMs);
                        sentisFwd.Add(t.SentisExecuteWithUploadReadbackMs);
                        dispatchWait.Add(t.SyncDispatchWaitMs);
                        encode.Add(t.EncodeMs);
                        decode.Add(t.DecodeAndResolveMs);
                        prePersist.Add(t.PreSubmitPersistMs);
                        revalidate.Add(t.RevalidateMs);
                        authSubmit.Add(t.AuthoritativeSubmitMs);
                        postPersist.Add(t.PostSubmitPersistMs);
                    }
                    else if (string.Equals(t.PolicyKind, "fallback", StringComparison.Ordinal))
                    {
                        snap.TelemetryFallbackCount++;
                        if (t.AuthoritativeAccepted) snap.TelemetryFallbackAcceptedCount++;
                        else if (!t.IsAuthoritativeTimeout) snap.TelemetryRejectedCount++;
                        prePersist.Add(t.PreSubmitPersistMs);
                        revalidate.Add(t.RevalidateMs);
                        authSubmit.Add(t.AuthoritativeSubmitMs);
                        postPersist.Add(t.PostSubmitPersistMs);
                    }
                    else if (string.Equals(t.PolicyKind, "basic", StringComparison.Ordinal) ||
                             string.Equals(t.PolicyKind, "degraded_basic", StringComparison.Ordinal))
                    {
                        snap.TelemetryBasicCount++;
                        if (t.AuthoritativeAccepted) snap.TelemetryBasicAcceptedCount++;
                        else snap.TelemetryRejectedCount++;
                        authSubmit.Add(t.AuthoritativeSubmitMs);
                    }
                }

                for (int i = 0; i < decisions.Length; i++)
                {
                    LocalAiDecisionRecord d = decisions[i];
                    if (string.Equals(d.DecisionKind, "strategy-fallback", StringComparison.Ordinal))
                    {
                        snap.TelemetryStrategyFallbackEvents++;
                    }
                    else if (string.Equals(d.DecisionKind, "timeout-default", StringComparison.Ordinal))
                    {
                        snap.TelemetryTickTimeoutDefaults++;
                    }
                }

                snap.FrozenToCandidateModelStats = ComputePercentiles(frozenModel);
                snap.SentisExecuteWithUploadReadbackStats = ComputePercentiles(sentisFwd);
                snap.SyncDispatchWaitStats = ComputePercentiles(dispatchWait);
                snap.EncodeStats = ComputePercentiles(encode);
                snap.DecodeStats = ComputePercentiles(decode);
                snap.TableActorCaptureStats = ComputePercentiles(captureAll);
                snap.PreSubmitPersistStats = ComputePercentiles(prePersist);
                snap.RevalidateStats = ComputePercentiles(revalidate);
                snap.AuthoritativeSubmitStats = ComputePercentiles(authSubmit);
                snap.PostSubmitPersistStats = ComputePercentiles(postPersist);
                snap.TotalWindowWallStats = ComputePercentiles(totalWall);
            }

            return snap;
        }

        public static async Task<LocalLiteL1ConservationSnapshot> CaptureRoundConservationAsync(
            string saveDirectory,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                return new LocalLiteL1ConservationSnapshot { Passed = false, Error = "EMPTY_SAVE_DIRECTORY" };
            }

            try
            {
                LocalRoundSummary summary = await LocalTableHost.GetRoundSummaryAsync(saveDirectory, cancellationToken).ConfigureAwait(false);
                LocalTableRecoveryCapture capture = await LocalTableHost.CaptureRecoveryAsync(saveDirectory, cancellationToken).ConfigureAwait(false);

                long sumScores = 0L;
                var scores = new long[summary.FinalScores.Count];
                for (int i = 0; i < summary.FinalScores.Count; i++)
                {
                    scores[i] = summary.FinalScores[i];
                    sumScores += scores[i];
                }

                long totalPoints = sumScores + (summary.RemainingRiichiSticks * 1000L);
                bool passed = summary.Finished &&
                              summary.WallConserved &&
                              summary.WallAssignedCount == 136 &&
                              capture.Facts.Physical.TileCount == 136 &&
                              capture.Facts.Physical.UniqueCount == 136 &&
                              totalPoints == 100_000L &&
                              summary.CheatUsage.Count == 0;

                string err = passed
                    ? string.Empty
                    : $"Conservation check failed: finished={summary.Finished}, wall={summary.WallAssignedCount}/{summary.WallConserved}, rec={capture.Facts.Physical.TileCount}/{capture.Facts.Physical.UniqueCount}, pts={totalPoints}, cheats={summary.CheatUsage.Count}";

                return new LocalLiteL1ConservationSnapshot
                {
                    RoomId = summary.RoomId,
                    RoundId = summary.RoundId,
                    Finished = summary.Finished,
                    Phase = summary.Phase,
                    StateVersion = summary.StateVersion,
                    OutcomeCode = summary.OutcomeCode,
                    WallAssignedCount = summary.WallAssignedCount,
                    WallConserved = summary.WallConserved,
                    RecoveryTileCount = capture.Facts.Physical.TileCount,
                    RecoveryUniqueTileCount = capture.Facts.Physical.UniqueCount,
                    TotalPointsWithRiichiSticks = totalPoints,
                    FinalScores = scores,
                    RemainingRiichiSticks = summary.RemainingRiichiSticks,
                    CheatUsageCount = summary.CheatUsage.Count,
                    Passed = passed,
                    Error = err
                };
            }
            catch (Exception ex)
            {
                return new LocalLiteL1ConservationSnapshot
                {
                    Passed = false,
                    Error = ex.GetType().Name + ": " + ex.Message
                };
            }
        }

        public static LocalLiteL1LatencyPercentiles ComputePercentiles(IReadOnlyList<double> values)
        {
            if (values == null || values.Count == 0)
            {
                return new LocalLiteL1LatencyPercentiles();
            }

            var arr = new double[values.Count];
            double sum = 0.0;
            for (int i = 0; i < values.Count; i++)
            {
                arr[i] = values[i];
                sum += values[i];
            }

            Array.Sort(arr);
            return new LocalLiteL1LatencyPercentiles
            {
                Count = arr.Length,
                MinMs = arr[0],
                P50Ms = Percentile(arr, 0.50),
                P95Ms = Percentile(arr, 0.95),
                P99Ms = Percentile(arr, 0.99),
                MeanMs = sum / arr.Length,
                MaxMs = arr[arr.Length - 1]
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

        private static string NormalizeBackendPreference(string? preference)
        {
            if (string.IsNullOrWhiteSpace(preference) || string.Equals(preference, "auto", StringComparison.OrdinalIgnoreCase))
            {
                return "auto";
            }
            if (string.Equals(preference, "ort", StringComparison.OrdinalIgnoreCase))
            {
                return "ort";
            }
            if (string.Equals(preference, "sentis", StringComparison.OrdinalIgnoreCase))
            {
                return "sentis";
            }
            return "auto";
        }

        private static LocalLiteL1LoadResult Degraded(
            LocalLiteL1Config config,
            string resourceDir,
            string reason,
            string detail,
            string modelId = "",
            string onnxFile = "",
            string manifestSha = "")
        {
            UnityEngine.Debug.LogWarning($"[LocalLiteL1] Degraded to Basic: reason={reason} dir={resourceDir} detail={detail}");
            return new LocalLiteL1LoadResult(
                config,
                loaded: false,
                status: "DEGRADED_TO_BASIC",
                fallbackReason: reason,
                detail: detail,
                timedSession: null,
                faultWrapper: null,
                session: null)
            {
                ResourceDirectory = resourceDir,
                ModelId = modelId,
                OnnxFileName = onnxFile,
                ManifestSha256 = manifestSha
            };
        }

        public static bool TryLoadEmbeddedBuildBinding(
            out LocalLiteL1TrustedBinding? binding,
            out string failReason,
            out string failDetail)
        {
            binding = null;
            failReason = string.Empty;
            failDetail = string.Empty;

            TextAsset? asset = Resources.Load<TextAsset>("LocalLiteL1BuildBinding");
            if (asset == null || string.IsNullOrWhiteSpace(asset.text))
            {
                failReason = "TRUSTED_BINDING_MISSING";
                failDetail = "Compiled Resources/LocalLiteL1BuildBinding asset is missing in this build.";
                return false;
            }

            try
            {
                JsonNode root = M205SentisJson.Parse(asset.text);
                string schema = root.GetProperty("schema_version").GetString();
                if (!string.Equals(schema, "local-lite-l1-build-binding-v1", StringComparison.Ordinal))
                {
                    failReason = "TRUSTED_BINDING_INVALID";
                    failDetail = "Unsupported build binding schema_version: " + schema;
                    return false;
                }

                bool included = root.GetProperty("l1_included").GetBoolean();
                if (!included)
                {
                    failReason = "TRUSTED_BINDING_MISSING";
                    failDetail = "Build binding marks L1 as not included.";
                    return false;
                }

                binding = new LocalLiteL1TrustedBinding
                {
                    SchemaVersion = schema,
                    L1Included = true,
                    ResourceDirectory = root.GetProperty("resource_dir").GetString(),
                    ModelId = root.GetProperty("model_id").GetString(),
                    ContractManifestSha256 = root.GetProperty("contract_manifest_sha256").GetString(),
                    OnnxFileName = root.GetProperty("onnx_file").GetString(),
                    OnnxSizeBytes = root.GetProperty("onnx_size_bytes").GetInt64(),
                    OnnxSha256 = root.GetProperty("onnx_sha256").GetString(),
                    ManifestSha256 = root.GetProperty("manifest_sha256").GetString(),
                    CompiledModelFingerprintSha256 = root.GetProperty("compiled_model_fingerprint_sha256").GetString()
                };

                if (string.IsNullOrWhiteSpace(binding.ResourceDirectory) ||
                    string.IsNullOrWhiteSpace(binding.ModelId) ||
                    string.IsNullOrWhiteSpace(binding.OnnxFileName) ||
                    string.IsNullOrWhiteSpace(binding.OnnxSha256) ||
                    string.IsNullOrWhiteSpace(binding.ManifestSha256) ||
                    string.IsNullOrWhiteSpace(binding.CompiledModelFingerprintSha256))
                {
                    binding = null;
                    failReason = "TRUSTED_BINDING_INVALID";
                    failDetail = "Build binding missing required fields.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                binding = null;
                failReason = "TRUSTED_BINDING_INVALID";
                failDetail = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private static bool TryValidateManifest(
            JsonNode manifestRoot,
            string? expectedModelVersion,
            out string failReason,
            out string failDetail,
            out string modelId,
            out string modelPurpose,
            out string contractManifestSha,
            out string onnxFileName,
            out long? expectedOnnxBytes,
            out string expectedOnnxSha)
        {
            failReason = string.Empty;
            failDetail = string.Empty;
            modelId = string.Empty;
            modelPurpose = string.Empty;
            contractManifestSha = string.Empty;
            onnxFileName = string.Empty;
            expectedOnnxBytes = null;
            expectedOnnxSha = string.Empty;

            try
            {
                if (!manifestRoot.TryGetProperty("schema_version", out JsonNode schemaVerEl) ||
                    schemaVerEl.Kind != JsonKind.String ||
                    !string.Equals(schemaVerEl.GetString(), "ai-model-manifest-v1", StringComparison.Ordinal))
                {
                    failReason = "MANIFEST_SCHEMA_INCOMPATIBLE";
                    failDetail = "Manifest schema_version must be 'ai-model-manifest-v1'.";
                    return false;
                }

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
                    failReason = "CONTRACT_VERSION_INCOMPATIBLE";
                    failDetail = $"Manifest contract mismatch: schema={schemaVer}, layout={layoutVer}, feature={featureVer}, capability={capVer}";
                    return false;
                }

                if (contractEl.TryGetProperty("contract_manifest_sha256", out JsonNode cShaEl) &&
                    cShaEl.Kind == JsonKind.String)
                {
                    contractManifestSha = cShaEl.GetString();
                }

                if (!contractEl.TryGetProperty("ruleset_version", out JsonNode rulesetStrEl) ||
                    !contractEl.TryGetProperty("ruleset_version_number", out JsonNode rulesetNumEl) ||
                    rulesetStrEl.Kind != JsonKind.String ||
                    rulesetNumEl.Kind != JsonKind.Number)
                {
                    failReason = "RULESET_VERSION_INCOMPATIBLE";
                    failDetail = "Manifest contract missing ruleset_version or ruleset_version_number.";
                    return false;
                }

                string rulesetStr = rulesetStrEl.GetString();
                int rulesetNum = rulesetNumEl.GetInt32();
                if (!string.Equals(rulesetStr, "v5-riichi-standard-1", StringComparison.Ordinal) ||
                    rulesetNum != (int)ProtocolConstants.RulesetVersion)
                {
                    failReason = "RULESET_VERSION_INCOMPATIBLE";
                    failDetail = $"Ruleset mismatch: ruleset_version='{rulesetStr}', ruleset_version_number={rulesetNum}";
                    return false;
                }

                modelId = manifestRoot.GetProperty("model_id").GetString();
                if (string.IsNullOrWhiteSpace(modelId))
                {
                    failReason = "MANIFEST_INVALID";
                    failDetail = "Manifest model_id must be non-empty.";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(expectedModelVersion) &&
                    !string.Equals(modelId, expectedModelVersion, StringComparison.Ordinal))
                {
                    failReason = "MODEL_VERSION_MISMATCH";
                    failDetail = $"Expected model_id '{expectedModelVersion}', manifest has '{modelId}'.";
                    return false;
                }

                modelPurpose = manifestRoot.TryGetProperty("purpose", out JsonNode purposeEl) && purposeEl.Kind == JsonKind.String
                    ? purposeEl.GetString()
                    : string.Empty;

                onnxFileName = M205SentisPreflightRunner.ResolveOnnxArtifactFileName(manifestRoot);
                JsonNode onnxArtifactEl = manifestRoot.GetProperty("onnx_artifact");
                if (onnxArtifactEl.TryGetProperty("size_bytes", out JsonNode sizeEl) && !sizeEl.IsNull)
                {
                    expectedOnnxBytes = sizeEl.GetInt64();
                }

                expectedOnnxSha = onnxArtifactEl.GetProperty("sha256").GetString();
                if (string.IsNullOrWhiteSpace(expectedOnnxSha) || expectedOnnxSha.Length != 64)
                {
                    failReason = "MANIFEST_INVALID";
                    failDetail = "Manifest onnx_artifact.sha256 is invalid.";
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                failReason = "MANIFEST_INVALID";
                failDetail = ex.GetType().Name + ": " + ex.Message;
                return false;
            }
        }

        private static double ElapsedMs(long startTimestamp) =>
            (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

        private static string Sha256Hex(byte[] bytes)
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

    public static class LocalLiteL1Json
    {
        public static void AppendQuoted(StringBuilder sb, string? value)
        {
            sb.Append('"');
            if (!string.IsNullOrEmpty(value))
            {
                for (int i = 0; i < value!.Length; i++)
                {
                    char c = value[i];
                    switch (c)
                    {
                        case '\\': sb.Append("\\\\"); break;
                        case '"': sb.Append("\\\""); break;
                        case '\n': sb.Append("\\n"); break;
                        case '\r': sb.Append("\\r"); break;
                        case '\t': sb.Append("\\t"); break;
                        default:
                            if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                            else sb.Append(c);
                            break;
                    }
                }
            }
            sb.Append('"');
        }

        public static void AppendDouble(StringBuilder sb, double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) sb.Append("0");
            else sb.Append(value.ToString("0.######", CultureInfo.InvariantCulture));
        }

        public static void AppendBool(StringBuilder sb, bool value) => sb.Append(value ? "true" : "false");

        public static void AppendNullableLong(StringBuilder sb, long? value)
        {
            if (value.HasValue) sb.Append(value.Value.ToString(CultureInfo.InvariantCulture));
            else sb.Append("null");
        }

        public static void AppendPercentiles(StringBuilder sb, LocalLiteL1LatencyPercentiles stats)
        {
            sb.Append("{\"count\":").Append(stats.Count)
              .Append(",\"minMs\":"); AppendDouble(sb, stats.MinMs);
            sb.Append(",\"p50Ms\":"); AppendDouble(sb, stats.P50Ms);
            sb.Append(",\"p95Ms\":"); AppendDouble(sb, stats.P95Ms);
            sb.Append(",\"p99Ms\":"); AppendDouble(sb, stats.P99Ms);
            sb.Append(",\"meanMs\":"); AppendDouble(sb, stats.MeanMs);
            sb.Append(",\"maxMs\":"); AppendDouble(sb, stats.MaxMs);
            sb.Append('}');
        }

        public static string SerializeTimingSample(LocalLiteL1TimingSample s)
        {
            var sb = new StringBuilder(512);
            sb.Append("{\"roundId\":"); AppendQuoted(sb, s.RoundId);
            sb.Append(",\"seat\":").Append(s.Seat);
            sb.Append(",\"phase\":"); AppendQuoted(sb, s.Phase);
            sb.Append(",\"stateVersion\":").Append(s.StateVersion);
            sb.Append(",\"decisionId\":"); AppendQuoted(sb, s.DecisionId);
            sb.Append(",\"requestId\":"); AppendQuoted(sb, s.RequestId);
            sb.Append(",\"policyKind\":"); AppendQuoted(sb, s.PolicyKind);
            sb.Append(",\"isFallback\":"); AppendBool(sb, s.IsFallback);
            sb.Append(",\"isSoftTimeout\":"); AppendBool(sb, s.IsSoftTimeout);
            sb.Append(",\"isAuthoritativeTimeout\":"); AppendBool(sb, s.IsAuthoritativeTimeout);
            sb.Append(",\"reasonCode\":"); AppendQuoted(sb, s.ReasonCode);
            sb.Append(",\"authoritativeAccepted\":"); AppendBool(sb, s.AuthoritativeAccepted);
            sb.Append(",\"receiptStatus\":"); AppendQuoted(sb, s.ReceiptStatus);
            sb.Append(",\"tableActorCaptureMs\":"); AppendDouble(sb, s.TableActorCaptureMs);
            sb.Append(",\"frozenToSelectedCandidateMs\":"); AppendDouble(sb, s.FrozenToSelectedCandidateMs);
            sb.Append(",\"schedulerEvaluateMs\":"); AppendDouble(sb, s.SchedulerEvaluateMs);
            sb.Append(",\"encodeMs\":"); AppendDouble(sb, s.EncodeMs);
            sb.Append(",\"inferenceRunMs\":"); AppendDouble(sb, s.InferenceRunMs);
            sb.Append(",\"sentisExecuteWithUploadReadbackMs\":"); AppendDouble(sb, s.SentisExecuteWithUploadReadbackMs);
            sb.Append(",\"syncDispatchWaitMs\":"); AppendDouble(sb, s.SyncDispatchWaitMs);
            sb.Append(",\"decodeAndResolveMs\":"); AppendDouble(sb, s.DecodeAndResolveMs);
            sb.Append(",\"preSubmitPersistMs\":"); AppendDouble(sb, s.PreSubmitPersistMs);
            sb.Append(",\"revalidateMs\":"); AppendDouble(sb, s.RevalidateMs);
            sb.Append(",\"authoritativeSubmitMs\":"); AppendDouble(sb, s.AuthoritativeSubmitMs);
            sb.Append(",\"postSubmitPersistMs\":"); AppendDouble(sb, s.PostSubmitPersistMs);
            sb.Append(",\"totalWindowWallMs\":"); AppendDouble(sb, s.TotalWindowWallMs);
            sb.Append(",\"hasEffectiveDeadline\":"); AppendBool(sb, s.HasEffectiveDeadline);
            sb.Append(",\"effectiveDeadlineMillis\":"); AppendNullableLong(sb, s.EffectiveDeadlineMillis);
            sb.Append(",\"submitStartClockMs\":"); AppendNullableLong(sb, s.SubmitStartClockMs);
            sb.Append(",\"submitCompleteClockMs\":"); AppendNullableLong(sb, s.SubmitCompleteClockMs);
            sb.Append(",\"commitDeadlineMarginMs\":"); AppendNullableLong(sb, s.CommitDeadlineMarginMs);
            sb.Append(",\"acceptDeadlineMarginMs\":"); AppendNullableLong(sb, s.AcceptDeadlineMarginMs);
            sb.Append(",\"submittedToActor\":"); AppendBool(sb, s.SubmittedToActor);
            sb.Append(",\"preSubmitInvalidated\":"); AppendBool(sb, s.PreSubmitInvalidated);
            sb.Append('}');
            return sb.ToString();
        }

        public static void AppendConservation(StringBuilder sb, LocalLiteL1ConservationSnapshot c)
        {
            sb.Append("{\"roomId\":"); AppendQuoted(sb, c.RoomId);
            sb.Append(",\"roundId\":"); AppendQuoted(sb, c.RoundId);
            sb.Append(",\"finished\":"); AppendBool(sb, c.Finished);
            sb.Append(",\"phase\":"); AppendQuoted(sb, c.Phase);
            sb.Append(",\"stateVersion\":").Append(c.StateVersion);
            sb.Append(",\"outcomeCode\":"); AppendQuoted(sb, c.OutcomeCode);
            sb.Append(",\"wallAssignedCount\":").Append(c.WallAssignedCount);
            sb.Append(",\"wallConserved\":"); AppendBool(sb, c.WallConserved);
            sb.Append(",\"recoveryTileCount\":").Append(c.RecoveryTileCount);
            sb.Append(",\"recoveryUniqueTileCount\":").Append(c.RecoveryUniqueTileCount);
            sb.Append(",\"totalPointsWithRiichiSticks\":").Append(c.TotalPointsWithRiichiSticks);
            sb.Append(",\"finalScores\":[");
            for (int i = 0; i < c.FinalScores.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(c.FinalScores[i]);
            }
            sb.Append(']');
            sb.Append(",\"remainingRiichiSticks\":").Append(c.RemainingRiichiSticks);
            sb.Append(",\"cheatUsageCount\":").Append(c.CheatUsageCount);
            sb.Append(",\"passed\":"); AppendBool(sb, c.Passed);
            sb.Append(",\"error\":"); AppendQuoted(sb, c.Error);
            sb.Append('}');
        }

        public static void AppendRoomDiagnostics(StringBuilder sb, LocalLiteL1RoomDiagnosticsSnapshot d)
        {
            sb.Append("{\"l1Enabled\":"); AppendBool(sb, d.L1Enabled);
            sb.Append(",\"l1Loaded\":"); AppendBool(sb, d.L1Loaded);
            sb.Append(",\"l1Status\":"); AppendQuoted(sb, d.L1Status);
            sb.Append(",\"l1FallbackReason\":"); AppendQuoted(sb, d.L1FallbackReason);
            sb.Append(",\"l1Detail\":"); AppendQuoted(sb, d.L1Detail);
            sb.Append(",\"resourceDirectory\":"); AppendQuoted(sb, d.ResourceDirectory);
            sb.Append(",\"modelId\":"); AppendQuoted(sb, d.ModelId);
            sb.Append(",\"modelPurpose\":"); AppendQuoted(sb, d.ModelPurpose);
            sb.Append(",\"onnxFileName\":"); AppendQuoted(sb, d.OnnxFileName);
            sb.Append(",\"onnxBytes\":").Append(d.OnnxBytes);
            sb.Append(",\"onnxSha256\":"); AppendQuoted(sb, d.OnnxSha256);
            sb.Append(",\"manifestSha256\":"); AppendQuoted(sb, d.ManifestSha256);
            sb.Append(",\"compiledModelFingerprintSha256\":"); AppendQuoted(sb, d.CompiledModelFingerprintSha256);
            sb.Append(",\"trustedBindingVerified\":"); AppendBool(sb, d.TrustedBindingVerified);
            sb.Append(",\"backend\":"); AppendQuoted(sb, d.Backend);
            sb.Append(",\"coldManifestLoadAndVerifyMs\":"); AppendDouble(sb, d.ColdManifestLoadAndVerifyMs);
            sb.Append(",\"coldModelAssetResourcesLoadMs\":"); AppendDouble(sb, d.ColdModelAssetResourcesLoadMs);
            sb.Append(",\"coldOnnxBytesVerifyMs\":"); AppendDouble(sb, d.ColdOnnxBytesVerifyMs);
            sb.Append(",\"coldModelLoadMs\":"); AppendDouble(sb, d.ColdModelLoadMs);
            sb.Append(",\"coldWorkerCreateMs\":"); AppendDouble(sb, d.ColdWorkerCreateMs);
            sb.Append(",\"coldTotalMs\":"); AppendDouble(sb, d.ColdTotalMs);
            sb.Append(",\"warmup5SamplesMs\":"); AppendDouble(sb, d.Warmup5SamplesMs);
            sb.Append(",\"sessionDisposed\":"); AppendBool(sb, d.SessionDisposed);
            sb.Append(",\"schedulerTotalRequests\":").Append(d.SchedulerTotalRequests);
            sb.Append(",\"schedulerModelSucceededCount\":").Append(d.SchedulerModelSucceededCount);
            sb.Append(",\"schedulerSoftTimeoutCount\":").Append(d.SchedulerSoftTimeoutCount);
            sb.Append(",\"schedulerLateResultDiscardedCount\":").Append(d.SchedulerLateResultDiscardedCount);
            sb.Append(",\"schedulerInvalidatedResultDiscardedCount\":").Append(d.SchedulerInvalidatedResultDiscardedCount);
            sb.Append(",\"schedulerAuthoritativeDeadlineReachedCount\":").Append(d.SchedulerAuthoritativeDeadlineReachedCount);
            sb.Append(",\"schedulerStaleWindowRejectedCount\":").Append(d.SchedulerStaleWindowRejectedCount);
            sb.Append(",\"schedulerEncodingFallbackCount\":").Append(d.SchedulerEncodingFallbackCount);
            sb.Append(",\"schedulerBackendErrorFallbackCount\":").Append(d.SchedulerBackendErrorFallbackCount);
            sb.Append(",\"schedulerInvalidOutputFallbackCount\":").Append(d.SchedulerInvalidOutputFallbackCount);
            sb.Append(",\"schedulerBudgetSkippedCount\":").Append(d.SchedulerBudgetSkippedCount);
            sb.Append(",\"schedulerCircuitBreakerTripsCount\":").Append(d.SchedulerCircuitBreakerTripsCount);
            sb.Append(",\"schedulerCancelledPendingExitSlotCount\":").Append(d.SchedulerCancelledPendingExitSlotCount);
            sb.Append(",\"faultInjectedLateCompletionsObserved\":").Append(d.FaultInjectedLateCompletionsObserved);
            sb.Append(",\"telemetryWindowCount\":").Append(d.TelemetryWindowCount);
            sb.Append(",\"telemetryModelSelectedCount\":").Append(d.TelemetryModelSelectedCount);
            sb.Append(",\"telemetryModelAuthoritativeAcceptedCount\":").Append(d.TelemetryModelAuthoritativeAcceptedCount);
            sb.Append(",\"telemetryFallbackCount\":").Append(d.TelemetryFallbackCount);
            sb.Append(",\"telemetryFallbackAcceptedCount\":").Append(d.TelemetryFallbackAcceptedCount);
            sb.Append(",\"telemetryBasicCount\":").Append(d.TelemetryBasicCount);
            sb.Append(",\"telemetryBasicAcceptedCount\":").Append(d.TelemetryBasicAcceptedCount);
            sb.Append(",\"telemetryRejectedCount\":").Append(d.TelemetryRejectedCount);
            sb.Append(",\"telemetryStrategyFallbackEvents\":").Append(d.TelemetryStrategyFallbackEvents);
            sb.Append(",\"telemetryTickTimeoutDefaults\":").Append(d.TelemetryTickTimeoutDefaults);
            sb.Append(",\"seatBindings\":[");
            for (int i = 0; i < d.SeatBindings.Count; i++)
            {
                if (i > 0) sb.Append(',');
                LocalLiteL1SeatBindingInfo b = d.SeatBindings[i];
                sb.Append("{\"seat\":").Append(b.Seat)
                  .Append(",\"profileId\":"); AppendQuoted(sb, b.ProfileId);
                sb.Append(",\"requestedStrategyId\":"); AppendQuoted(sb, b.RequestedStrategyId);
                sb.Append(",\"effectiveStrategyId\":"); AppendQuoted(sb, b.EffectiveStrategyId);
                sb.Append(",\"modelVersion\":"); AppendQuoted(sb, b.ModelVersion);
                sb.Append(",\"fallbackStrategyId\":"); AppendQuoted(sb, b.FallbackStrategyId);
                sb.Append(",\"usesModelInference\":"); AppendBool(sb, b.UsesModelInference);
                sb.Append(",\"isDegradedFallback\":"); AppendBool(sb, b.IsDegradedFallback);
                sb.Append(",\"fallbackReason\":"); AppendQuoted(sb, b.FallbackReason);
                sb.Append(",\"cheatsEnabled\":"); AppendBool(sb, b.CheatsEnabled);
                sb.Append('}');
            }
            sb.Append(']');
            sb.Append(",\"frozenToCandidateModelStats\":"); AppendPercentiles(sb, d.FrozenToCandidateModelStats);
            sb.Append(",\"sentisExecuteWithUploadReadbackStats\":"); AppendPercentiles(sb, d.SentisExecuteWithUploadReadbackStats);
            sb.Append(",\"syncDispatchWaitStats\":"); AppendPercentiles(sb, d.SyncDispatchWaitStats);
            sb.Append(",\"encodeStats\":"); AppendPercentiles(sb, d.EncodeStats);
            sb.Append(",\"decodeStats\":"); AppendPercentiles(sb, d.DecodeStats);
            sb.Append(",\"tableActorCaptureStats\":"); AppendPercentiles(sb, d.TableActorCaptureStats);
            sb.Append(",\"preSubmitPersistStats\":"); AppendPercentiles(sb, d.PreSubmitPersistStats);
            sb.Append(",\"revalidateStats\":"); AppendPercentiles(sb, d.RevalidateStats);
            sb.Append(",\"authoritativeSubmitStats\":"); AppendPercentiles(sb, d.AuthoritativeSubmitStats);
            sb.Append(",\"postSubmitPersistStats\":"); AppendPercentiles(sb, d.PostSubmitPersistStats);
            sb.Append(",\"totalWindowWallStats\":"); AppendPercentiles(sb, d.TotalWindowWallStats);
            sb.Append('}');
        }
    }
}
