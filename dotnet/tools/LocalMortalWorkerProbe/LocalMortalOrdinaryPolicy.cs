using System;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;

namespace Mahjong.LocalHost
{
    /// <summary>Local-only policy owning one worker process and one loaded model session.</summary>
    public sealed class LocalMortalOrdinaryPolicy : ILocalRequestPolicy
    {
        Mahjong.TableRuntime.ITableAiRequestSource ILocalRequestPolicy.CreateSource(
            Mahjong.Domain.RoundStateMachine round, Mahjong.Domain.TileId? draw) => new LocalMortalRequestSource(round, draw);

        private readonly LocalMortalWorker _worker;
        internal LocalMortalWorker WorkerForTest => _worker;
        internal Func<AiObservation, LocalOrdinaryPolicyResult, CancellationToken, Task>? AfterChoiceForTest { get; set; }
        internal Action<AiObservation, string>? ObserveRequestForTest { get; set; }

        public LocalMortalOrdinaryPolicy(string pythonPath, string workerPath, string modelPath)
        {
            _worker = new LocalMortalWorker(pythonPath, workerPath, modelPath);
        }

        internal LocalMortalOrdinaryPolicy(string pythonPath, string workerPath, string modelPath, string encoderShaForTest)
        {
            _worker = new LocalMortalWorker(pythonPath, workerPath, modelPath, encoderShaOverrideForTest: encoderShaForTest);
        }

        public async Task<LocalOrdinaryPolicyResult> ChooseOptionAsync(
            AiObservation observation, string? seatRequest, string? seatRequestError, CancellationToken cancellationToken)
        {
            if (observation == null) throw new ArgumentNullException(nameof(observation));
            if (seatRequest == null) throw new LocalMortalRequestException(seatRequestError);
            ObserveRequestForTest?.Invoke(observation, seatRequest);
            LocalMortalWorkerResult result = await _worker.ChooseAsync(seatRequest, cancellationToken).ConfigureAwait(false);
            var choice = new LocalOrdinaryPolicyResult(result.Index, result.InferenceCalls);
            if (AfterChoiceForTest != null)
                await AfterChoiceForTest(observation, choice, cancellationToken).ConfigureAwait(false);
            return choice;
        }

        public void Dispose() => _worker.Dispose();
    }

    internal sealed class LocalMortalRequestException : Exception, ILocalPolicyError
    {
        internal LocalMortalRequestException(string? reason) : base("Seat-scoped request is unavailable.")
        {
            Reason = reason == "OPENING_UNAVAILABLE" || reason == "CHEAT_HISTORY" || reason == "UNSUPPORTED_HISTORY" ||
                     reason == "UNSUPPORTED_CANDIDATE" || reason == "IDENTITY_MISMATCH" ? reason : "CAPTURE_FAILED";
        }
        public string Reason { get; }
    }
}
