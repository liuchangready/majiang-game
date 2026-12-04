using System;
using System.Collections;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Mahjong.Unity.AiPreflight;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Mahjong.Unity.Tests.EditMode
{
    [Category("M205Preflight")]
    public class M205SentisPreflightEditModeTests
    {
        [Test]
        public void M205_ArgParser_DefaultsOff_And_Parses_Android_Intent_Safely()
        {
            M205PreflightLaunchConfig disabled = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-batchmode" },
                "/data/user/0/com.majiang.game/files",
                isAndroidPlatform: true);
            Assert.That(disabled.Enabled, Is.False);
            Assert.That(disabled.QuitOnFinish, Is.False);
            Assert.That(disabled.Source, Is.EqualTo("disabled"));

            M205PreflightLaunchConfig intentBool = M205PreflightArgParser.Parse(
                Array.Empty<string>(),
                "/sdcard/Android/data/com.majiang.game/files",
                intentBoolPreflight: true,
                intentStrPreflight: null,
                intentStrOutSubdir: "run-android-01",
                intentBoolQuit: true,
                intentUnityExtraString: null,
                isAndroidPlatform: true);
            Assert.That(intentBool.Enabled, Is.True);
            Assert.That(intentBool.QuitOnFinish, Is.True);
            Assert.That(intentBool.Source, Is.EqualTo("android_intent_extra"));
            Assert.That(intentBool.DiagnosticError, Is.Null);
            Assert.That(
                intentBool.OutputDirectory.Replace('\\', '/'),
                Is.EqualTo("/sdcard/Android/data/com.majiang.game/files/m205-sentis-preflight/run-android-01"));

            M205PreflightLaunchConfig rootedUnityArg = M205PreflightArgParser.Parse(
                Array.Empty<string>(),
                "/sdcard/Android/data/com.majiang.game/files",
                intentUnityExtraString: "-m205-sentis-preflight /sdcard/elsewhere -m205-quit",
                isAndroidPlatform: true);
            Assert.That(rootedUnityArg.Enabled, Is.True);
            Assert.That(rootedUnityArg.DiagnosticError, Does.StartWith("INVALID_OUT_SUBDIR_PATH"));

            M205PreflightLaunchConfig intentUnity = M205PreflightArgParser.Parse(
                Array.Empty<string>(),
                "/sdcard/Android/data/com.majiang.game/files",
                intentBoolPreflight: false,
                intentStrPreflight: null,
                intentStrOutSubdir: null,
                intentBoolQuit: null,
                intentUnityExtraString: "-m205-sentis-preflight \"sub/run-02\" -m205-quit",
                isAndroidPlatform: true);
            Assert.That(intentUnity.Enabled, Is.True);
            Assert.That(intentUnity.QuitOnFinish, Is.True);
            Assert.That(intentUnity.Source, Is.EqualTo("android_intent_unity_string"));
            Assert.That(
                intentUnity.OutputDirectory.Replace('\\', '/'),
                Is.EqualTo("/sdcard/Android/data/com.majiang.game/files/m205-sentis-preflight/sub/run-02"));

            M205PreflightLaunchConfig traversalErr = M205PreflightArgParser.Parse(
                Array.Empty<string>(),
                "/sdcard/Android/data/com.majiang.game/files",
                intentBoolPreflight: true,
                intentStrOutSubdir: "../escape",
                isAndroidPlatform: true);
            Assert.That(traversalErr.Enabled, Is.True);
            Assert.That(traversalErr.DiagnosticError, Does.StartWith("INVALID_OUT_SUBDIR_PATH"));

            M205PreflightLaunchConfig missingCliArg = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-m205-sentis-preflight", "-m205-quit" },
                "C:/tmp");
            Assert.That(missingCliArg.Enabled, Is.True);
            Assert.That(missingCliArg.DiagnosticError, Is.EqualTo("MISSING_PREFLIGHT_OUTPUT_ARG"));
        }

        [Test]
        public void M205_Sentis_Validators_Reject_NaN_LongReference_Shape_And_OneUlpPadding()
        {
            Assert.DoesNotThrow(M205SentisPreflightRunner.RunSelfCheckNegativeValidators);
        }

        [Test]
        public void M205_Android_RootedAndTraversalPathsAreRejected()
        {
            foreach (string path in new[] { "/sdcard/elsewhere", "C:/external", "../escape", "run/../escape" })
            {
                M205PreflightLaunchConfig cfg = M205PreflightArgParser.Parse(
                    new[] { "player", "-m205-sentis-preflight", path },
                    "/data/user/0/com.majiang.game/files",
                    isAndroidPlatform: true);
                Assert.That(cfg.Enabled, Is.True);
                Assert.That(cfg.DiagnosticError, Does.StartWith("INVALID_OUT_SUBDIR_PATH"));
            }
        }

        [Test]
        public void M205_Sentis_ValidatorsReject_OutputShapesReferenceSchemaAndCandidateBinding()
        {
            Assert.DoesNotThrow(M205SentisPreflightRunner.RunSelfCheckNegativeValidators);
        }

        [Test]
        public void M205_FrozenDecodeAndModelReferenceIndexContractsAreDistinct()
        {
            Assert.DoesNotThrow(M205SentisPreflightRunner.RunSelfCheckNegativeValidators);
        }

        [Test]
        public void M205_ArgParser_ResourceDirectory_OptIn_And_Rejection()
        {
            M205PreflightLaunchConfig defaultCfg = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-m205-sentis-preflight", "C:/tmp/out", "-m205-quit" },
                "C:/tmp");
            Assert.That(defaultCfg.Enabled, Is.True);
            Assert.That(defaultCfg.DiagnosticError, Is.Null);
            Assert.That(defaultCfg.ResourceDirectory, Is.EqualTo("M205Preflight"));
            Assert.That(defaultCfg.RunSchedulerBenchmark, Is.False);

            M205PreflightLaunchConfig optInCfg = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-m205-sentis-preflight", "C:/tmp/out", "-m205-sentis-resource-dir", "M305L1Preflight", "-m205-sentis-scheduler-bench", "-m205-quit" },
                "C:/tmp");
            Assert.That(optInCfg.Enabled, Is.True);
            Assert.That(optInCfg.DiagnosticError, Is.Null);
            Assert.That(optInCfg.ResourceDirectory, Is.EqualTo("M305L1Preflight"));
            Assert.That(optInCfg.RunSchedulerBenchmark, Is.True);

            M205PreflightLaunchConfig schedOnlyNoTrigger = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-m205-sentis-scheduler-bench" },
                "C:/tmp");
            Assert.That(schedOnlyNoTrigger.Enabled, Is.False);
            Assert.That(schedOnlyNoTrigger.RunSchedulerBenchmark, Is.False);

            M205PreflightLaunchConfig missingResDir = M205PreflightArgParser.Parse(
                new[] { "Mahjong.exe", "-m205-sentis-preflight", "C:/tmp/out", "-m205-sentis-resource-dir", "-m205-quit" },
                "C:/tmp");
            Assert.That(missingResDir.Enabled, Is.True);
            Assert.That(missingResDir.DiagnosticError, Is.EqualTo("MISSING_RESOURCE_DIR_ARG"));

            foreach (string badDir in new[] { "../escape", "C:/abs", "/rooted" })
            {
                M205PreflightLaunchConfig badCfg = M205PreflightArgParser.Parse(
                    new[] { "Mahjong.exe", "-m205-sentis-preflight", "C:/tmp/out", "-m205-sentis-resource-dir", badDir },
                    "C:/tmp");
                Assert.That(badCfg.Enabled, Is.True);
                Assert.That(badCfg.DiagnosticError, Does.StartWith("INVALID_RESOURCE_DIR_PATH"));
            }
        }

        [Test]
        public void M205_Sentis_ValidatorsReject_ManifestAndReferenceIdentityMismatches()
        {
            Assert.DoesNotThrow(M205SentisPreflightRunner.RunManifestAndReferenceIdentityNegativeChecks);
        }

        [UnityTest]
        public IEnumerator M205_Sentis_Onnx_Import_And_EditMode_Preflight_Passes()
        {
            if (Environment.GetEnvironmentVariable("MAHJONG_M205_RUN_PREFLIGHT") != "1")
                Assert.Ignore("Set MAHJONG_M205_RUN_PREFLIGHT=1 to run the M2-05 Sentis integration preflight.");

            Assert.That(
                M205SentisPreflightRunner.VerifyEditorOnnxAssetImport("Assets/Resources/M205Preflight/mahjong_preflight_v1.onnx"),
                Is.True,
                "Expected Sentis ONNXModelImporter to import mahjong_preflight_v1.onnx as ModelAsset with 7 inputs and 3 outputs.");

            string outDir = Environment.GetEnvironmentVariable("MAHJONG_M205_EDITMODE_OUT");
            Assert.That(outDir, Is.Not.Null.And.Not.Empty, "The isolated runner must supply an exclusive preflight output directory.");

            M205SentisPreflightSummary summary = null;
            yield return M205SentisPreflightRunner.RunCoroutine(
                outDir,
                "unity_editor_editmode",
                benchmarkIterations: 100,
                runAsyncSchedulerAndLiveHost: false,
                s => summary = s);

            Assert.That(summary, Is.Not.Null);
            Assert.That(summary.Passed, Is.True, summary.FailureReason);
            Assert.That(summary.GlobalMaxAbsDiff, Is.LessThanOrEqualTo(1e-4));
            Assert.That(summary.ValidSampleCount, Is.EqualTo(12));
            Assert.That(summary.BoundaryNegativeCount, Is.EqualTo(2));
            Assert.That(summary.LayerCount, Is.GreaterThan(0));
            Assert.That(summary.UniqueOperators.Count, Is.GreaterThan(0));
            Assert.That(summary.ForwardStats.AllocCounterStatus, Is.EqualTo("MEASURED"));
            Assert.That(summary.ForwardStats.AllocPositiveControlPassed, Is.True);
            Assert.That(summary.ForwardStats.GcAllocatedBytesPerCall.HasValue, Is.True);
            Assert.That(summary.SchedulerBenchmarkEnabled, Is.False);
            Assert.That(summary.SchedulerStats, Is.Null);

            // Explicit opt-in scheduler benchmark in EditMode (isolated directory)
            M205SentisPreflightSummary schedOptInSummary = null;
            yield return M205SentisPreflightRunner.RunCoroutine(
                outDir + "-sched-optin",
                "unity_editor_editmode",
                benchmarkIterations: 5,
                runAsyncSchedulerAndLiveHost: false,
                resourceDirectory: "M205Preflight",
                runSchedulerBenchmark: true,
                s => schedOptInSummary = s);

            Assert.That(schedOptInSummary, Is.Not.Null);
            Assert.That(schedOptInSummary.Passed, Is.True, schedOptInSummary.FailureReason);
            Assert.That(schedOptInSummary.SchedulerBenchmarkEnabled, Is.True);
            Assert.That(schedOptInSummary.SchedulerStats, Is.Not.Null);
            Assert.That(schedOptInSummary.SchedulerStats.SamplingWindowCallCount, Is.EqualTo(5));

            // Verify exclusive output enforcement: re-running into same outDir must FAIL without altering original SHA-256
            string origSha = ComputeSha256(summary.SummaryJsonPath);
            M205SentisPreflightSummary dupSummary = null;
            yield return M205SentisPreflightRunner.RunCoroutine(
                outDir,
                "unity_editor_editmode",
                benchmarkIterations: 5,
                runAsyncSchedulerAndLiveHost: false,
                s => dupSummary = s);

            Assert.That(dupSummary, Is.Not.Null);
            Assert.That(dupSummary.Passed, Is.False);
            Assert.That(dupSummary.FailureReason, Does.Contain("REFUSE_OVERWRITE_EXISTING_OUTPUT"));
            Assert.That(ComputeSha256(summary.SummaryJsonPath), Is.EqualTo(origSha));
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            byte[] hash = sha.ComputeHash(File.ReadAllBytes(path));
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++) sb.Append(hash[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
