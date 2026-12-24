#nullable enable
using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Domain;
using Mahjong.LocalHost;
using Mahjong.Unity.App;
using Mahjong.Unity.Platform;

namespace Mahjong.Unity.Tests.PlayMode
{
    // Test-only composition: the normal LocalHost actor and channel still adjudicate every AI action.
    internal sealed class V3ControlledCallChannelFactory : ITableChannelFactory
    {
        private readonly UnityAppPaths _paths; private readonly int _seat; private readonly RoundMeldKind _kind;
        private readonly V3ControlledCallPolicy _policy; private readonly V3ControlledCallObserver _observer;
        internal V3ControlledCallChannelFactory(UnityAppPaths paths, int seat, RoundMeldKind kind, V3ControlledCallPolicy policy, V3ControlledCallObserver observer)
        { _paths = paths; _seat = seat; _kind = kind; _policy = policy; _observer = observer; }
        public async Task<ITableChannel> CreateAsync(TableTransportKind kind, CancellationToken cancellationToken)
        {
            if (kind != TableTransportKind.Local) throw new NotSupportedException();
            var baseline = new C04PlayerCheatChannelFactory(_paths, C04PlayerCheatScenario.AuthorizedThreeCheats, ordinaryPolicyForTest: _policy);
            LocalTableHostOptions options = baseline.CreateOptions();
            options.AiDecisionObserver = _observer;
            options.Ai.DiscardDelay = TimeSpan.FromSeconds(2);
            options.UseFourSecondTurns = true;
            options.Environment = LocalHostEnvironment.System;
            var initial = typeof(LocalTableHostOptions).GetProperty("InitialRound", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("LocalHost test round seam unavailable.");
            initial.SetValue(options, V3ControlledCallFixtures.BuildInitial(_seat, _kind));
            ITableChannel inner = await LocalTableHost.CreateChannelAsync(options, cancellationToken).ConfigureAwait(false);
            return new TicketChannel(inner, LocalTableHost.IssueTicket(options));
        }
        internal sealed class TicketChannel : ITableChannel, ILocalTableTicketSource
        {
            private readonly ITableChannel _inner;
            internal TicketChannel(ITableChannel inner, string ticket) { _inner = inner; SessionTicket = ticket; }
            public string SessionTicket { get; }
            public bool IsOpen => _inner.IsOpen;
            public Task OpenAsync(TableChannelConnectRequest request, CancellationToken cancellationToken) => _inner.OpenAsync(request, cancellationToken);
            public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken) => _inner.SendAsync(frame, cancellationToken);
            public Task<ReadOnlyMemory<byte>> ReceiveAsync(CancellationToken cancellationToken) => _inner.ReceiveAsync(cancellationToken);
            public Task CloseAsync(TableChannelCloseReason reason, CancellationToken cancellationToken) => _inner.CloseAsync(reason, cancellationToken);
        }
    }
    // The older C04 fixture otherwise runs AI discards without the Local Lite delay.
    // Use the production timing while retaining its real LocalHost round and policy.
    internal sealed class V3NormalTimingChiChannelFactory : ITableChannelFactory
    {
        private readonly UnityAppPaths _paths;
        private readonly ILocalOrdinaryPolicy _policy;
        internal V3NormalTimingChiChannelFactory(UnityAppPaths paths, ILocalOrdinaryPolicy policy) { _paths = paths; _policy = policy; }
        public async Task<ITableChannel> CreateAsync(TableTransportKind kind, CancellationToken cancellationToken)
        {
            if (kind != TableTransportKind.Local) throw new NotSupportedException();
            var baseline = new C04PlayerCheatChannelFactory(_paths, C04PlayerCheatScenario.AuthorizedThreeCheats,
                revealLocalWallPositions: true, ordinaryPolicyForTest: _policy);
            LocalTableHostOptions options = baseline.CreateOptions();
            options.Ai.DiscardDelay = TimeSpan.FromSeconds(2);
            options.UseFourSecondTurns = true;
            options.Environment = LocalHostEnvironment.System;
            ITableChannel inner = await LocalTableHost.CreateChannelAsync(options, cancellationToken).ConfigureAwait(false);
            return new V3ControlledCallChannelFactory.TicketChannel(inner, LocalTableHost.IssueTicket(options));
        }
    }
    internal sealed class V3ControlledCallObserver : ILocalAiDecisionObserver
    {
        internal readonly ConcurrentQueue<LocalAiDecisionRecord> Records = new ConcurrentQueue<LocalAiDecisionRecord>();
        public void OnDecision(LocalAiDecisionRecord record) => Records.Enqueue(record);
    }
}
