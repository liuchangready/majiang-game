using System;
using System.Collections;
using System.IO;
using Mahjong.Unity.AiPreflight;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Mahjong.Unity.Tests.PlayMode
{
    [Category("M205Preflight")]
    public class M205SentisPreflightPlayModeTests
    {
        [UnityTest]
        public IEnumerator M205_Sentis_PlayMode_Scheduler_LiveHost_And_Benchmark_Passes()
        {
            if (Environment.GetEnvironmentVariable("MAHJONG_M205_RUN_PREFLIGHT") != "1")
                Assert.Ignore("Set MAHJONG_M205_RUN_PREFLIGHT=1 to run the M2-05 Sentis integration preflight.");

            string outDir = Environment.GetEnvironmentVariable("MAHJONG_M205_PLAYMODE_OUT");
            Assert.That(outDir, Is.Not.Null.And.Not.Empty, "The isolated runner must supply an exclusive preflight output directory.");

            M205SentisPreflightSummary result = null;
            yield return M205SentisPreflightRunner.RunCoroutine(
                outDir,
                "unity_editor_playmode",
                benchmarkIterations: 200,
                runAsyncSchedulerAndLiveHost: true,
                summary => result = summary);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Passed, Is.True, result.FailureReason);
            Assert.That(result.GlobalMaxAbsDiff, Is.LessThanOrEqualTo(1e-4));
            Assert.That(result.LiveLocalHostPassed, Is.True);
            Assert.That(result.LiveLocalHostWallAssigned, Is.EqualTo(136));
            Assert.That(result.LiveLocalHostSeat0ModelAccepted, Is.GreaterThan(0));
            Assert.That(result.ForwardStats.AllocCounterStatus, Is.EqualTo("MEASURED"));
            Assert.That(result.ForwardStats.AllocPositiveControlPassed, Is.True);
            Assert.That(result.ForwardStats.GcAllocatedBytesPerCall.HasValue, Is.True);
        }
    }
}
