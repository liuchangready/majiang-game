using System.Diagnostics;
using System.Text.Json;
using Mahjong.Ai;
using Mahjong.Ai.Onnx;
using Mahjong.Domain;
using Mahjong.Domain.Stacking;
using T = Mahjong.Domain.Stacking.ShuffleTarget;

bool focus = args.Length == 6 && args[5] == "--focus";
bool profiles = focus || (args.Length == 6 && args[5] == "--profiles");
if ((!profiles && args.Length != 5) || !int.TryParse(args[2], out int first) || first is < 0 or > 10000000 ||
    !int.TryParse(args[3], out int count) || count is < 1 or > 1024 ||
    !int.TryParse(args[4], out int workers) || workers is < 1 or > 12)
{
    Console.Error.WriteLine("Local1300SelfPlay <model.onnx> <new-output-dir> <firstGroup> <groups> <workers> [--profiles | --focus]");
    return 2;
}
string output = args[1];
if (Directory.Exists(output) || File.Exists(output)) return 2;
Directory.CreateDirectory(output);
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(count <= 4 ? 3 : 30));
var clock = Stopwatch.StartNew();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
int done = 0;
string[] modes = focus ? ["winds", "orphans"] : ["suit", "dragons", "winds", "orphans", "same", "mixed"];
(double Budget, GoalPolicy Policy)[] settingsByLeg = profiles
    ? [(0, GoalPolicy.Uniform), (.20, GoalPolicy.Uniform), (.20, GoalPolicy.ByTarget), (1.50, GoalPolicy.ByTarget)]
    : [(0, GoalPolicy.Uniform), (.05, GoalPolicy.Uniform), (.20, GoalPolicy.Uniform)];
int expected = modes.Length * count;
void Beat() => Console.WriteLine($"elapsed={clock.Elapsed.TotalSeconds:F1}s pairs={done}/{expected} legs={done * settingsByLeg.Length}");
using var timer = new Timer(_ =>
{
    if (File.Exists(Path.Combine(output, "cancel"))) stop.Cancel();
    Beat();
}, null, 0, 30000);
try
{
    var settings = new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = stop.Token };
    Parallel.For(0, expected, settings, () => new Local1300CpuRunner(args[0]), (i, _, runner) =>
    {
        int group = first + i / modes.Length, mode = i % modes.Length;
        int scenario = focus ? mode + 2 : mode;
        string name = $"{group}-{modes[mode]}";
        try
        {
            int player = group % 4, dealer = group / 4 % 4, block = group / 16;
            var suit = new[] { T.ChinitsuMan, T.ChinitsuPin, T.ChinitsuSou }[(block + dealer + player) % 3];
            T[] kinds = [suit, T.Daisangen, T.Daisuushii, T.Kokushi];
            int idx = (player + dealer + block) % 4;
            var selected = new T?[4];
            selected[player] = kinds[scenario < 4 ? scenario : idx];
            if (scenario >= 4)
            {
                int other = (player + 1 + block % 3) % 4;
                selected[other] = scenario == 4 ? selected[player] : kinds[(idx + 1 + (block + player) % 3) % 4];
            }
            var plans = Enumerable.Range(0, 4).Where(s => selected[s].HasValue)
                .Select(s => new SeatShufflePlan(s, new ShuffleSelection(selected[s]))).ToArray();
            var targets = selected.Select(t => t.HasValue ? Enum.Parse<AiShuffleTarget>(t.Value.ToString()) : (AiShuffleTarget?)null).ToArray();
            var wall = Shape(group, dealer, plans);
            var spec = new RoundSpec(name, dealer, 1, dealer, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
            var start = RoundStateMachine.CreateDealt(spec, TilePositionMap.CreateDealt(wall, dealer));
            var legs = settingsByLeg.Select(b => new Leg(b.Budget, b.Policy)).ToArray();
            var trial = new RoundTrial(runner, targets, stop.Token);
            trial.Run(start, legs);
            if (legs.Any(l => l.Points.Length != 4 || l.Calls == 0)) throw new InvalidDataException("Incomplete round.");
            if (count == 1)
            {
                // Prove that shared prefixes give the same evidence as separate full rounds.
                foreach (var leg in legs)
                {
                    var single = new Leg(leg.Budget, leg.Policy);
                    trial.Run(start, [single]);
                    if (JsonSerializer.Serialize(single) != JsonSerializer.Serialize(leg))
                        throw new InvalidDataException($"Fork mismatch at B={leg.Budget}");
                }
            }
            using var stream = new FileStream(Path.Combine(output, name + ".json"), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(stream, new
            {
                group, mode = modes[mode], dealer, goals = selected.Select(t => t?.ToString()), legs
            });
            Interlocked.Increment(ref done);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Console.Error.WriteLine($"failure={name} {ex}");
            stop.Cancel();
            throw;
        }
        return runner;
    }, runner => runner.Dispose());
    Beat();
    return done == expected ? 0 : 1;
}
catch (Exception ex) { Console.Error.WriteLine(ex.GetBaseException().Message); Beat(); return 1; }

static RecordedRandomDraw Shape(int group, int dealer, SeatShufflePlan[] plans)
{
    var random = new Random(21015000 + group);
    var order = Enumerable.Range(0, 136).Select(i => new TileId(i)).ToArray();
    for (int i = 135; i > 0; i--)
    {
        int j = random.Next(i + 1);
        (order[i], order[j]) = (order[j], order[i]);
    }
    var choices = new Random(77856101 + group);
    var raw = Enumerable.Range(0, 512).Select(_ => choices.NextDouble()).ToArray();
    var config = ShuffleConfig.ForBalancedRound();
    var probe = ShuffleWallSynthesizer.Shape("probe", order, raw, dealer, plans, config);
    if (probe.Error?.Code != ShuffleSynthesisErrorCode.TraceNotFullyConsumed)
        throw new InvalidDataException($"Unexpected trace result: {probe.Error}");
    var result = ShuffleWallSynthesizer.Shape("deal", order, raw[..probe.ConsumedRandomCount], dealer, plans, config);
    if (!result.IsSuccess || result.ActivePlanCount != plans.Length || result.Wall!.WallOrder.Distinct().Count() != 136 ||
        !result.Wall.WallOrder.Skip(122).SequenceEqual(order.Skip(122)))
        throw new InvalidDataException($"Invalid wall: {result.Error}");
    return result.Wall;
}
