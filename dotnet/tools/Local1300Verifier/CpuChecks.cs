using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Ai.Onnx;
using Mahjong.Ai.Tests;

internal static class CpuChecks
{
    public static void Run(Local1300CpuRunner runner, CancellationToken token)
    {
        Expect<InvalidDataException>(() =>
        {
            using var invalid = new Local1300CpuRunner(typeof(CpuChecks).Assembly.Location);
        });
        var observation = new float[Local1300V4Encoder.ObservationSize];
        var mask = new bool[46];
        var scores = new float[46];
        void Score() => runner.Run(observation, mask, scores, token);
        Expect<ArgumentException>(Score);
        mask[0] = mask[44] = true;
        Expect<ArgumentException>(Score);
        mask[44] = false;
        observation[0] = float.NaN;
        Expect<ArgumentException>(Score);
        observation[0] = 0;
        Expect<ArgumentException>(() => runner.Run(Array.Empty<float>(), mask, scores, token));
        Expect<ArgumentException>(() => runner.Run(observation, Array.Empty<bool>(), scores, token));
        Expect<ArgumentException>(() => runner.Run(observation, mask, Array.Empty<float>(), token));
        Expect<OperationCanceledException>(() => runner.Run(observation, mask, scores, new CancellationToken(true)));

        // Values recorded on the legacy CPU worker for deterministic fixtures.
        void Check(int id, int index, int primary, float q, int child = -1, float childQ = 0)
        {
            var result = Local1300V4Encoder.DiagnoseBaseline(P4DecisionCases.Make(id).Frame, runner, token);
            if (result.CandidateIndex != index || result.ModelCalls != (child == -1 ? 1 : 2))
                throw new InvalidDataException($"Unexpected action for synthetic case {id}.");
            Match(result.Primary, primary, q);
            if (child != -1) Match(result.Secondary, child, childQ);
        }

        Parallel.Invoke(new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = 2 },
            () => Check(900, 0, 37, -5.4243407f, 32, 0.1339514f),
            () => Check(901, 0, 42, -2.5957251f, 0, 0.5632474f),
            () => Check(1000, 9, 27, 0.9526324f),
            () => Check(1001, 4, 9, 1.1395901f));
        Score();
        if (!float.IsFinite(scores[0]) || !float.IsNegativeInfinity(scores[1]))
            throw new InvalidDataException("Unexpected single-action result.");
        runner.Dispose();
        Expect<ObjectDisposedException>(Score);
    }

    private static void Match(ModelStageDiagnostic? stage, int slot, float expected)
    {
        if (stage == null || stage.BestSlot != slot ||
            Math.Abs(stage.Scores[slot] - expected) > 1e-5 + 1e-5 * Math.Abs(expected))
            throw new InvalidDataException($"Unexpected Q or best slot for {slot}.");
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidDataException($"Expected {typeof(T).Name}.");
    }
}
