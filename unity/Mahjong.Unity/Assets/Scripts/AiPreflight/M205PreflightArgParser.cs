using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Mahjong.Unity.AiPreflight
{
    public sealed class M205PreflightLaunchConfig
    {
        public bool Enabled;
        public bool QuitOnFinish;
        public string OutputDirectory;
        public string ResourceDirectory;
        public bool RunSchedulerBenchmark;
        public string Source;
        public string DiagnosticError;
    }

    public static class M205PreflightArgParser
    {
        public static M205PreflightLaunchConfig Parse(
            string[] commandLineArgs,
            string persistentDataPath,
            bool? intentBoolPreflight = null,
            string intentStrPreflight = null,
            string intentStrOutSubdir = null,
            bool? intentBoolQuit = null,
            string intentUnityExtraString = null,
            bool isAndroidPlatform = false,
            string fallbackRunId = null)
        {
            var cfg = new M205PreflightLaunchConfig
            {
                Enabled = false,
                QuitOnFinish = intentBoolQuit ?? false,
                OutputDirectory = null,
                ResourceDirectory = "M205Preflight",
                RunSchedulerBenchmark = false,
                Source = "disabled",
                DiagnosticError = null,
            };

            if (TryParseTokenArray(commandLineArgs, persistentDataPath, isAndroidPlatform, fallbackRunId, out string cliOutDir, out string cliResourceDir, out bool cliSchedBench, out bool cliQuit, out string cliErr))
            {
                cfg.Enabled = true;
                cfg.Source = "cli_argv";
                cfg.OutputDirectory = cliOutDir;
                cfg.ResourceDirectory = cliResourceDir;
                cfg.RunSchedulerBenchmark = cliSchedBench;
                cfg.QuitOnFinish = cfg.QuitOnFinish || cliQuit;
                cfg.DiagnosticError = cliErr;
                return cfg;
            }

            bool explicitIntentEnabled =
                (intentBoolPreflight.HasValue && intentBoolPreflight.Value) ||
                (!string.IsNullOrWhiteSpace(intentStrPreflight) &&
                 !string.Equals(intentStrPreflight.Trim(), "false", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(intentStrPreflight.Trim(), "0", StringComparison.OrdinalIgnoreCase));

            if (explicitIntentEnabled)
            {
                cfg.Enabled = true;
                cfg.Source = "android_intent_extra";
                string candidate = !string.IsNullOrWhiteSpace(intentStrOutSubdir)
                    ? intentStrOutSubdir
                    : intentStrPreflight;

                if (string.IsNullOrWhiteSpace(candidate) ||
                    string.Equals(candidate.Trim(), "true", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.Trim(), "1", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(candidate.Trim(), "auto", StringComparison.OrdinalIgnoreCase))
                {
                    string runId = string.IsNullOrWhiteSpace(fallbackRunId)
                        ? "run-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)
                        : fallbackRunId;
                    cfg.OutputDirectory = ResolveWritablePath(persistentDataPath, runId, out string pathErr);
                    cfg.DiagnosticError = pathErr;
                }
                else
                {
                    cfg.OutputDirectory = ResolveWritablePath(persistentDataPath, candidate.Trim(), out string pathErr);
                    cfg.DiagnosticError = pathErr;
                }
                return cfg;
            }

            if (!string.IsNullOrWhiteSpace(intentUnityExtraString))
            {
                string[] unityTokens = SplitCommandLineTokens(intentUnityExtraString);
                if (TryParseTokenArray(unityTokens, persistentDataPath, isAndroidPlatform: true, fallbackRunId, out string uOutDir, out string uResourceDir, out bool uSchedBench, out bool uQuit, out string uErr))
                {
                    cfg.Enabled = true;
                    cfg.Source = "android_intent_unity_string";
                    cfg.OutputDirectory = uOutDir;
                    cfg.ResourceDirectory = uResourceDir;
                    cfg.RunSchedulerBenchmark = uSchedBench;
                    cfg.QuitOnFinish = cfg.QuitOnFinish || uQuit;
                    cfg.DiagnosticError = uErr;
                    return cfg;
                }
            }

            return cfg;
        }

        public static string[] SplitCommandLineTokens(string commandLine)
        {
            if (string.IsNullOrWhiteSpace(commandLine)) return Array.Empty<string>();
            var tokens = new List<string>();
            var sb = new StringBuilder();
            bool inDouble = false;
            bool inSingle = false;
            bool hasToken = false;

            for (int i = 0; i < commandLine.Length; i++)
            {
                char c = commandLine[i];
                if (inDouble)
                {
                    if (c == '\\' && i + 1 < commandLine.Length && (commandLine[i + 1] == '"' || commandLine[i + 1] == '\\'))
                    {
                        sb.Append(commandLine[++i]);
                    }
                    else if (c == '"')
                    {
                        inDouble = false;
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    continue;
                }
                if (inSingle)
                {
                    if (c == '\'') inSingle = false;
                    else sb.Append(c);
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    if (hasToken)
                    {
                        tokens.Add(sb.ToString());
                        sb.Clear();
                        hasToken = false;
                    }
                    continue;
                }
                hasToken = true;
                if (c == '"') inDouble = true;
                else if (c == '\'') inSingle = true;
                else sb.Append(c);
            }

            if (hasToken)
            {
                tokens.Add(sb.ToString());
            }
            return tokens.ToArray();
        }

        private static bool TryParseTokenArray(
            string[] tokens,
            string persistentDataPath,
            bool isAndroidPlatform,
            string fallbackRunId,
            out string outputDir,
            out string resourceDir,
            out bool runSchedulerBenchmark,
            out bool quitOnFinish,
            out string diagnosticError)
        {
            outputDir = null;
            resourceDir = "M205Preflight";
            runSchedulerBenchmark = false;
            quitOnFinish = false;
            diagnosticError = null;
            if (tokens == null || tokens.Length == 0) return false;

            bool foundTrigger = false;
            string rawOut = null;
            string rawResourceDir = null;

            for (int i = 0; i < tokens.Length; i++)
            {
                string tok = tokens[i];
                if (string.Equals(tok, "-m205-sentis-preflight", StringComparison.OrdinalIgnoreCase))
                {
                    foundTrigger = true;
                    if (i + 1 >= tokens.Length || string.IsNullOrWhiteSpace(tokens[i + 1]) || tokens[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        diagnosticError = "MISSING_PREFLIGHT_OUTPUT_ARG";
                    }
                    else
                    {
                        rawOut = tokens[++i];
                    }
                }
                else if (string.Equals(tok, "-m205-sentis-resource-dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= tokens.Length || string.IsNullOrWhiteSpace(tokens[i + 1]) || tokens[i + 1].StartsWith("-", StringComparison.Ordinal))
                    {
                        diagnosticError ??= "MISSING_RESOURCE_DIR_ARG";
                    }
                    else
                    {
                        rawResourceDir = tokens[++i];
                    }
                }
                else if (string.Equals(tok, "-m205-sentis-scheduler-bench", StringComparison.OrdinalIgnoreCase))
                {
                    runSchedulerBenchmark = true;
                }
                else if (string.Equals(tok, "-m205-quit", StringComparison.OrdinalIgnoreCase))
                {
                    quitOnFinish = true;
                }
            }

            if (!foundTrigger) return false;
            if (rawResourceDir != null)
            {
                string validatedRes = ValidateRelativeResourceDirectory(rawResourceDir, out string resErr);
                if (resErr != null)
                {
                    diagnosticError ??= resErr;
                }
                else
                {
                    resourceDir = validatedRes;
                }
            }
            if (diagnosticError != null) return true;

            if (isAndroidPlatform)
            {
                string runId = rawOut.Trim();
                if (string.Equals(runId, "auto", StringComparison.OrdinalIgnoreCase))
                {
                    runId = string.IsNullOrWhiteSpace(fallbackRunId)
                        ? "run-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N").Substring(0, 8)
                        : fallbackRunId;
                }
                outputDir = ResolveWritablePath(persistentDataPath, runId, out diagnosticError);
            }
            else
            {
                outputDir = rawOut.Trim();
            }

            return true;
        }

        public static string ValidateRelativeResourceDirectory(string rawDir, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(rawDir))
            {
                error = "EMPTY_RESOURCE_DIR";
                return null;
            }
            string normalized = rawDir.Trim().Replace('\\', '/').Trim('/');
            if (normalized.Length == 0 ||
                normalized.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                normalized.IndexOf(':') >= 0 ||
                Path.IsPathRooted(rawDir.Trim()))
            {
                error = "INVALID_RESOURCE_DIR_PATH:" + rawDir;
                return null;
            }
            return normalized;
        }

        private static string ResolveWritablePath(string persistentDataPath, string subPath, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(persistentDataPath))
            {
                error = "MISSING_PERSISTENT_DATA_PATH";
                return null;
            }
            if (string.IsNullOrWhiteSpace(subPath))
            {
                error = "EMPTY_OUT_SUBDIR";
                return null;
            }
            string normalizedSub = subPath.Replace('\\', '/').Trim('/');
            if (normalizedSub.Length == 0 ||
                normalizedSub.IndexOf("..", StringComparison.Ordinal) >= 0 ||
                normalizedSub.IndexOf(':') >= 0 ||
                Path.IsPathRooted(subPath))
            {
                error = "INVALID_OUT_SUBDIR_PATH:" + subPath;
                return null;
            }
            return Path.Combine(persistentDataPath, "m205-sentis-preflight", normalizedSub.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
