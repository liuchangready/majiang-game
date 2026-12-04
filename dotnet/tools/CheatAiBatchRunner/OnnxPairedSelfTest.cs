using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Domain;
using Mahjong.LocalHost;
using Mahjong.TableRuntime;

namespace CheatAiBatchRunner;

internal static class OnnxPairedSelfTest
{
    private sealed class ControllableMonotonicClock : IMonotonicClockWaiter
    {
        private readonly object _gate = new();
        private readonly List<(long Target, TaskCompletionSource<bool> Tcs)> _waiters = new();
        private long _monotonicMillis;
        private long _utcMillis = 1_700_000_000_000L;

        public ControllableMonotonicClock(long initialMonotonicMillis = 1_000L)
        {
            _monotonicMillis = initialMonotonicMillis;
        }

        public long MonotonicMillis
        {
            get { lock (_gate) return _monotonicMillis; }
        }

        public long UtcNowMs
        {
            get { lock (_gate) return _utcMillis; }
        }

        public void Advance(long deltaMs)
        {
            if (deltaMs < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(deltaMs));
            }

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

            for (int i = 0; i < due.Count; i++)
            {
                due[i].TrySetResult(true);
            }
        }

        public Task WaitUntilMonotonicAsync(long targetMonotonicMillis, CancellationToken cancellationToken)
        {
            TaskCompletionSource<bool> tcs;
            lock (_gate)
            {
                if (_monotonicMillis >= targetMonotonicMillis)
                {
                    return Task.CompletedTask;
                }

                tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((targetMonotonicMillis, tcs));
            }

            if (!cancellationToken.CanBeCanceled)
            {
                return tcs.Task;
            }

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
                        if (ReferenceEquals(_waiters[i].Tcs, tcs))
                        {
                            _waiters.RemoveAt(i);
                        }
                    }
                }

                tcs.TrySetCanceled(ct);
            }))
            {
                await tcs.Task.ConfigureAwait(false);
            }
        }
    }

    private sealed class DeterministicDeterministicEnv
    {
        private readonly ulong _seed;
        private ulong _state;
        private int _id;

        public DeterministicDeterministicEnv(ulong seed, ITableClock? clock = null)
        {
            _seed = seed;
            _state = seed;
            Clock = clock;
        }

        public ITableClock? Clock { get; }

        public LocalHostEnvironment Create()
        {
            return new LocalHostEnvironment
            {
                Clock = Clock,
                NextInt = bound =>
                {
                    _state += 0x9E3779B97F4A7C15UL;
                    ulong z = _state;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                    z ^= z >> 31;
                    return (int)(z % (ulong)bound);
                },
                NextDouble = () =>
                {
                    _state += 0x9E3779B97F4A7C15UL;
                    ulong z = _state;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                    z ^= z >> 31;
                    return z / (double)ulong.MaxValue;
                },
                NewId = () => "onnx-selftest-" + _seed.ToString("X16") + "-" + Interlocked.Increment(ref _id),
            };
        }
    }

    private sealed class RecordingObserver : ILocalAiDecisionObserver
    {
        private readonly object _gate = new();
        private readonly List<LocalAiDecisionRecord> _records = new();

        public void OnDecision(LocalAiDecisionRecord record)
        {
            lock (_gate)
            {
                _records.Add(record);
            }
        }

        public LocalAiDecisionRecord[] Snapshot()
        {
            lock (_gate)
            {
                return _records.ToArray();
            }
        }
    }

    private sealed class ScriptedFaultOnnxSession : IModelInferenceSession
    {
        private readonly OnnxRuntimeModelInferenceSession _inner;
        private int _callIndex;

        public ScriptedFaultOnnxSession(OnnxRuntimeModelInferenceSession inner) => _inner = inner;

        public string ModelVersion => _inner.ModelVersion;
        public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
        public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

        public async Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _callIndex);
            if (idx == 1)
            {
                return ModelInferenceOutcome.Failed("INJECTED_BACKEND_FAULT");
            }

            if (idx == 2)
            {
                ModelInferenceOutcome innerRes = await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
                if (innerRes.Status == ModelInferenceStatus.Succeeded)
                {
                    buffers.OrdinaryLogits[0] = float.NaN;
                }

                return innerRes;
            }

            return await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ScriptedSoftTimeoutOnnxSession : IModelInferenceSession
    {
        private readonly OnnxRuntimeModelInferenceSession _inner;
        private readonly ControllableMonotonicClock _clock;
        private int _callIndex;

        public ScriptedSoftTimeoutOnnxSession(OnnxRuntimeModelInferenceSession inner, ControllableMonotonicClock clock)
        {
            _inner = inner;
            _clock = clock;
        }

        public string ModelVersion => _inner.ModelVersion;
        public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
        public int FirstCallTerminationObserved { get; private set; }
        public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

        public async Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _callIndex);
            if (idx == 1)
            {
                // Exceed MaxSoftBudgetMs (30ms) on the controllable monotonic clock while leaving >19,950ms
                // before the unchanged 20,000ms production authoritative deadline.
                _clock.Advance(35L);
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!cancelHandle.IsTerminationRequested && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(1, CancellationToken.None).ConfigureAwait(false);
                }

                if (cancelHandle.IsTerminationRequested)
                {
                    FirstCallTerminationObserved = 1;
                }

                // Complete after soft-timeout cancellation using real ONNX runtime without passing the cancelled token
                // so AiInferenceScheduler exercises late-completion discard and CancelledPendingExit release.
                return await _inner.RunAsync(buffers, new OnnxRuntimeCancelHandle(), CancellationToken.None).ConfigureAwait(false);
            }

            return await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class ScriptedAuthoritativeTimeoutOnnxSession : IModelInferenceSession
    {
        private readonly OnnxRuntimeModelInferenceSession _inner;
        private readonly ControllableMonotonicClock _clock;
        private int _callIndex;

        public ScriptedAuthoritativeTimeoutOnnxSession(OnnxRuntimeModelInferenceSession inner, ControllableMonotonicClock clock)
        {
            _inner = inner;
            _clock = clock;
        }

        public string ModelVersion => _inner.ModelVersion;
        public AiTensorContractVersion ContractVersion => _inner.ContractVersion;
        public IModelInferenceCancelHandle CreateCancelHandle() => _inner.CreateCancelHandle();

        public async Task<ModelInferenceOutcome> RunAsync(
            AiEncodedBuffers buffers,
            IModelInferenceCancelHandle cancelHandle,
            CancellationToken cancellationToken)
        {
            int idx = Interlocked.Increment(ref _callIndex);
            if (idx == 1)
            {
                // Advance past the unchanged 20,000ms production DecisionClockConfig deadline while inside inference,
                // so AiInferenceScheduler yields AuthoritativeDeadlineReached and TableActor.TickAsync executes timeout-default.
                _clock.Advance(25_000L);
                return ModelInferenceOutcome.Cancelled("ONNX_TERMINATED");
            }

            return await _inner.RunAsync(buffers, cancelHandle, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task<int> RunAsync()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "mahjong-onnx-paired-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            string repoRoot = ResolveRepoRoot();
            string cleanModelDir = Path.Combine(repoRoot, "tests", "ai-model-preflight-v1");

            await VerifyNegativePreRunValidationsAsync(cleanModelDir, tempRoot).ConfigureAwait(false);
            await VerifyOutputDirectoryProtectionAsync(cleanModelDir, tempRoot).ConfigureAwait(false);

            using ValidatedOnnxSessionHandle validated = await OnnxCandidateModelLoader.ValidateAndLoadAsync(
                new OnnxCandidateLoadRequest { ModelDir = cleanModelDir }).ConfigureAwait(false);

            await VerifyRuntimeFaultAndRecoveryAsync(validated, tempRoot).ConfigureAwait(false);
            await VerifyRuntimeSoftTimeoutAndLateDiscardAsync(validated, tempRoot).ConfigureAwait(false);
            await VerifyAuthoritativeDeadlineTimeoutDefaultAsync(validated, tempRoot).ConfigureAwait(false);

            Console.WriteLine(
                "PASS onnx paired self-test: pre-run negative validation (missing dir/manifest, missing onnx, bad manifest version, bad contract version, bad tensor spec, missing batched_shape, missing/unresolvable contract manifest, bad onnx sha, bad contract sha, unused onnx flags, omitted --disable-ai-cheats, model control/opponent rejection, single/dataset ONNX rejection); " +
                "output directory protection; runtime fault fallback + real ONNX continuation; deterministic soft-timeout late discard + fallback; production 20s deadline timeout-default; 136-tile & 100k-point conservation; post-shutdown slot release.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("FAIL onnx paired self-test: " + ex);
            return 1;
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static async Task VerifyNegativePreRunValidationsAsync(string cleanModelDir, string tempRoot)
    {
        // 1. Missing model-dir / manifest when model profile requested.
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest(),
            expectedExitCode: 2,
            expectedSubstring: "requires --model-dir or --model-manifest",
            caseName: "missing_model_config");

        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = Path.Combine(tempRoot, "does-not-exist") },
            expectedExitCode: 2,
            expectedSubstring: "manifest file not found",
            caseName: "missing_model_dir");

        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { OnnxModelPath = Path.Combine(cleanModelDir, "mahjong_preflight_v1.onnx") },
            expectedExitCode: 2,
            expectedSubstring: "requires --model-dir or --model-manifest",
            caseName: "onnx_without_manifest");

        // 2. Unused ONNX options with non-model profiles must fail explicitly.
        Program.RunnerOptions? badProfileOpts = Program.RunnerOptions.Parse(new[]
        {
            "--run-pairs", "1",
            "--candidate-profile", LocalAiProfiles.Basic,
            "--control-profile", LocalAiProfiles.Basic,
            "--model-dir", cleanModelDir,
            "--output", Path.Combine(tempRoot, "unused-onnx-out"),
        });
        if (badProfileOpts == null)
        {
            throw new InvalidOperationException("Failed to parse options for unused-onnx-flags test.");
        }

        int unusedExit = await Program.RunPairedBatchAsync(badProfileOpts).ConfigureAwait(false);
        if (unusedExit != 2)
        {
            throw new InvalidOperationException($"Expected exit 2 for unused ONNX options on non-model run, got {unusedExit}.");
        }

        string cleanManifestPath = Path.Combine(cleanModelDir, "model_manifest.v1.json");
        string cleanOnnxPath = Path.Combine(cleanModelDir, "mahjong_preflight_v1.onnx");

        // 3. Missing ONNX file referenced by manifest.
        string missingOnnxDir = Path.Combine(tempRoot, "neg-missing-onnx");
        Directory.CreateDirectory(missingOnnxDir);
        File.Copy(cleanManifestPath, Path.Combine(missingOnnxDir, "model_manifest.v1.json"));
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = missingOnnxDir },
            expectedExitCode: 2,
            expectedSubstring: "ONNX model file not found",
            caseName: "missing_onnx_file");

        // 4. Bad manifest schema_version.
        string badSchemaDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-bad-manifest-ver", root =>
        {
            root["schema_version"] = "ai-model-manifest-v99";
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = badSchemaDir },
            expectedExitCode: 1,
            expectedSubstring: "Unsupported ONNX model manifest schema_version",
            caseName: "bad_manifest_schema_version");

        // 5. Bad tensor contract layout_version.
        string badContractVerDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-bad-contract-ver", root =>
        {
            root["contract"]!["layout_version"] = 99;
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = badContractVerDir },
            expectedExitCode: 1,
            expectedSubstring: "Frozen tensor contract version mismatch",
            caseName: "bad_contract_layout_version");

        // 6. Bad tensor spec shape in manifest.
        string badShapeDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-bad-tensor-shape", root =>
        {
            root["inputs"]![0]!["single_shape"]![1] = 75;
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = badShapeDir },
            expectedExitCode: 1,
            expectedSubstring: "single_shape",
            caseName: "bad_tensor_shape");

        // 7. Bad ONNX SHA-256.
        string badOnnxShaDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-bad-onnx-sha", root =>
        {
            root["onnx_artifact"]!["sha256"] = new string('0', 64);
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = badOnnxShaDir },
            expectedExitCode: 1,
            expectedSubstring: "ONNX model SHA-256 mismatch",
            caseName: "bad_onnx_sha256");

        // 8. Bad contract manifest SHA-256.
        string badContractShaDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-bad-contract-sha", root =>
        {
            root["contract"]!["contract_manifest_sha256"] = new string('f', 64);
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = badContractShaDir },
            expectedExitCode: 1,
            expectedSubstring: "Frozen tensor contract manifest SHA-256 mismatch",
            caseName: "bad_contract_manifest_sha256");

        // 9. Missing batched_shape on inputs[0] (D-1-01).
        string missingBatchedDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-missing-batched-shape", root =>
        {
            ((JsonObject)root["inputs"]![0]!).Remove("batched_shape");
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest { ModelDir = missingBatchedDir },
            expectedExitCode: 1,
            expectedSubstring: "missing required 'batched_shape'",
            caseName: "missing_batched_shape");

        // 10. Contract manifest unresolvable outside repo without --contract-manifest (D-1-01).
        string savedCwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(tempRoot);
            await ExpectValidationFailureAsync(
                new OnnxCandidateLoadRequest { ModelDir = cleanModelDir },
                expectedExitCode: 2,
                expectedSubstring: "--contract-manifest",
                caseName: "unresolvable_contract_manifest_outside_repo");

            // Explicit valid --contract-manifest succeeds from outside repo!
            string explicitContractPath = Path.Combine(ResolveRepoRootFromPath(savedCwd), "tests", "ai-tensor-contract-v1", "manifest.v1.json");
            using ValidatedOnnxSessionHandle explicitHandle = await OnnxCandidateModelLoader.ValidateAndLoadAsync(
                new OnnxCandidateLoadRequest
                {
                    ModelDir = cleanModelDir,
                    ContractManifestPath = explicitContractPath,
                }).ConfigureAwait(false);
        }
        finally
        {
            Directory.SetCurrentDirectory(savedCwd);
        }

        // 11. Explicit missing --contract-manifest path (D-1-01).
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest
            {
                ModelDir = cleanModelDir,
                ContractManifestPath = Path.Combine(tempRoot, "missing-contract.json"),
            },
            expectedExitCode: 2,
            expectedSubstring: "Contract manifest file not found",
            caseName: "missing_explicit_contract_manifest");

        // 11b. Mutated contract semantic channels + synchronously updated manifest SHA (D-2-01).
        string cleanContractPath = Path.Combine(ResolveRepoRoot(), "tests", "ai-tensor-contract-v1", "manifest.v1.json");
        JsonNode contractNode = JsonNode.Parse(File.ReadAllText(cleanContractPath, Encoding.UTF8))
            ?? throw new InvalidOperationException("Failed to parse clean contract manifest.");
        JsonArray channels = (JsonArray)contractNode["tensors"]!["inputs"]![0]!["channels"]!;
        JsonNode? ch0 = channels[0]?.DeepClone();
        JsonNode? ch1 = channels[1]?.DeepClone();
        channels[0] = ch1;
        channels[1] = ch0;
        string swappedContractPath = Path.Combine(tempRoot, "swapped-channel-contract.json");
        File.WriteAllText(swappedContractPath, contractNode.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        string swappedContractSha = OnnxCandidateModelLoader.ComputeFileSha256(swappedContractPath);
        string swappedModelDir = CreateTempManifestCopy(cleanManifestPath, cleanOnnxPath, tempRoot, "neg-swapped-channel-both", root =>
        {
            root["contract"]!["contract_manifest_sha256"] = swappedContractSha;
        });
        await ExpectValidationFailureAsync(
            new OnnxCandidateLoadRequest
            {
                ModelDir = swappedModelDir,
                ContractManifestPath = swappedContractPath,
            },
            expectedExitCode: 1,
            expectedSubstring: "Frozen tensor contract manifest SHA-256 mismatch against trusted v1 build contract",
            caseName: "swapped_channel_contract_with_matching_manifest_sha");

        // 12. D-1-02 preflight contract rejections (missing --disable-ai-cheats, model opponent, model control).
        await ExpectPairedBatchRejectionAsync(
            new[]
            {
                "--run-pairs", "1",
                "--candidate-profile", Program.OnnxCpuProfile,
                "--control-profile", LocalAiProfiles.Basic,
                "--opponent-profile", LocalAiProfiles.Basic,
                "--model-dir", cleanModelDir,
                "--output", Path.Combine(tempRoot, "neg-no-disable-cheats-out"),
            },
            expectedExitCode: 2,
            caseName: "onnx_requires_disable_ai_cheats",
            forbiddenOutputDir: Path.Combine(tempRoot, "neg-no-disable-cheats-out"));

        await ExpectPairedBatchRejectionAsync(
            new[]
            {
                "--run-pairs", "1",
                "--candidate-profile", Program.OnnxCpuProfile,
                "--control-profile", LocalAiProfiles.Basic,
                "--opponent-profile", Program.OnnxCpuProfile,
                "--disable-ai-cheats",
                "--model-dir", cleanModelDir,
                "--output", Path.Combine(tempRoot, "neg-onnx-opponent-out"),
            },
            expectedExitCode: 2,
            caseName: "onnx_opponent_rejected",
            forbiddenOutputDir: Path.Combine(tempRoot, "neg-onnx-opponent-out"));

        await ExpectPairedBatchRejectionAsync(
            new[]
            {
                "--run-pairs", "1",
                "--candidate-profile", Program.OnnxCpuProfile,
                "--control-profile", Program.OnnxCpuProfile,
                "--opponent-profile", LocalAiProfiles.Basic,
                "--disable-ai-cheats",
                "--model-dir", cleanModelDir,
                "--output", Path.Combine(tempRoot, "neg-onnx-control-out"),
            },
            expectedExitCode: 2,
            caseName: "onnx_control_rejected",
            forbiddenOutputDir: Path.Combine(tempRoot, "neg-onnx-control-out"));

        // 13. D-1-02 out-of-scope ONNX CLI options rejected on --rounds and --export-dataset.
        if (Program.RunnerOptions.Parse(new[] { "--rounds", "1", "--model-dir", cleanModelDir }) != null)
        {
            throw new InvalidOperationException("Single-mode --rounds unexpectedly accepted --model-dir.");
        }

        if (Program.RunnerOptions.Parse(new[] { "--export-dataset", Path.Combine(tempRoot, "neg-ds-out"), "--run-pairs", "1", "--model-dir", cleanModelDir }) != null)
        {
            throw new InvalidOperationException("Dataset export unexpectedly accepted --model-dir.");
        }
    }

    private static async Task ExpectPairedBatchRejectionAsync(
        string[] args,
        int expectedExitCode,
        string caseName,
        string forbiddenOutputDir)
    {
        Program.RunnerOptions? opts = Program.RunnerOptions.Parse(args);
        if (opts == null)
        {
            throw new InvalidOperationException($"Failed to parse options for '{caseName}'.");
        }

        int exit = await Program.RunPairedBatchAsync(opts).ConfigureAwait(false);
        if (exit != expectedExitCode)
        {
            throw new InvalidOperationException($"Case '{caseName}' exited {exit}, expected {expectedExitCode}.");
        }

        if (Directory.Exists(forbiddenOutputDir))
        {
            throw new InvalidOperationException($"Case '{caseName}' unexpectedly created output directory '{forbiddenOutputDir}'.");
        }
    }

    private static string ResolveRepoRootFromPath(string startDir)
    {
        string dir = startDir;
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "dotnet", "Mahjong.sln")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir) ?? string.Empty;
        }

        throw new DirectoryNotFoundException("Could not locate repo root from: " + startDir);
    }

    private static async Task VerifyOutputDirectoryProtectionAsync(string cleanModelDir, string tempRoot)
    {
        string occupiedDir = Path.Combine(tempRoot, "occupied-output");
        Directory.CreateDirectory(occupiedDir);
        string sentinelPath = Path.Combine(occupiedDir, "sentinel.txt");
        const string sentinelContent = "original-evidence-do-not-overwrite";
        File.WriteAllText(sentinelPath, sentinelContent, new UTF8Encoding(false));
        string beforeSha = OnnxCandidateModelLoader.ComputeFileSha256(sentinelPath);

        Program.RunnerOptions? opts = Program.RunnerOptions.Parse(new[]
        {
            "--run-pairs", "1",
            "--candidate-profile", Program.OnnxCpuProfile,
            "--control-profile", LocalAiProfiles.Basic,
            "--opponent-profile", LocalAiProfiles.Basic,
            "--disable-ai-cheats",
            "--model-dir", cleanModelDir,
            "--output", occupiedDir,
        });
        if (opts == null)
        {
            throw new InvalidOperationException("Failed to parse options for output protection test.");
        }

        int exit = await Program.RunPairedBatchAsync(opts).ConfigureAwait(false);
        if (exit != 2)
        {
            throw new InvalidOperationException($"Expected exit 2 for occupied output dir, got {exit}.");
        }

        string afterSha = OnnxCandidateModelLoader.ComputeFileSha256(sentinelPath);
        if (!string.Equals(beforeSha, afterSha, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Occupied output directory sentinel file was modified.");
        }
    }

    private static async Task VerifyRuntimeFaultAndRecoveryAsync(ValidatedOnnxSessionHandle validated, string tempRoot)
    {
        string saveDir = Path.Combine(tempRoot, "runtime-fault-room");
        Directory.CreateDirectory(saveDir);
        var observer = new RecordingObserver();
        var faultSession = new ScriptedFaultOnnxSession(validated.Session);
        var env = new DeterministicDeterministicEnv(0xA1B2C3D40001UL);

        var hostOptions = BuildNoCheatModelHostOptions(
            saveDir,
            "onnx-fault-room",
            env.Create(),
            validated.Info.ModelId,
            faultSession,
            observer);

        LocalRoundSummary summary;
        AiInferenceMetricsSnapshot? postMetrics;
        IReadOnlyList<LocalAiSeatBindingSnapshot> bindings;
        LocalTableRoom? room = null;
        try
        {
            room = await LocalTableHost.OpenRoomAsync(hostOptions, CancellationToken.None).ConfigureAwait(false);
            bindings = room.GetAiSeatBindings();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            summary = await WaitForTerminalAsync(saveDir, timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            if (room != null)
            {
                await room.DisposeAsync().ConfigureAwait(false);
            }
        }

        postMetrics = room.GetAiInferenceMetrics() ?? throw new InvalidOperationException("Missing post-shutdown metrics on fault test.");
        AssertConservedNoCheatRound(summary, bindings);

        LocalAiDecisionRecord[] records = observer.Snapshot();
        int backendFallbacks = records.Count(r => r.Seat == 0 && r.DecisionKind == "ordinary-fallback" && r.ReasonCode == "INJECTED_BACKEND_FAULT");
        int nanFallbacks = records.Count(r => r.Seat == 0 && r.DecisionKind == "ordinary-fallback" && r.ReasonCode == "NON_FINITE_MODEL_OUTPUT");
        if (backendFallbacks < 1 || nanFallbacks < 1)
        {
            throw new InvalidOperationException($"Expected backend fault & NaN fallbacks in decision records (backend={backendFallbacks}, nan={nanFallbacks}).");
        }

        if (postMetrics.BackendErrorFallbackCount < 1 ||
            postMetrics.InvalidOutputFallbackCount < 1 ||
            postMetrics.ModelSucceededCount < 1)
        {
            throw new InvalidOperationException($"Unexpected fault test metrics: err={postMetrics.BackendErrorFallbackCount}, nan={postMetrics.InvalidOutputFallbackCount}, ok={postMetrics.ModelSucceededCount}.");
        }

        AssertPostShutdownClean(postMetrics);
    }

    private static async Task VerifyRuntimeSoftTimeoutAndLateDiscardAsync(ValidatedOnnxSessionHandle validated, string tempRoot)
    {
        string saveDir = Path.Combine(tempRoot, "runtime-soft-timeout-room");
        Directory.CreateDirectory(saveDir);
        var observer = new RecordingObserver();
        var clock = new ControllableMonotonicClock();
        var timeoutSession = new ScriptedSoftTimeoutOnnxSession(validated.Session, clock);
        var env = new DeterministicDeterministicEnv(0xA1B2C3D40002UL, clock);

        var hostOptions = BuildNoCheatModelHostOptions(
            saveDir,
            "onnx-soft-timeout-room",
            env.Create(),
            validated.Info.ModelId,
            timeoutSession,
            observer);

        LocalRoundSummary summary;
        IReadOnlyList<LocalAiSeatBindingSnapshot> bindings;
        LocalTableRoom? room = null;
        try
        {
            room = await LocalTableHost.OpenRoomAsync(hostOptions, CancellationToken.None).ConfigureAwait(false);
            bindings = room.GetAiSeatBindings();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            summary = await WaitForTerminalAsync(saveDir, timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            if (room != null)
            {
                await room.DisposeAsync().ConfigureAwait(false);
            }
        }

        AiInferenceMetricsSnapshot postMetrics = room.GetAiInferenceMetrics()
            ?? throw new InvalidOperationException("Missing post-shutdown metrics on soft-timeout test.");
        AssertConservedNoCheatRound(summary, bindings);

        LocalAiDecisionRecord[] records = observer.Snapshot();
        int softTimeoutRecords = records.Count(r => r.Seat == 0 && r.DecisionKind == "ordinary-fallback" && r.ReasonCode == "SOFT_TIMEOUT");
        if (softTimeoutRecords < 1 || postMetrics.SoftTimeoutCount < 1 || postMetrics.ModelSucceededCount < 1)
        {
            throw new InvalidOperationException(
                $"Expected soft-timeout fallback and real model continuation (records={softTimeoutRecords}, softTimeout={postMetrics.SoftTimeoutCount}, succeeded={postMetrics.ModelSucceededCount}).");
        }

        if (timeoutSession.FirstCallTerminationObserved != 1)
        {
            throw new InvalidOperationException("Expected first soft-timed-out ONNX call to observe cancelHandle.IsTerminationRequested.");
        }

        AssertPostShutdownClean(postMetrics);
    }

    private static async Task VerifyAuthoritativeDeadlineTimeoutDefaultAsync(ValidatedOnnxSessionHandle validated, string tempRoot)
    {
        string saveDir = Path.Combine(tempRoot, "runtime-auth-timeout-room");
        Directory.CreateDirectory(saveDir);
        var observer = new RecordingObserver();
        var clock = new ControllableMonotonicClock();
        var authTimeoutSession = new ScriptedAuthoritativeTimeoutOnnxSession(validated.Session, clock);
        var env = new DeterministicDeterministicEnv(0xA1B2C3D40003UL, clock);

        var hostOptions = BuildNoCheatModelHostOptions(
            saveDir,
            "onnx-auth-timeout-room",
            env.Create(),
            validated.Info.ModelId,
            authTimeoutSession,
            observer);

        LocalRoundSummary summary;
        IReadOnlyList<LocalAiSeatBindingSnapshot> bindings;
        LocalTableRoom? room = null;
        try
        {
            room = await LocalTableHost.OpenRoomAsync(hostOptions, CancellationToken.None).ConfigureAwait(false);
            bindings = room.GetAiSeatBindings();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            summary = await WaitForTerminalAsync(saveDir, timeout.Token).ConfigureAwait(false);
        }
        finally
        {
            if (room != null)
            {
                await room.DisposeAsync().ConfigureAwait(false);
            }
        }

        AiInferenceMetricsSnapshot postMetrics = room.GetAiInferenceMetrics()
            ?? throw new InvalidOperationException("Missing post-shutdown metrics on authoritative deadline test.");
        AssertConservedNoCheatRound(summary, bindings);

        LocalAiDecisionRecord[] records = observer.Snapshot();
        LocalAiDecisionRecord? timeoutRec = records.FirstOrDefault(r =>
            r.Seat == 0 &&
            r.DecisionKind == "timeout-default" &&
            r.Status == "accepted" &&
            r.IsDefaultResolution);
        if (timeoutRec == null || postMetrics.AuthoritativeDeadlineReachedCount < 1 || postMetrics.ModelSucceededCount < 1)
        {
            throw new InvalidOperationException(
                $"Expected authoritative timeout-default resolution + real model continuation (recordFound={timeoutRec != null}, authDeadlineCount={postMetrics.AuthoritativeDeadlineReachedCount}, modelOk={postMetrics.ModelSucceededCount}).");
        }

        AssertPostShutdownClean(postMetrics);
    }

    private static LocalTableHostOptions BuildNoCheatModelHostOptions(
        string saveDir,
        string roomId,
        LocalHostEnvironment env,
        string modelId,
        IModelInferenceSession session,
        ILocalAiDecisionObserver observer)
    {
        var noCheat = new AiCheatPolicy(enabled: false, maxSpendPerRound: 0, reservePoints: 0);
        return new LocalTableHostOptions
        {
            SaveDirectory = saveDir,
            RoomId = roomId,
            RulesetVersion = 1,
            OwnerInstanceId = "onnx-paired-selftest",
            LeaseDuration = TimeSpan.FromMinutes(10),
            AutoFlushInterval = TimeSpan.FromMilliseconds(250),
            Environment = env,
            SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()),
            CharacterIds = new[]
            {
                Mahjong.Domain.Cheat.PlayerCharacterIds.Octopus,
                Mahjong.Domain.Cheat.PlayerCharacterIds.Octopus,
                Mahjong.Domain.Cheat.PlayerCharacterIds.Octopus,
                Mahjong.Domain.Cheat.PlayerCharacterIds.Octopus,
            },
            Ai = new LocalAiOptions
            {
                Seed = 0xCAFEBABE0001UL,
                ModelSession = session,
                SeatProfiles = new[]
                {
                    CharacterAiProfile.CreateModel(Program.OnnxCpuProfile, CharacterStyle.Neutral, noCheat, modelId, LocalAiProfiles.Basic, 101UL),
                    CharacterAiProfile.CreateBasic(LocalAiProfiles.Basic, CharacterStyle.Neutral, noCheat, 202UL),
                    CharacterAiProfile.CreateBasic(LocalAiProfiles.Basic, CharacterStyle.Neutral, noCheat, 303UL),
                    CharacterAiProfile.CreateBasic(LocalAiProfiles.Basic, CharacterStyle.Neutral, noCheat, 404UL),
                },
            },
            AiDecisionObserver = observer,
        };
    }

    private static void AssertConservedNoCheatRound(LocalRoundSummary summary, IReadOnlyList<LocalAiSeatBindingSnapshot> bindings)
    {
        if (!summary.Finished || !summary.WallConserved || summary.WallAssignedCount != 136 || summary.ConservationErrors.Count != 0)
        {
            throw new InvalidOperationException(
                $"Round conservation failed: finished={summary.Finished}, wall={summary.WallAssignedCount}, conserved={summary.WallConserved}, errs=[{string.Join("; ", summary.ConservationErrors)}]");
        }

        if (summary.FinalScores.Count != 4 || summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000L != 100_000L)
        {
            throw new InvalidOperationException("Point conservation failed.");
        }

        if (summary.SeatCheatUsage.Count != 0 || summary.CheatBalances.Any(b => b != 120))
        {
            throw new InvalidOperationException("Expected 0 cheat usage on no-cheat round.");
        }

        if (bindings.Count != 4 || !bindings[0].UsesModelInference || bindings[0].IsDegradedFallback || bindings.Skip(1).Any(b => b.UsesModelInference))
        {
            throw new InvalidOperationException("Seat binding isolation mismatch.");
        }
    }

    private static void AssertPostShutdownClean(AiInferenceMetricsSnapshot m)
    {
        if (m.InUseSlotCount != 0 ||
            m.CancelledPendingExitSlotCount != 0 ||
            m.ShutdownTimedOutWorkersCount != 0 ||
            m.AvailableSlotCount != m.MaxConcurrentWorkers)
        {
            throw new InvalidOperationException(
                $"Post-shutdown scheduler not clean: avail={m.AvailableSlotCount}/{m.MaxConcurrentWorkers}, inUse={m.InUseSlotCount}, pendingExit={m.CancelledPendingExitSlotCount}, shutdownTimeouts={m.ShutdownTimedOutWorkersCount}.");
        }
    }

    private static async Task<LocalRoundSummary> WaitForTerminalAsync(string saveDir, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                LocalRoundSummary summary = await LocalTableHost.GetRoundSummaryAsync(saveDir, ct).ConfigureAwait(false);
                if (summary.Finished)
                {
                    return summary;
                }
            }
            catch (LocalTableException ex) when (ex.ErrorKind == LocalTableErrorKind.Unavailable)
            {
            }

            await Task.Delay(20, ct).ConfigureAwait(false);
        }
    }

    private static async Task ExpectValidationFailureAsync(
        OnnxCandidateLoadRequest request,
        int expectedExitCode,
        string expectedSubstring,
        string caseName)
    {
        try
        {
            using ValidatedOnnxSessionHandle unexpected = await OnnxCandidateModelLoader.ValidateAndLoadAsync(request).ConfigureAwait(false);
            throw new InvalidOperationException($"Negative case '{caseName}' unexpectedly succeeded.");
        }
        catch (OnnxModelValidationException ex)
        {
            if (ex.ExitCode != expectedExitCode)
            {
                throw new InvalidOperationException($"Negative case '{caseName}' exited {ex.ExitCode}, expected {expectedExitCode}: {ex.Message}");
            }

            if (!ex.Message.Contains(expectedSubstring, StringComparison.Ordinal))
            {
                throw new InvalidOperationException($"Negative case '{caseName}' message '{ex.Message}' did not contain '{expectedSubstring}'.");
            }
        }
    }

    private static string CreateTempManifestCopy(
        string cleanManifestPath,
        string cleanOnnxPath,
        string tempRoot,
        string folderName,
        Action<JsonNode> mutate)
    {
        string dir = Path.Combine(tempRoot, folderName);
        Directory.CreateDirectory(dir);
        File.Copy(cleanOnnxPath, Path.Combine(dir, "mahjong_preflight_v1.onnx"), overwrite: true);
        JsonNode root = JsonNode.Parse(File.ReadAllText(cleanManifestPath, Encoding.UTF8))
            ?? throw new InvalidOperationException("Failed to parse clean manifest.");
        mutate(root);
        File.WriteAllText(Path.Combine(dir, "model_manifest.v1.json"), root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
        return dir;
    }

    private static string ResolveRepoRoot()
    {
        string dir = Directory.GetCurrentDirectory();
        for (int i = 0; i < 8 && !string.IsNullOrEmpty(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "dotnet", "Mahjong.sln")))
            {
                return dir;
            }

            dir = Path.GetDirectoryName(dir) ?? string.Empty;
        }

        throw new DirectoryNotFoundException("Could not locate repo root containing dotnet/Mahjong.sln.");
    }
}
