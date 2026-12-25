using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Mahjong.Ai;
using Mahjong.Ai.Onnx;
using Mahjong.Ai.Tests;

bool verify = args.Length == 2 && args[1] == "--verify";
bool goals = args.Length == 2 && args[1] == "--goals";
if (!verify && !goals && args.Length != 1 && args.Length != 4)
{
    Console.Error.WriteLine("Local1300Verifier <model.onnx> [--verify | --goals | firstSyntheticId count newOutput.jsonl]");
    return 2;
}

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(verify || goals ? 180 : 30));
Console.CancelKeyPress += (_, e) => { e.Cancel = true; timeout.Cancel(); };
using var runner = new Local1300CpuRunner(args[0]);
if (args.Length == 1)
{
    CpuChecks.Run(runner, timeout.Token);
    Console.WriteLine("Local1300V4 CPU startup, baseline, concurrency and rejection checks passed.");
    return 0;
}

if (goals)
{
    GoalChecks.Run(runner, timeout.Token);
    return 0;
}

if (verify)
{
    // Fixed order of the batches checked against the legacy CPU worker.
    var batches = new (int Start, int Count)[]
    {
        (0, 16), (100, 26), (200, 23), (223, 46), (269, 46),
        (315, 46), (361, 46), (407, 23), (430, 33), (1000, 32),
        (26000, 48), (37000, 48), (48000, 48), (62000, 48), (73000, 48),
        (84000, 48), (95000, 48), (900, 15), (915, 1), (136000, 48)
    };
    using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var batch in batches)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        RunBatch(batch.Start, batch.Count, limit.Token, null, digest);
    }
    const string expected = "DE71FF2C6373E5F5C414FF9D66995BBDDB064B99635C87265D0605374674AE15";
    string actual = Convert.ToHexString(digest.GetHashAndReset());
    if (actual != expected) throw new InvalidDataException($"Decision or mask regression: {actual}");
    Console.WriteLine($"Verified {batches.Sum(b => b.Count)} synthetic windows. SHA256={actual}");
    return 0;
}

if (!int.TryParse(args[1], out int start) || !int.TryParse(args[2], out int count) || count is < 1 or > 48)
    throw new ArgumentException("Expected 1 to 48 consecutive synthetic cases.");
using var output = new StreamWriter(File.Open(args[3], FileMode.CreateNew, FileAccess.Write));
RunBatch(start, count, timeout.Token, output, null);
return 0;

// Only synthetic fixtures can enter the verifier. No live seat or game log.
void RunBatch(int firstId, int size, CancellationToken token, TextWriter? writer, IncrementalHash? hash)
{
    int decisions = 0, isolated = 0, empty = 0, calls = 0, lastPass = 0;
    foreach (int id in Enumerable.Range(firstId, size))
    {
        token.ThrowIfCancellationRequested();
        var (frame, stage) = P4DecisionCases.Make(id);
        var o = frame.Observation;
        string status;
        int? index = null;
        ModelStageDiagnostic? first = null, second = null;
        try
        {
            if (stage == EncoderStage.Normal)
            {
                var result = Local1300V4Encoder.DiagnoseBaseline(frame, runner, token);
                if (hash != null)
                {
                    var disabled = new GoalStrategyContext(frame, AiShuffleTarget.Kokushi);
                    var preserved = GoalStrategy.Evaluate(disabled, result, _ => 0, token);
                    if (!ReferenceEquals(preserved.Action, result.Action) || preserved.LossQ != 0)
                        throw new InvalidDataException($"Disabled strategy changed action for {id}.");
                }
                index = result.CandidateIndex;
                first = result.Primary;
                second = result.Secondary;
                status = result.LastTurnPass ? "lastPass" : "decision";
            }
            else
            {
                first = Local1300V4Encoder.DiagnoseScores(frame, stage, runner, token);
                status = "stage";
            }
        }
        catch (NoCommonActionException)
        {
            status = "empty";
        }
        if (status == "empty") empty++;
        else if (status == "stage") isolated++;
        else if (status == "lastPass") lastPass++;
        else decisions++;
        calls += (first == null ? 0 : 1) + (second == null ? 0 : 1);
        if (hash != null)
        {
            var line = new StringBuilder().Append(id).Append('|').Append(status).Append('|').Append(index ?? -1);
            if (index.HasValue)
            {
                var action = o.LegalActions[index.Value];
                line.Append('|').Append(action.Kind).Append('|').Append(action.Tile?.Value ?? -1)
                    .Append('|').AppendJoin(',', action.Tiles.Select(t => t.Value));
            }
            foreach (var stageResult in new[] { first, second }.OfType<ModelStageDiagnostic>())
            {
                line.Append('|').Append(stageResult.Stage).Append('|').Append(stageResult.BestSlot).Append('|');
                foreach (bool bit in stageResult.Mask) line.Append(bit ? '1' : '0');
            }
            hash.AppendData(Encoding.ASCII.GetBytes(line.Append('\n').ToString()));
        }
        if (writer != null)
        {
            var stages = new[] {first, second}.OfType<ModelStageDiagnostic>().Select(s => new {
                stage = s.Stage.ToString(), slot = s.BestSlot, mask = s.Mask,
                q = s.Scores.Select((v, i) => s.Mask[i] ? (float?)v : null).ToArray()
            }).ToArray();
            writer.WriteLine(JsonSerializer.Serialize(new {
                id, status, index, stages, seat = o.Seat, draw = o.MyDrawnTileId?.Value,
                candidates = o.LegalActions.Select(a => new {kind = a.Kind.ToString(), tile = a.Tile?.Value,
                    tiles = a.Tiles.Select(t => t.Value).ToArray()})
            }));
            writer.Flush();
        }
    }
    Console.WriteLine($"start={firstId} windows={size} decisions={decisions} isolated={isolated} empty={empty} lastPass={lastPass} calls={calls}");
}
