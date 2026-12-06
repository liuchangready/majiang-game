#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Mahjong.Unity.AiPreflight;
using Mahjong.Unity.App;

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
    }
}
