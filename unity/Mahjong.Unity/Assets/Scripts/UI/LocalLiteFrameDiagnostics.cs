#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Mahjong.Unity.UI
{
    /// <summary>
    /// Opt-in, default-off frame-interval and stage timing diagnostics for Windows G2 Local Lite.
    /// Activated strictly by explicit CLI (<c>--v3-diag-fps=30</c> or <c>--v3-diag-fps=60</c>)
    /// when running as Local Lite on WindowsPlayer. Collects unscaled wall-clock deltas in memory
    /// and writes sanitized summaries only on stage transitions or shutdown (never per-frame).
    /// </summary>
    public static class LocalLiteFrameDiagnostics
    {
        public const string CliPrefix = "--v3-diag-fps=";
        private const string CliFlagBare = "--v3-diag-fps";
        private const int MaxStoredIntervals = 65536;
        private const int MaxStageSegments = 256;

        [Serializable]
        public sealed class StageSummary
        {
            public int index;
            public string stage = string.Empty;
            public int startFrame;
            public int endFrame;
            public int intervalCount;
            public double startRealtimeSec;
            public double endRealtimeSec;
            public double durationSec;
            public double avgFps;
            public double minDeltaMs;
            public double maxDeltaMs;
        }

        [Serializable]
        public sealed class FrameDiagSummary
        {
            public int schemaVersion = 1;
            public string product = "G2-Local-Lite";
            public string platform = string.Empty;
            public string clockSource = "Time.frameCount+Time.realtimeSinceStartupAsDouble";
            public int targetFps;
            public int appliedVSyncCount;
            public int startFrame;
            public int lastFrame;
            public int frameSpan;
            public int intervalCount;
            public int skippedFrameUpdates;
            public double startRealtimeSec;
            public double endRealtimeSec;
            public double durationSec;
            public double avgFps;
            public double minDeltaMs;
            public double meanDeltaMs;
            public double p50DeltaMs;
            public double p95DeltaMs;
            public double p99DeltaMs;
            public double maxDeltaMs;
            public int diskWrites;
            public bool finalized;
            public StageSummary[] stages = Array.Empty<StageSummary>();
        }

        private static bool _enabled;
        private static int _targetFps;
        private static string? _runRoot;
        private static string _platformName = string.Empty;

        private static bool _appliedFrameRate;
        private static int _previousVSyncCount;
        private static int _previousTargetFrameRate;

        private static bool _hasFirstFrame;
        private static int _startFrame;
        private static int _lastFrame;
        private static double _startSec;
        private static double _lastSec;

        private static int _intervalCount;
        private static int _skippedFrameUpdates;
        private static double _totalDeltaMs;
        private static double _minDeltaMs;
        private static double _maxDeltaMs;
        private static readonly List<float> _intervalSamplesMs = new List<float>(4096);

        private static readonly List<StageSummary> _completedStages = new List<StageSummary>(16);
        private static bool _hasActiveStage;
        private static string _activeStageName = "boot";
        private static int _activeStageStartFrame;
        private static int _activeStageEndFrame;
        private static double _activeStageStartSec;
        private static double _activeStageEndSec;
        private static int _activeStageIntervals;
        private static double _activeStageMinDeltaMs;
        private static double _activeStageMaxDeltaMs;

        private static int _diskWrites;
        private static int _lastFlushedIntervalCount = -1;
        private static bool _finalized;

        public static bool Enabled => _enabled;
        public static int TargetFps => _targetFps;
        public static int IntervalCount => _intervalCount;
        public static int DiskWrites => _diskWrites;
        public static string? OutputPath => string.IsNullOrWhiteSpace(_runRoot)
            ? null
            : Path.Combine(_runRoot, "logs", "frame-diag.json");

        public static bool TryParseTargetFps(
            string[]? cliArgs,
            bool localLiteEnabled,
            RuntimePlatform platform,
            out int targetFps)
        {
            targetFps = 0;
            if (!localLiteEnabled || platform != RuntimePlatform.WindowsPlayer || cliArgs == null || cliArgs.Length == 0)
            {
                return false;
            }

            int matchedArgs = 0;
            int parsed = 0;
            for (int i = 0; i < cliArgs.Length; i++)
            {
                string? arg = cliArgs[i];
                if (string.IsNullOrEmpty(arg)) continue;
                if (string.Equals(arg, CliFlagBare, StringComparison.Ordinal) ||
                    arg.StartsWith(CliPrefix, StringComparison.Ordinal))
                {
                    matchedArgs++;
                    if (matchedArgs > 1) return false;
                    if (!arg.StartsWith(CliPrefix, StringComparison.Ordinal)) return false;
                    string raw = arg.Substring(CliPrefix.Length);
                    if (string.Equals(raw, "30", StringComparison.Ordinal)) parsed = 30;
                    else if (string.Equals(raw, "60", StringComparison.Ordinal)) parsed = 60;
                    else return false;
                }
            }

            if (matchedArgs != 1 || (parsed != 30 && parsed != 60)) return false;
            targetFps = parsed;
            return true;
        }

        public static bool ConfigureFromCli(
            string[]? cliArgs,
            bool localLiteEnabled,
            RuntimePlatform platform,
            string? runRoot,
            bool applyFrameRate = true)
        {
            ResetCollectedStateOnly();
            if (string.IsNullOrWhiteSpace(runRoot) ||
                !TryParseTargetFps(cliArgs, localLiteEnabled, platform, out int targetFps))
            {
                return false;
            }

            _enabled = true;
            _targetFps = targetFps;
            _runRoot = Path.GetFullPath(runRoot);
            _platformName = platform.ToString();

            if (applyFrameRate)
            {
                _previousVSyncCount = QualitySettings.vSyncCount;
                _previousTargetFrameRate = Application.targetFrameRate;
                QualitySettings.vSyncCount = 0;
                Application.targetFrameRate = targetFps;
                _appliedFrameRate = true;
            }

            return true;
        }

        public static void RecordFrame(int frameCount, double realtimeSinceStartupSec, string? stage)
        {
            if (!_enabled) return;
            string safeStage = SanitizeStage(stage);

            if (!_hasFirstFrame)
            {
                _hasFirstFrame = true;
                _startFrame = frameCount;
                _lastFrame = frameCount;
                _startSec = realtimeSinceStartupSec;
                _lastSec = realtimeSinceStartupSec;
                StartStageSegment(safeStage, frameCount, realtimeSinceStartupSec);
                return;
            }

            if (frameCount > _lastFrame && realtimeSinceStartupSec >= _lastSec)
            {
                int frameStep = frameCount - _lastFrame;
                double dtMs = (realtimeSinceStartupSec - _lastSec) * 1000.0;
                _intervalCount++;
                _skippedFrameUpdates += Math.Max(0, frameStep - 1);
                _totalDeltaMs += dtMs;
                if (_intervalCount == 1 || dtMs < _minDeltaMs) _minDeltaMs = dtMs;
                if (_intervalCount == 1 || dtMs > _maxDeltaMs) _maxDeltaMs = dtMs;
                if (_intervalSamplesMs.Count < MaxStoredIntervals)
                {
                    _intervalSamplesMs.Add((float)dtMs);
                }

                if (_hasActiveStage)
                {
                    _activeStageEndFrame = frameCount;
                    _activeStageEndSec = realtimeSinceStartupSec;
                    _activeStageIntervals++;
                    if (_activeStageIntervals == 1 || dtMs < _activeStageMinDeltaMs) _activeStageMinDeltaMs = dtMs;
                    if (_activeStageIntervals == 1 || dtMs > _activeStageMaxDeltaMs) _activeStageMaxDeltaMs = dtMs;
                }

                _lastFrame = frameCount;
                _lastSec = realtimeSinceStartupSec;
            }

            if (!string.Equals(safeStage, _activeStageName, StringComparison.Ordinal))
            {
                CloseActiveStageSegment();
                StartStageSegment(safeStage, frameCount, realtimeSinceStartupSec);
            }
        }

        public static void OnStageTransition(int frameCount, double realtimeSinceStartupSec, string? stage)
        {
            if (!_enabled) return;
            string safeStage = SanitizeStage(stage);
            if (_hasFirstFrame && !string.Equals(safeStage, _activeStageName, StringComparison.Ordinal))
            {
                CloseActiveStageSegment();
                StartStageSegment(safeStage, frameCount, realtimeSinceStartupSec);
                Flush(isFinal: false);
            }
        }

        public static FrameDiagSummary? BuildSummary(bool finalized = false)
        {
            if (!_enabled) return null;

            double durationSec = _hasFirstFrame ? Math.Max(0.0, _lastSec - _startSec) : 0.0;
            double avgFps = durationSec > 0.0 && _intervalCount > 0 ? _intervalCount / durationSec : 0.0;
            double meanDeltaMs = _intervalCount > 0 ? _totalDeltaMs / _intervalCount : 0.0;

            double p50 = 0.0, p95 = 0.0, p99 = 0.0;
            if (_intervalSamplesMs.Count > 0)
            {
                var sorted = new List<float>(_intervalSamplesMs);
                sorted.Sort();
                p50 = Percentile(sorted, 0.50);
                p95 = Percentile(sorted, 0.95);
                p99 = Percentile(sorted, 0.99);
            }

            var stageList = new List<StageSummary>(_completedStages.Count + 1);
            for (int i = 0; i < _completedStages.Count; i++)
            {
                stageList.Add(_completedStages[i]);
            }
            if (_hasActiveStage && stageList.Count < MaxStageSegments)
            {
                stageList.Add(SnapshotActiveStage(stageList.Count));
            }

            return new FrameDiagSummary
            {
                platform = _platformName,
                targetFps = _targetFps,
                appliedVSyncCount = _appliedFrameRate ? 0 : QualitySettings.vSyncCount,
                startFrame = _startFrame,
                lastFrame = _lastFrame,
                frameSpan = _hasFirstFrame ? Math.Max(0, _lastFrame - _startFrame) : 0,
                intervalCount = _intervalCount,
                skippedFrameUpdates = _skippedFrameUpdates,
                startRealtimeSec = _startSec,
                endRealtimeSec = _lastSec,
                durationSec = durationSec,
                avgFps = avgFps,
                minDeltaMs = _minDeltaMs,
                meanDeltaMs = meanDeltaMs,
                p50DeltaMs = p50,
                p95DeltaMs = p95,
                p99DeltaMs = p99,
                maxDeltaMs = _maxDeltaMs,
                diskWrites = _diskWrites,
                finalized = finalized || _finalized,
                stages = stageList.ToArray()
            };
        }

        public static bool Flush(bool isFinal)
        {
            if (!_enabled || string.IsNullOrWhiteSpace(_runRoot)) return false;
            if (_finalized && isFinal) return false;
            if (!isFinal && _intervalCount <= _lastFlushedIntervalCount) return false;

            if (isFinal) _finalized = true;
            _diskWrites++;
            _lastFlushedIntervalCount = _intervalCount;

            FrameDiagSummary? summary = BuildSummary(isFinal);
            if (summary == null) return false;

            string? path = OutputPath;
            if (string.IsNullOrWhiteSpace(path)) return false;

            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(path, JsonUtility.ToJson(summary, true) + "\n");
                if (isFinal)
                {
                    Debug.Log(string.Format(
                        CultureInfo.InvariantCulture,
                        "LOCAL_LITE_FRAME_DIAG targetFps={0} frameSpan={1} intervals={2} skipped={3} durationSec={4:F3} avgFps={5:F2} minMs={6:F2} p50Ms={7:F2} p95Ms={8:F2} p99Ms={9:F2} maxMs={10:F2} diskWrites={11} stages={12} path={13}",
                        summary.targetFps,
                        summary.frameSpan,
                        summary.intervalCount,
                        summary.skippedFrameUpdates,
                        summary.durationSec,
                        summary.avgFps,
                        summary.minDeltaMs,
                        summary.p50DeltaMs,
                        summary.p95DeltaMs,
                        summary.p99DeltaMs,
                        summary.maxDeltaMs,
                        summary.diskWrites,
                        summary.stages.Length,
                        path));
                }
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static void ResetForTest()
        {
            if (_appliedFrameRate)
            {
                QualitySettings.vSyncCount = _previousVSyncCount;
                Application.targetFrameRate = _previousTargetFrameRate;
            }
            ResetCollectedStateOnly();
        }

        public static string SanitizeStage(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "unknown";
            var sb = new StringBuilder(Math.Min(48, raw.Length));
            for (int i = 0; i < raw.Length && sb.Length < 48; i++)
            {
                char ch = raw[i];
                if ((ch >= 'a' && ch <= 'z') ||
                    (ch >= 'A' && ch <= 'Z') ||
                    (ch >= '0' && ch <= '9') ||
                    ch == '-' || ch == '_')
                {
                    sb.Append(ch);
                }
            }
            return sb.Length > 0 ? sb.ToString() : "unknown";
        }

        private static void ResetCollectedStateOnly()
        {
            _enabled = false;
            _targetFps = 0;
            _runRoot = null;
            _platformName = string.Empty;
            _appliedFrameRate = false;
            _previousVSyncCount = 0;
            _previousTargetFrameRate = -1;
            _hasFirstFrame = false;
            _startFrame = 0;
            _lastFrame = 0;
            _startSec = 0.0;
            _lastSec = 0.0;
            _intervalCount = 0;
            _skippedFrameUpdates = 0;
            _totalDeltaMs = 0.0;
            _minDeltaMs = 0.0;
            _maxDeltaMs = 0.0;
            _intervalSamplesMs.Clear();
            _completedStages.Clear();
            _hasActiveStage = false;
            _activeStageName = "boot";
            _activeStageStartFrame = 0;
            _activeStageEndFrame = 0;
            _activeStageStartSec = 0.0;
            _activeStageEndSec = 0.0;
            _activeStageIntervals = 0;
            _activeStageMinDeltaMs = 0.0;
            _activeStageMaxDeltaMs = 0.0;
            _diskWrites = 0;
            _lastFlushedIntervalCount = -1;
            _finalized = false;
        }

        private static void StartStageSegment(string stageName, int frameCount, double realtimeSec)
        {
            _hasActiveStage = true;
            _activeStageName = stageName;
            _activeStageStartFrame = frameCount;
            _activeStageEndFrame = frameCount;
            _activeStageStartSec = realtimeSec;
            _activeStageEndSec = realtimeSec;
            _activeStageIntervals = 0;
            _activeStageMinDeltaMs = 0.0;
            _activeStageMaxDeltaMs = 0.0;
        }

        private static void CloseActiveStageSegment()
        {
            if (!_hasActiveStage) return;
            if (_completedStages.Count < MaxStageSegments)
            {
                _completedStages.Add(SnapshotActiveStage(_completedStages.Count));
            }
            _hasActiveStage = false;
        }

        private static StageSummary SnapshotActiveStage(int index)
        {
            double dur = Math.Max(0.0, _activeStageEndSec - _activeStageStartSec);
            double fps = dur > 0.0 && _activeStageIntervals > 0 ? _activeStageIntervals / dur : 0.0;
            return new StageSummary
            {
                index = index,
                stage = _activeStageName,
                startFrame = _activeStageStartFrame,
                endFrame = _activeStageEndFrame,
                intervalCount = _activeStageIntervals,
                startRealtimeSec = _activeStageStartSec,
                endRealtimeSec = _activeStageEndSec,
                durationSec = dur,
                avgFps = fps,
                minDeltaMs = _activeStageMinDeltaMs,
                maxDeltaMs = _activeStageMaxDeltaMs
            };
        }

        private static double Percentile(List<float> sorted, double q)
        {
            if (sorted.Count == 0) return 0.0;
            if (sorted.Count == 1) return sorted[0];
            double pos = q * (sorted.Count - 1);
            int lo = (int)Math.Floor(pos);
            int hi = (int)Math.Ceiling(pos);
            if (lo == hi) return sorted[lo];
            double frac = pos - lo;
            return sorted[lo] + (sorted[hi] - sorted[lo]) * frac;
        }
    }
}
