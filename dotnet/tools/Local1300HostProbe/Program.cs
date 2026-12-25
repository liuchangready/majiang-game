using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai.Onnx;
using Mahjong.LocalHost;

if (args.Length != 2 || Directory.Exists(args[1]) || !File.Exists(args[0]))
    throw new ArgumentException("Expected model.onnx and a new evidence directory.");
Directory.CreateDirectory(args[1]);
for (int game = 0; game < 4; game++)
{
    string root = Path.GetFullPath(Path.Combine(args[1], "game-" + game));
    Directory.CreateDirectory(root);
    var observer = new Observer();
    int sessions = 0;
    ulong seed = 0x123456789abcdefUL + (ulong)game;
    var options = new LocalTableHostOptions
    {
        SaveDirectory = root, RoomId = "model-game-" + game, RulesetVersion = 1,
        OwnerInstanceId = "csharp-model-probe", LeaseDuration = TimeSpan.FromMinutes(5),
        Environment = new LocalHostEnvironment { NextInt = bound =>
        {
            seed = unchecked(seed * 6364136223846793005UL + 1442695040888963407UL);
            return (int)((seed >> 33) % (ulong)bound);
        } },
        SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>()), AiDecisionObserver = observer,
        Ai = new LocalAiOptions
        {
            ProfileId = LocalAiProfiles.Basic, AllowCheats = false,
            Local1300RunnerFactory = () => { Interlocked.Increment(ref sessions); return new Local1300CpuRunner(args[0]); }
        }
    };
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
    LocalRoundSummary summary;
    await using (var room = await LocalTableHost.OpenRoomAsync(options, deadline.Token))
    {
        var clock = Stopwatch.StartNew();
        do
        {
            await Task.Delay(25, deadline.Token);
            summary = await LocalTableHost.GetRoundSummaryAsync(root, deadline.Token);
            if (clock.Elapsed.TotalSeconds >= 30)
            {
                Console.WriteLine($"HEARTBEAT game={game} records={observer.Records.Count}");
                clock.Restart();
            }
        } while (!summary.Finished);
    }
    var records = observer.Records.ToArray();
    var applied = Enumerable.Range(0, 4).Select(seat => records.Count(r =>
        r.Seat == seat && r.ReasonCode == "ORDINARY_MODEL_APPLIED")).ToArray();
    var calls = records.Where(r => r.ReasonCode == "ORDINARY_MODEL_CALLS")
        .Sum(r => int.Parse(r.Detail, CultureInfo.InvariantCulture));
    var times = records.Where(r => r.ReasonCode == "ORDINARY_MODEL_INFERRED")
        .Select(r => long.Parse(r.Detail, CultureInfo.InvariantCulture)).OrderBy(t => t).ToArray();
    var failures = records.Where(r => r.ReasonCode == "ORDINARY_POLICY_FALLBACK" ||
        r.ReasonCode == "ORDINARY_POLICY_STALE" || r.ReasonCode == "ORDINARY_POLICY_NOT_APPLIED").ToArray();
    long total = summary.FinalScores.Sum() + summary.RemainingRiichiSticks * 1000;
    Console.WriteLine($"game={game} sessions={sessions} calls={calls} applied={string.Join(",", applied)} " +
        $"outcome={summary.OutcomeCode} conserved={summary.WallConserved} tiles={summary.WallAssignedCount} points={total} " +
        $"median_ms={times.ElementAtOrDefault(times.Length / 2)} max_ms={times.LastOrDefault()} errors={failures.Length}");
    foreach (var group in failures.GroupBy(r => (r.ReasonCode, r.Detail)))
        Console.WriteLine($"{group.Key.ReasonCode} {group.Key.Detail} count={group.Count()}");
    if (sessions != 1 || failures.Length > 0 || calls < times.Length || times.Length != applied.Sum() ||
        applied.Any(n => n == 0) || !summary.WallConserved || summary.WallAssignedCount != 136 || total != 100000)
        return 1;
}
return 0;

internal sealed class Observer : ILocalAiDecisionObserver
{
    internal ConcurrentQueue<LocalAiDecisionRecord> Records { get; } = new ConcurrentQueue<LocalAiDecisionRecord>();
    public void OnDecision(LocalAiDecisionRecord record) => Records.Enqueue(record);
}
