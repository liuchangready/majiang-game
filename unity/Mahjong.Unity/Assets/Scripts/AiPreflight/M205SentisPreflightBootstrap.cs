using System;
using UnityEngine;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class M205SentisPreflightBootstrap : MonoBehaviour
    {
        private M205PreflightLaunchConfig _config;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void OnAfterSceneLoad()
        {
            string[] cliArgs = Environment.GetCommandLineArgs();
            bool? intentBoolPreflight = null;
            string intentStrPreflight = null;
            string intentStrOutSubdir = null;
            bool? intentBoolQuit = null;
            string intentUnityExtraString = null;
            bool isAndroidPlayer = false;

#if UNITY_ANDROID && !UNITY_EDITOR
            isAndroidPlayer = true;
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                using (var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity"))
                using (var intent = activity != null ? activity.Call<AndroidJavaObject>("getIntent") : null)
                {
                    if (intent != null)
                    {
                        if (intent.Call<bool>("hasExtra", "m205_sentis_preflight"))
                        {
                            try
                            {
                                intentStrPreflight = intent.Call<string>("getStringExtra", "m205_sentis_preflight");
                            }
                            catch
                            {
                                intentStrPreflight = null;
                            }
                            if (string.IsNullOrEmpty(intentStrPreflight))
                            {
                                intentBoolPreflight = intent.Call<bool>("getBooleanExtra", "m205_sentis_preflight", false);
                            }
                        }
                        if (intent.Call<bool>("hasExtra", "m205_sentis_out_subdir"))
                        {
                            intentStrOutSubdir = intent.Call<string>("getStringExtra", "m205_sentis_out_subdir");
                        }
                        if (intent.Call<bool>("hasExtra", "m205_quit"))
                        {
                            intentBoolQuit = intent.Call<bool>("getBooleanExtra", "m205_quit", false);
                        }
                        if (intent.Call<bool>("hasExtra", "unity"))
                        {
                            intentUnityExtraString = intent.Call<string>("getStringExtra", "unity");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"M205_SENTIS_PREFLIGHT_FAIL stage=android_intent_read reason={ex.GetType().Name}:{ex.Message}");
                return;
            }
#endif

            M205PreflightLaunchConfig cfg = M205PreflightArgParser.Parse(
                cliArgs,
                Application.persistentDataPath,
                intentBoolPreflight,
                intentStrPreflight,
                intentStrOutSubdir,
                intentBoolQuit,
                intentUnityExtraString,
                isAndroidPlatform: isAndroidPlayer);

            if (!cfg.Enabled)
            {
                return;
            }

            if (!string.IsNullOrEmpty(cfg.DiagnosticError) || string.IsNullOrWhiteSpace(cfg.OutputDirectory))
            {
                string err = string.IsNullOrEmpty(cfg.DiagnosticError) ? "INVALID_LAUNCH_CONFIG" : cfg.DiagnosticError;
                Debug.LogError($"M205_SENTIS_PREFLIGHT_FAIL mode=unity_player_{Application.platform} source={cfg.Source} reason={err}");
                if (cfg.QuitOnFinish && !Application.isEditor)
                {
                    Application.Quit(1);
                }
                return;
            }

            var hostGo = new GameObject("M205SentisPreflightHost");
            DontDestroyOnLoad(hostGo);
            var runner = hostGo.AddComponent<M205SentisPreflightBootstrap>();
            runner._config = cfg;
        }

        private void Start()
        {
            string envMode = Application.isEditor ? "unity_editor_runtime" : $"unity_player_{Application.platform}";
            string resourceDir = string.IsNullOrWhiteSpace(_config.ResourceDirectory)
                ? M205SentisPreflightRunner.DefaultResourceDirectory
                : _config.ResourceDirectory;
            Debug.Log($"[M205] Bootstrap start mode={envMode} source={_config.Source} resourceDir={resourceDir} schedBench={_config.RunSchedulerBenchmark} outDir={_config.OutputDirectory} quit={_config.QuitOnFinish}");
            StartCoroutine(M205SentisPreflightRunner.RunCoroutine(
                _config.OutputDirectory,
                envMode,
                benchmarkIterations: 200,
                runAsyncSchedulerAndLiveHost: true,
                resourceDirectory: resourceDir,
                runSchedulerBenchmark: _config.RunSchedulerBenchmark,
                onCompleted: summary =>
                {
                    if (summary != null && summary.Passed)
                    {
                        string allocStr = summary.ForwardStats != null && summary.ForwardStats.GcAllocatedBytesPerCall.HasValue
                            ? summary.ForwardStats.GcAllocatedBytesPerCall.Value.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "B"
                            : "UNMEASURED";
                        string counterName = summary.ForwardStats != null ? summary.ForwardStats.AllocCounterName : "unknown";
                        Debug.Log(
                            $"M205_SENTIS_PREFLIGHT_PASS mode={summary.EnvironmentMode} source={_config.Source} " +
                            $"resourceDir={summary.ResourceDirectory} modelId={summary.ModelId} onnxSha={summary.OnnxSha256} " +
                            $"maxDiff={summary.GlobalMaxAbsDiff:E3} coldMs={summary.ColdTotalMs:F3} " +
                            $"fwdP50={summary.ForwardStats.P50Ms:F3}ms fwdP99={summary.ForwardStats.P99Ms:F3}ms " +
                            $"e2eP50={summary.EndToEndStats.P50Ms:F3}ms e2eP99={summary.EndToEndStats.P99Ms:F3}ms " +
                            $"allocCounter={counterName} fwdAlloc={allocStr} " +
                            $"outDir={summary.OutputDirectory} statusFile={summary.StatusFilePath} summary={summary.SummaryJsonPath} sha256={summary.SummaryJsonSha256}");
                    }
                    else
                    {
                        string reason = summary != null ? summary.FailureReason : "null summary";
                        string outDir = summary != null ? summary.OutputDirectory : _config.OutputDirectory;
                        Debug.LogError($"M205_SENTIS_PREFLIGHT_FAIL mode={envMode} source={_config.Source} outDir={outDir} reason={reason}");
                        if (!Application.isEditor && !string.IsNullOrWhiteSpace(outDir) &&
                            (string.IsNullOrEmpty(reason) || !reason.Contains("REFUSE_OVERWRITE_EXISTING_OUTPUT", StringComparison.Ordinal)))
                        {
                            try
                            {
                                System.IO.Directory.CreateDirectory(outDir);
                                string statusPath = System.IO.Path.Combine(outDir, "preflight-status.txt");
                                if (!System.IO.File.Exists(statusPath))
                                {
                                    System.IO.File.WriteAllText(statusPath,
                                        "STATUS=FAIL\nFAILURE=" + reason + "\n", new System.Text.UTF8Encoding(false));
                                }
                            }
                            catch (Exception writeEx)
                            {
                                Debug.LogError("M205_SENTIS_PREFLIGHT_FAIL status_write=" + writeEx.GetType().Name + ":" + writeEx.Message);
                            }
                        }
                    }

                    if (_config.QuitOnFinish && !Application.isEditor)
                    {
                        Application.Quit(summary != null && summary.Passed ? 0 : 1);
                    }
                }));
        }
    }
}
