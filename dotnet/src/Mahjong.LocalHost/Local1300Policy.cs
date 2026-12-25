using System;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;

namespace Mahjong.LocalHost
{
    // One session per driver. A timed-out job keeps ownership until its native call returns.
    internal sealed class Local1300Policy : IDisposable
    {
        private readonly Lazy<IModelRunner> _runner;
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private int _closing;

        internal Local1300Policy(Func<IModelRunner> factory)
        {
            _runner = new Lazy<IModelRunner>(factory);
        }

        internal async Task<LocalOrdinaryPolicyResult> ChooseAsync(SeatFrame frame, CancellationToken token)
        {
            await _gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (Volatile.Read(ref _closing) != 0) throw new ObjectDisposedException(nameof(Local1300Policy));
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    int index = Local1300V4Encoder.SelectBaseline(frame, _runner.Value, token, out int calls);
                    token.ThrowIfCancellationRequested();
                    return new LocalOrdinaryPolicyResult(index, calls);
                }, token).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closing, 1) != 0) return;
            // Do not block shutdown on a cancelled native call or startup.
            _ = CloseAsync();
        }

        private async Task CloseAsync()
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_runner.IsValueCreated && _runner.Value is IDisposable resource) resource.Dispose();
            }
            finally { _gate.Release(); }
        }
    }
}
