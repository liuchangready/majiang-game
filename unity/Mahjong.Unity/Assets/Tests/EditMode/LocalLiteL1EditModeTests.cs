#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Mahjong.Unity.AiPreflight;
using Mahjong.Unity.App;
using UnityEngine;
using UnityEngine.TestTools;

namespace Mahjong.Unity.Tests.EditMode
{
    [TestFixture]
    public sealed class LocalLiteL1EditModeTests
    {
        private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), "MJL1E_" + Guid.NewGuid().ToString("N").Substring(0, 8));

        [TearDown]
        public void CleanupTempDirs()
        {
            try
            {
                if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true);
            }
            catch
            {
            }
        }

        [Test]
        public void AppConfig_Default_LeavesLocalLiteL1DisabledAndSeedUnset()
        {
            var cfg = new AppConfig();
            Assert.IsFalse(cfg.enableLocalLiteL1);
            Assert.IsFalse(cfg.localLiteValidationMode);
            Assert.IsFalse(cfg.localLiteRequireTrustedBinding);
            Assert.IsFalse(cfg.hasLocalLiteSeed);
            Assert.IsFalse(cfg.localLiteCaptureTelemetry);
            Assert.AreEqual(0, cfg.localLiteL1InjectTimeoutCount);
            Assert.AreEqual(30.0, cfg.localLiteL1MaxSoftBudgetMs, 1e-6);
            Assert.AreEqual(22.0, cfg.localLiteL1SubmitReserveMs, 1e-6);
        }

        [Test]
        public void LoadAndWarmup_WhenDisabled_ConfiguresBasicWithNoModelAndNoCheats()
        {
            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = false
            });

            Assert.IsFalse(result.Enabled);
            Assert.IsFalse(result.Loaded);
            Assert.AreEqual("DISABLED", result.Status);
            Assert.AreEqual(string.Empty, result.FallbackReason);

            LocalLiteL1RoomDiagnosticsSnapshot diag = LocalLiteL1Runtime.CaptureRoomDiagnostics(null, result, null);
            Assert.IsFalse(diag.L1Enabled);
            Assert.IsFalse(diag.L1Loaded);
            Assert.AreEqual("DISABLED", diag.L1Status);
        }

        [Test]
        public void LoadAndWarmup_MissingStreamingDirectory_DegradesToBasicWithExplicitReason()
        {
            string saRoot = NewStreamingDir();
            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1_MissingDir",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MANIFEST_MISSING");
        }

        [Test]
        public void LoadAndWarmup_InvalidManifestJson_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            string modelDir = Path.Combine(saRoot, "LocalLiteL1");
            Directory.CreateDirectory(modelDir);
            File.WriteAllText(Path.Combine(modelDir, "model_manifest.v1.json"), "{ invalid-json", Encoding.UTF8);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MANIFEST_INVALID");
        }

        [Test]
        public void LoadAndWarmup_SchemaVersionMismatch_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "wrong-manifest-schema", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "m-test", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MANIFEST_SCHEMA_INCOMPATIBLE");
        }

        [Test]
        public void LoadAndWarmup_ContractVersionMismatch_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: "wrong-schema-v0", rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "m-test", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "CONTRACT_VERSION_INCOMPATIBLE");
        }

        [Test]
        public void LoadAndWarmup_RulesetVersionMismatch_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v99-unknown", rulesetNum: 99, modelId: "m-test", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "RULESET_VERSION_INCOMPATIBLE");
        }

        [Test]
        public void LoadAndWarmup_ExpectedModelVersionMismatch_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "m-actual", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                ExpectedModelVersion = "m-expected-other",
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MODEL_VERSION_MISMATCH");
        }

        [Test]
        public void LoadAndWarmup_MissingResourceModelAsset_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            string uniqueResDir = "L1NoRes_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            WriteManifestAndOnnx(saRoot, uniqueResDir, manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "m-test", onnxName: "missing.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = uniqueResDir,
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MODEL_MISSING");
        }

        [Test]
        public void LoadAndWarmup_InvalidResourceDirectoryTraversal_DegradesToBasic()
        {
            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "../EscapeDir"
            });

            AssertDegradedHostOptions(result, "INVALID_RESOURCE_DIR");
        }

        [Test]
        public void LoadAndWarmup_RequireTrustedBindingMissing_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                RequireTrustedBinding = true,
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "TRUSTED_BINDING_MISSING");
        }

        [Test]
        public void LoadAndWarmup_TrustedBindingResourceDirMismatch_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "OtherDir", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "m-trusted", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "OtherDir",
                TrustedBindingOverride = new LocalLiteL1TrustedBinding
                {
                    ResourceDirectory = "LocalLiteL1",
                    ModelId = "m-trusted",
                    OnnxFileName = "m.onnx",
                    OnnxSha256 = Sha256Hex(onnxBytes),
                    OnnxSizeBytes = onnxBytes.Length
                },
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "TRUSTED_RESOURCE_DIR_MISMATCH");
        }

        [Test]
        public void LoadAndWarmup_TrustedBindingModelVersionTamperedWithoutCliFlag_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "tampered-id", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                ExpectedModelVersion = null,
                TrustedBindingOverride = new LocalLiteL1TrustedBinding
                {
                    ResourceDirectory = "LocalLiteL1",
                    ModelId = "trusted-id",
                    OnnxFileName = "m.onnx",
                    OnnxSha256 = Sha256Hex(onnxBytes),
                    OnnxSizeBytes = onnxBytes.Length
                },
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "MODEL_VERSION_MISMATCH");
        }

        [Test]
        public void LoadAndWarmup_TrustedBindingManifestHashTampered_DegradesToBasic()
        {
            string saRoot = NewStreamingDir();
            byte[] onnxBytes = Encoding.UTF8.GetBytes("dummy-onnx-content");
            WriteManifestAndOnnx(saRoot, "LocalLiteL1", manifestSchemaVersion: "ai-model-manifest-v1", schemaVersion: DefaultSchemaVersion(), rulesetVersion: "v5-riichi-standard-1", rulesetNum: 1, modelId: "trusted-id", onnxName: "m.onnx", onnxSha: Sha256Hex(onnxBytes), onnxBytes: onnxBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "LocalLiteL1",
                TrustedBindingOverride = new LocalLiteL1TrustedBinding
                {
                    ResourceDirectory = "LocalLiteL1",
                    ModelId = "trusted-id",
                    OnnxFileName = "m.onnx",
                    OnnxSha256 = Sha256Hex(onnxBytes),
                    OnnxSizeBytes = onnxBytes.Length,
                    ManifestSha256 = new string('a', 64)
                },
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "TRUSTED_MANIFEST_HASH_MISMATCH");
        }

        [Test]
        public void LoadAndWarmup_CompiledModelFingerprintMismatch_DegradesToBasic()
        {
            UnityEngine.Object? manifestRes = UnityEngine.Resources.Load("M205Preflight/model_manifest.v1");
            if (manifestRes == null)
            {
                Assert.Inconclusive("M205Preflight fixture is absent.");
                return;
            }

            string onnxPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            byte[] onnxBytes = File.ReadAllBytes(onnxPath);
            string onnxSha = Sha256Hex(onnxBytes);
            string saRoot = NewStreamingDir();
            WriteManifestAndOnnx(
                saRoot,
                "M205Preflight",
                manifestSchemaVersion: "ai-model-manifest-v1",
                schemaVersion: DefaultSchemaVersion(),
                rulesetVersion: "v5-riichi-standard-1",
                rulesetNum: 1,
                modelId: "mahjong-preflight-small-fp32-v1",
                onnxName: "mahjong_preflight_v1.onnx",
                onnxSha: onnxSha,
                onnxBytes: onnxBytes);
            byte[] manifestBytes = File.ReadAllBytes(Path.Combine(saRoot, "M205Preflight", "model_manifest.v1.json"));
            string manifestSha = Sha256Hex(manifestBytes);

            using LocalLiteL1LoadResult result = LocalLiteL1Runtime.LoadAndWarmup(new LocalLiteL1Config
            {
                Enabled = true,
                ResourceDirectory = "M205Preflight",
                TrustedBindingOverride = new LocalLiteL1TrustedBinding
                {
                    ResourceDirectory = "M205Preflight",
                    ModelId = "mahjong-preflight-small-fp32-v1",
                    OnnxFileName = "mahjong_preflight_v1.onnx",
                    OnnxSizeBytes = onnxBytes.LongLength,
                    OnnxSha256 = onnxSha,
                    ManifestSha256 = manifestSha,
                    CompiledModelFingerprintSha256 = new string('f', 64)
                },
                StreamingAssetsRootOverrideForTest = saRoot
            });

            AssertDegradedHostOptions(result, "COMPILED_MODEL_MISMATCH");
        }

        [Test]
        public void ComputeModelFingerprint_DenseFusedActivationChange_ChangesHash()
        {
            SentisModelInferenceSession.CompareDenseFusedActivationFingerprintsForTest(
                out string toStringNone,
                out string toStringRelu,
                out string fpNone,
                out string fpRelu);

            Assert.IsTrue(toStringNone.StartsWith("Dense", StringComparison.Ordinal), "Expected Dense op: " + toStringNone);
            Assert.IsTrue(toStringRelu.StartsWith("Dense", StringComparison.Ordinal), "Expected Dense op: " + toStringRelu);
            Assert.AreNotEqual(fpNone, fpRelu, "Compiled model fingerprint must change when Dense fusedActivation changes.");
        }

        [Test]
        public void ComputeModelFingerprint_MultiOutputAndModelAssetBytes_DetectMutation()
        {
            bool hasAsset = SentisModelInferenceSession.TryInspectMultiOutputAndModelAssetFingerprintForTest(
                "M205Preflight/mahjong_preflight_v1",
                out string fpSingle,
                out string fpMulti,
                out string writerSavedAssetSha,
                out string computedAssetFp);

            Assert.AreNotEqual(fpSingle, fpMulti, "Model fingerprint must change when outputs change.");
            if (!hasAsset)
            {
                Assert.Inconclusive("M205Preflight fixture is absent.");
                return;
            }

            Assert.AreEqual(writerSavedAssetSha, computedAssetFp, "ModelAsset fingerprint must equal SHA-256 of ModelWriter.Save bytes.");
        }

        private string NewStreamingDir()
        {
            string dir = Path.Combine(_tempRoot, Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string DefaultSchemaVersion() => "ai-tensor-contract-v1";

        private static void AssertDegradedHostOptions(LocalLiteL1LoadResult result, string expectedReason)
        {
            Assert.IsTrue(result.Enabled);
            Assert.IsFalse(result.Loaded);
            Assert.AreEqual("DEGRADED_TO_BASIC", result.Status);
            Assert.AreEqual(expectedReason, result.FallbackReason);

            LocalLiteL1RoomDiagnosticsSnapshot diag = LocalLiteL1Runtime.CaptureRoomDiagnostics(null, result, null);
            Assert.IsTrue(diag.L1Enabled);
            Assert.IsFalse(diag.L1Loaded);
            Assert.AreEqual("DEGRADED_TO_BASIC", diag.L1Status);
            Assert.AreEqual(expectedReason, diag.L1FallbackReason);
        }

        private static void WriteManifestAndOnnx(
            string saRoot,
            string relDir,
            string manifestSchemaVersion,
            string schemaVersion,
            string rulesetVersion,
            int rulesetNum,
            string modelId,
            string onnxName,
            string onnxSha,
            byte[] onnxBytes)
        {
            string dir = Path.Combine(saRoot, relDir);
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, onnxName), onnxBytes);
            string json = $@"{{
  ""schema_version"": ""{manifestSchemaVersion}"",
  ""model_id"": ""{modelId}"",
  ""contract"": {{
    ""schema_version"": ""{schemaVersion}"",
    ""layout_version"": 1,
    ""feature_version"": 1,
    ""capability_contract_version"": 1,
    ""ruleset_version"": ""{rulesetVersion}"",
    ""ruleset_version_number"": {rulesetNum}
  }},
  ""onnx_artifact"": {{
    ""file"": ""{onnxName}"",
    ""size_bytes"": {onnxBytes.Length},
    ""sha256"": ""{onnxSha}""
  }}
}}";
            File.WriteAllText(Path.Combine(dir, "model_manifest.v1.json"), json, new UTF8Encoding(false));
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(bytes);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        [Test]
        public void OrtModelInferenceSession_PlatformPredicate_ExcludesNonWindowsHostAndWin64TargetLeak()
        {
            Assert.IsFalse(OrtModelInferenceSession.EvaluateNativePlatformSupport(
                isWindowsOs: false, is64BitProcess: true, inUnityEditor: true, isWindowsEditor: false, isWindowsStandalonePlayer: true));
            Assert.IsFalse(OrtModelInferenceSession.EvaluateNativePlatformSupport(
                isWindowsOs: false, is64BitProcess: true, inUnityEditor: false, isWindowsEditor: false, isWindowsStandalonePlayer: false));
            Assert.IsFalse(OrtModelInferenceSession.EvaluateNativePlatformSupport(
                isWindowsOs: true, is64BitProcess: false, inUnityEditor: true, isWindowsEditor: true, isWindowsStandalonePlayer: true));
            Assert.IsTrue(OrtModelInferenceSession.EvaluateNativePlatformSupport(
                isWindowsOs: true, is64BitProcess: true, inUnityEditor: true, isWindowsEditor: true, isWindowsStandalonePlayer: false));
            Assert.IsTrue(OrtModelInferenceSession.EvaluateNativePlatformSupport(
                isWindowsOs: true, is64BitProcess: true, inUnityEditor: false, isWindowsEditor: false, isWindowsStandalonePlayer: true));
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void OrtModelInferenceSession_ProbeAndRejectInvalidOnnx()
        {
            Assert.IsTrue(OrtModelInferenceSession.IsNativeSupportedOnCurrentPlatform());
            Assert.IsTrue(OrtModelInferenceSession.TryProbeRuntime(out string version, out string err), "TryProbeRuntime failed: " + err);
            Assert.IsFalse(string.IsNullOrWhiteSpace(version));

            Assert.Throws<ArgumentException>(() => new OrtModelInferenceSession(Array.Empty<byte>(), "m-empty"));
            Assert.Throws<InvalidOperationException>(() => new OrtModelInferenceSession(Encoding.UTF8.GetBytes("not-a-valid-onnx-model"), "m-bad"));
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void OrtModelInferenceSession_ExecutesOffMainThread_AndHonorsCancelAndDispose()
        {
            string onnxPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            Assert.IsTrue(File.Exists(onnxPath), "Missing M205Preflight onnx fixture: " + onnxPath);
            byte[] onnxBytes = File.ReadAllBytes(onnxPath);

            OrtModelInferenceSession.OrtSelfTestOutcome res = OrtModelInferenceSession.RunSelfTestForTest(onnxBytes, "mahjong-preflight-v1");
            Assert.AreEqual("Succeeded", res.BgStatus);
            Assert.AreEqual(0.0, res.DispatchWaitMs, 1e-6);
            Assert.Greater(res.ExecuteMs, 0.0);
            Assert.IsTrue(res.ValueIsFinite);
            Assert.AreEqual("Cancelled", res.CancelledStatus);
            Assert.IsTrue(res.DisposedFlagsClean);
            Assert.AreEqual("Failed", res.PostDisposeStatus);
            Assert.AreEqual("SESSION_DISPOSED", res.PostDisposeReasonCode);
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void OrtModelInferenceSession_BlockedNativeRun_DisposeReturnsImmediately_AndReleasesOnceAfterExit()
        {
            string onnxPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            Assert.IsTrue(File.Exists(onnxPath), "Missing M205Preflight onnx fixture: " + onnxPath);
            byte[] onnxBytes = File.ReadAllBytes(onnxPath);

            OrtModelInferenceSession.OrtBlockedDisposeSelfTestOutcome res =
                OrtModelInferenceSession.RunBlockedDisposeSelfTestForTest(onnxBytes, "mahjong-preflight-v1");
            Assert.AreEqual("Succeeded", res.WarmupStatus);
            Assert.IsTrue(res.DisposeReturnedPromptly, $"Dispose blocked for {res.DisposeElapsedMs:0.0} ms.");
            Assert.IsFalse(res.ReleasedWhileBlocked, "Native buffers must remain alive while native Run is in flight.");
            Assert.IsTrue(res.CancelRequestedWhileBlocked, "Dispose must invoke RunOptionsSetTerminate on active native run.");
            Assert.AreEqual("Cancelled", res.UnblockedOutcomeStatus);
            Assert.IsTrue(res.ReleasedAfterExit, "Worker finally must release native buffers after exit.");
            Assert.IsTrue(res.DrainCompletedAfterExit);
            Assert.AreEqual("Failed", res.PostDisposeStatus);
            Assert.AreEqual("SESSION_DISPOSED", res.PostDisposeReasonCode);
            Assert.AreEqual(1, res.ReleaseSessionCallCount, "ReleaseSession must be called exactly once.");
        }

        [Test]
        [UnityPlatform(RuntimePlatform.WindowsEditor)]
        public void OrtModelInferenceSession_DisposeAtWorkerStateExitHandoff_ReleasesOnceAndNeverMissesCleanup()
        {
            string onnxPath = Path.GetFullPath(Path.Combine(UnityEngine.Application.dataPath, "Resources", "M205Preflight", "mahjong_preflight_v1.onnx"));
            Assert.IsTrue(File.Exists(onnxPath), "Missing M205Preflight onnx fixture: " + onnxPath);
            byte[] onnxBytes = File.ReadAllBytes(onnxPath);

            OrtModelInferenceSession.OrtHandoffDisposeSelfTestOutcome res =
                OrtModelInferenceSession.RunHandoffDisposeSelfTestForTest(onnxBytes, "mahjong-preflight-v1");
            Assert.AreEqual("Succeeded", res.RunStatus);
            Assert.IsTrue(res.IdleDisposeImmediate, "Idle session Dispose must release immediately.");
            Assert.IsTrue(res.DisposeSucceededWhileWorkerHeldExecGate);
            Assert.IsTrue(res.ReleasedAfterDisposeInHandoffWindow, "Dispose during worker state-exit handoff must claim and release native resources.");
            Assert.IsTrue(res.DrainedAfterDisposeInHandoffWindow, "WaitForNativeDrainAsync must report drained=true.");
            Assert.AreEqual(1, res.ReleaseSessionCallCount, "Repeated Dispose must still release native resources exactly once.");
            Assert.IsTrue(res.RepeatedDisposeClean);
        }

        [Test]
        public void GameBootstrapper_FirstWindowFallbackAndPreSubmitInvalidation_ReportExactFirstWindowAndDenominators()
        {
            var rounds = new System.Collections.Generic.List<GameBootstrapper.L1VerifyRoundRecord>
            {
                new GameBootstrapper.L1VerifyRoundRecord
                {
                    RoundIndex = 1,
                    RoomId = "r1",
                    RoundId = "r1-round1",
                    RoomClosedCleanly = true,
                    SessionDisposed = true,
                    RoomOpenToReadyMs = 150.0,
                    Diagnostics = new LocalLiteL1RoomDiagnosticsSnapshot
                    {
                        L1Loaded = true,
                        ColdTotalMs = 30.0,
                        Warmup5SamplesMs = 2.5
                    }
                }
            };

            var samples = new System.Collections.Generic.List<LocalLiteL1TimingSample>
            {
                new LocalLiteL1TimingSample
                {
                    RoundId = "r1-round1",
                    Seat = 1,
                    Phase = "CheatWindow",
                    StateVersion = 1,
                    DecisionId = "d-1",
                    RequestId = "local-ai-1",
                    PolicyKind = "fallback",
                    IsFallback = true,
                    IsSoftTimeout = true,
                    ReasonCode = "SOFT_TIMEOUT",
                    AuthoritativeAccepted = true,
                    ReceiptStatus = "Applied",
                    FrozenToSelectedCandidateMs = 58.2757,
                    TotalWindowWallMs = 139.9514,
                    HasEffectiveDeadline = true,
                    EffectiveDeadlineMillis = 23652,
                    SubmitStartClockMs = 788,
                    SubmitCompleteClockMs = 804,
                    CommitDeadlineMarginMs = 22864,
                    AcceptDeadlineMarginMs = 22848,
                    SubmittedToActor = true
                },
                new LocalLiteL1TimingSample
                {
                    RoundId = "r1-round1",
                    Seat = 3,
                    Phase = "ResponseWindow",
                    StateVersion = 2,
                    DecisionId = "d-2",
                    RequestId = "local-ai-2",
                    PolicyKind = "model",
                    AuthoritativeAccepted = true,
                    ReceiptStatus = "Applied",
                    FrozenToSelectedCandidateMs = 2.7541,
                    TotalWindowWallMs = 52.1285,
                    HasEffectiveDeadline = true,
                    EffectiveDeadlineMillis = 23837,
                    SubmitStartClockMs = 867,
                    SubmitCompleteClockMs = 896,
                    CommitDeadlineMarginMs = 22970,
                    AcceptDeadlineMarginMs = 22941,
                    SubmittedToActor = true
                },
                new LocalLiteL1TimingSample
                {
                    RoundId = "r1-round1",
                    Seat = 2,
                    Phase = "ResponseWindow",
                    StateVersion = 43,
                    DecisionId = "d-43",
                    RequestId = "local-ai-29",
                    PolicyKind = "model",
                    ReasonCode = "STALE_STATE_VERSION",
                    AuthoritativeAccepted = false,
                    ReceiptStatus = "Rejected",
                    FrozenToSelectedCandidateMs = 1.2035,
                    PreSubmitPersistMs = 31.8303,
                    RevalidateMs = 0.5107,
                    AuthoritativeSubmitMs = 0.0,
                    TotalWindowWallMs = 38.6583,
                    HasEffectiveDeadline = true,
                    EffectiveDeadlineMillis = 45559,
                    SubmittedToActor = false
                },
                new LocalLiteL1TimingSample
                {
                    RoundId = "r1-round1",
                    Seat = 0,
                    Phase = "TurnDiscard",
                    StateVersion = 50,
                    DecisionId = "d-50",
                    RequestId = "local-ai-30",
                    PolicyKind = "model",
                    ReasonCode = "ACTOR_REJECTED_TEST",
                    AuthoritativeAccepted = false,
                    ReceiptStatus = "Rejected",
                    FrozenToSelectedCandidateMs = 1.5,
                    AuthoritativeSubmitMs = 5.0,
                    TotalWindowWallMs = 10.0,
                    HasEffectiveDeadline = true,
                    EffectiveDeadlineMillis = 10000,
                    SubmitStartClockMs = 800,
                    SubmitCompleteClockMs = 900,
                    CommitDeadlineMarginMs = 9200,
                    AcceptDeadlineMarginMs = 9100,
                    SubmittedToActor = true
                }
            };

            string json = GameBootstrapper.BuildLocalLiteL1VerifyJson(
                string.Empty,
                1,
                new AppConfig { localLiteMode = true, enableLocalLiteL1 = true },
                rounds,
                samples,
                new[] { 11.1 },
                0,
                0,
                0,
                0);

            StringAssert.Contains("\"req1FrozenToCandidateMs\":58.2757", json);
            StringAssert.Contains("\"req1TotalWindowWallMs\":139.9514", json);
            StringAssert.Contains("\"firstWindow\":{\"roundId\":\"r1-round1\",\"seat\":1,\"phase\":\"CheatWindow\",\"stateVersion\":1,\"decisionId\":\"d-1\",\"requestId\":\"local-ai-1\",\"policyKind\":\"fallback\"", json);
            StringAssert.Contains("\"modelSelectedCount\":3,\"modelAuthoritativeAcceptedCount\":1,\"fallbackCount\":1,\"fallbackAcceptedCount\":1,\"basicCount\":0,\"basicAcceptedCount\":0,\"otherPolicyCount\":0,\"preSubmitInvalidatedCount\":1,\"submittedRejectedCount\":1,\"rejectedCount\":1,\"nonAcceptedCount\":2", json);
            // ModelPostFirst includes local-ai-2, local-ai-29, local-ai-30 (all 3 model samples after allSamples[0]),
            // NEVER dropping local-ai-29 (STALE_STATE_VERSION) or skipping local-ai-2.
            StringAssert.Contains("\"frozenToCandidateModelAllStats\":{\"count\":3,\"minMs\":1.2035", json);
            StringAssert.Contains("\"frozenToCandidateModelPostFirstStats\":{\"count\":3,\"minMs\":1.2035", json);
            StringAssert.Contains("\"frozenToCandidateAllWindowsPostFirstStats\":{\"count\":3,\"minMs\":1.2035", json);
            // Accepted margin stats exclude the unaccepted submitted attempt (9100 ms); rejected attempt is accounted separately.
            StringAssert.Contains("\"deadlineAllCommittedCount\":3,\"deadlineAllAcceptedCount\":2,\"deadlineModelAcceptedCount\":1,\"deadlineAttemptRejectedCount\":1", json);
            StringAssert.Contains("\"acceptDeadlineMarginAllStats\":{\"count\":2,\"minMs\":22848", json);
            StringAssert.Contains("\"attemptDeadlineMarginRejectedStats\":{\"count\":1,\"minMs\":9100", json);
        }
    }
}
