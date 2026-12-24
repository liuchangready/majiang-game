#nullable enable
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.UI.Session;
using UnityEngine;

namespace Mahjong.Unity.App
{
    public enum ShutdownOutcome
    {
        Completed = 0,
        PumpBarrierTimeout = 1,
        CloseTimeout = 2,
        AlreadyIncomplete = 3,
        CloseFault = 4,
        PumpFault = 5
    }

    public sealed class ShutdownResult
    {
        public ShutdownOutcome Outcome { get; }
        public bool Quarantined { get; }
        public bool MenuAllowed { get; }
        public ShutdownOutcome? PriorOutcome { get; }

        public ShutdownResult(ShutdownOutcome outcome, bool quarantined, bool menuAllowed, ShutdownOutcome? priorOutcome = null)
        {
            Outcome = outcome;
            Quarantined = quarantined;
            MenuAllowed = menuAllowed;
            PriorOutcome = priorOutcome;
        }

        public static ShutdownResult Completed() => new ShutdownResult(ShutdownOutcome.Completed, false, true);
        public static ShutdownResult PumpBarrierTimeout() => new ShutdownResult(ShutdownOutcome.PumpBarrierTimeout, true, false);
        public static ShutdownResult CloseTimeout() => new ShutdownResult(ShutdownOutcome.CloseTimeout, true, false);
        public static ShutdownResult CloseFault() => new ShutdownResult(ShutdownOutcome.CloseFault, true, false);
        public static ShutdownResult PumpFault() => new ShutdownResult(ShutdownOutcome.PumpFault, true, false);
        public static ShutdownResult AlreadyIncomplete(ShutdownOutcome prior, bool quarantined) =>
            new ShutdownResult(ShutdownOutcome.AlreadyIncomplete, quarantined, false, prior);
    }

    public sealed class SessionCoordinator : ISessionView, ISessionViewLifecycleFence, ITableCommandSink, ILocalWallPositionRefresh
    {
        private readonly IGameSession? _session;
        private readonly TableSessionOperationQueue? _operationQueue;
        private readonly ITableChannel? _channel;
        private readonly MainThreadDispatcher _dispatcher;
        private readonly AppConfig _config;

        // Test-only barrier around the owner capture. Production passes null
        // and always uses TableSessionOperationQueue.CaptureAsync; the overload
        // lets directed tests hold an accepted batch across a rebind without
        // creating a second coordinator/UI or reading live session state.
        private readonly Func<Task<TableSessionQueueSnapshot?>>? _captureProvider;

        private readonly object _stateGate = new object();
        private SessionViewState _currentViewState;
        private long _currentGeneration;
        private long _acceptedSequence;
        private SessionAuthority? _acceptedAuthority;

        private readonly CancellationTokenSource _runCts = new CancellationTokenSource();
        private Task? _pumpTask;
        private Task<ShutdownResult>? _shutdownTask;
        private ShutdownResult? _terminal;
        private bool _quarantined;
        private bool _shutdownRequested;
        private int _activeSubmissions;
        private TaskCompletionSource<bool>? _submissionsDrained;

        public event EventHandler<SessionViewState>? Changed;
        public event EventHandler<TableReceiptResolvedEventArgs>? ReceiptResolved;

        public SessionViewState Current
        {
            get
            {
                lock (_stateGate) return _currentViewState;
            }
        }

        public long CurrentGeneration => _currentGeneration;
        public bool IsQuarantined => _quarantined;
        public ShutdownResult? TerminalResult => _terminal;
        public CancellationToken RunToken => _runCts.Token;

        public bool CanSubmit
        {
            get
            {
                lock (_stateGate)
                {
                    return _terminal == null && !_quarantined && _operationQueue != null && _operationQueue.State == TableConnectionState.Ready;
                }
            }
        }

        public long Generation => _currentGeneration;
        public bool IsInitialOpeningConnection => !_shutdownRequested && !_quarantined &&
            _channel is Mahjong.LocalHost.ILocalFreshOpeningSource source && source.IsInitialOpeningConnection;

        public bool TryConsumeFreshOpening(out ulong version, out ulong sequence)
        {
            version = 0; sequence = 0;
            return _channel is Mahjong.LocalHost.ILocalFreshOpeningSource source && source.TryConsumeFreshOpening(out version, out sequence);
        }

        /// <summary>
        /// Highest snapshot acceptance sequence assigned before owner capture.
        /// It advances even while the view publication is still pending.
        /// </summary>
        public long AcceptedSequence => Interlocked.Read(ref _acceptedSequence);

        /// <summary>Newest accepted authorization identity, before capture.</summary>
        public SessionAuthority? AcceptedAuthority
        {
            get
            {
                lock (_stateGate) return _acceptedAuthority;
            }
        }

        public SessionCoordinator(
            IGameSession? session,
            TableSessionOperationQueue? operationQueue,
            ITableChannel? channel,
            MainThreadDispatcher dispatcher,
            AppConfig config,
            long generation = 1,
            Func<Task<TableSessionQueueSnapshot?>>? captureProvider = null)
        {
            _session = session;
            _operationQueue = operationQueue;
            _channel = channel;
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _config = config ?? new AppConfig();
            _currentGeneration = generation;
            _captureProvider = captureProvider;

            // Synchronize dispatcher generation with session generation
            _dispatcher.CurrentGeneration = _currentGeneration;
            _dispatcher.Overflowed += OnDispatcherOverflowed;

            _currentViewState = new SessionViewState(
                _currentGeneration,
                _operationQueue?.State ?? _session?.State ?? TableConnectionState.Closed,
                _operationQueue?.Binding ?? _session?.Binding,
                null,
                null,
                null,
                Array.Empty<PendingCommandSnapshot>(),
                _operationQueue?.LastError ?? _session?.LastError);

            if (_session != null)
            {
                _session.SnapshotChanged += OnSessionSnapshotChanged;
                _session.ReceiptResolved += OnSessionReceiptResolved;
            }
        }

        public void SetPumpTask(Task pumpTask)
        {
            _pumpTask = pumpTask;
        }

        private void OnDispatcherOverflowed()
        {
            lock (_stateGate)
            {
                _quarantined = true;
                _runCts.Cancel();
                _currentViewState = new SessionViewState(
                    _currentGeneration,
                    TableConnectionState.Closed,
                    _operationQueue?.Binding ?? _session?.Binding,
                    _currentViewState.PlayerSnapshot,
                    _currentViewState.PublicSnapshot,
                    _currentViewState.RoomSnapshot,
                    _currentViewState.PendingCommands,
                    "UI_DISPATCH_OVERFLOW");
            }
        }

        private void OnSessionSnapshotChanged(object? sender, TableSnapshotChangedEventArgs e)
        {
            lock (_stateGate)
            {
                if (_terminal != null || _quarantined) return;
            }

            // Copy the snapshot at the instant the Client accepted it. The
            // session may publish a later binding/snapshot before the owner
            // capture below completes; an old event must never be paired with
            // that later identity.
            PlayerSnapshot? player = e.PlayerSnapshot?.Clone();
            PublicSnapshot? publicSnapshot = e.PublicSnapshot?.Clone();
            RoomUpdate? room = e.RoomSnapshot?.Clone();
            TableVisibleEventBatch batch = e.VisibleEventBatch ?? TableVisibleEventBatch.Empty;
            long acceptedSequence = Interlocked.Increment(ref _acceptedSequence);
            if (batch.Kind != TableVisibleEventBatchKind.None)
            {
                SessionAuthority authority = SessionAuthority.FromAccepted(
                    acceptedSequence,
                    batch,
                    player,
                    publicSnapshot,
                    _session?.State ?? _operationQueue?.State ?? TableConnectionState.Ready);
                lock (_stateGate)
                {
                    _acceptedAuthority = authority;
                }
            }

            long gen = _currentGeneration;
            if (_operationQueue != null)
            {
                _ = EnqueueCaptureAndPublishAsync(
                    gen,
                    e.IsFullBaseline,
                    e.Cursor,
                    player,
                    publicSnapshot,
                    room,
                    batch,
                    acceptedSequence);
            }
            else
            {
                TableSessionBinding? binding = _session?.Binding;
                if (!BatchMatchesAccepted(batch, binding, player, publicSnapshot))
                {
                    Debug.LogWarning("[SessionCoordinator] Dropped snapshot whose typed batch identity no longer matches the accepted binding/snapshot.");
                    return;
                }

                var viewState = new SessionViewState(
                    gen,
                    _session?.State ?? TableConnectionState.Ready,
                    binding,
                    player,
                    publicSnapshot,
                    room,
                    _session?.PendingCommands ?? Array.Empty<PendingCommandSnapshot>(),
                    _session?.LastError,
                    e.IsFullBaseline,
                    e.Cursor,
                    batch,
                    acceptedSequence,
                    CaptureLocalWall(binding, player, _session?.State ?? TableConnectionState.Ready));

                Publish(gen, viewState);
            }
        }

        private async Task EnqueueCaptureAndPublishAsync(
            long gen,
            bool isFullBaseline,
            Mahjong.Contracts.StreamCursor? cursor,
            PlayerSnapshot? player,
            PublicSnapshot? publicSnapshot,
            RoomUpdate? room,
            TableVisibleEventBatch batch,
            long acceptedSequence)
        {
            try
            {
                if (_operationQueue == null) return;
                var capture = _captureProvider != null
                    ? await _captureProvider().ConfigureAwait(false)
                    : await _operationQueue.CaptureAsync(CancellationToken.None).ConfigureAwait(false);
                lock (_stateGate)
                {
                    if (_terminal != null || _quarantined || gen != _currentGeneration) return;
                }

                TableSessionBinding? binding = capture?.Binding ?? _session?.Binding;
                if (!BatchMatchesAccepted(batch, binding, player, publicSnapshot))
                {
                    Debug.LogWarning("[SessionCoordinator] Dropped a delayed snapshot that a newer binding/epoch superseded; no stale event was rebased.");
                    return;
                }

                var viewState = new SessionViewState(
                    gen,
                    capture?.State ?? _operationQueue.State,
                    binding,
                    player,
                    publicSnapshot,
                    room,
                    capture?.PendingCommands ?? (IReadOnlyList<PendingCommandSnapshot>)(_session?.PendingCommands ?? Array.Empty<PendingCommandSnapshot>()),
                    capture?.LastError ?? _operationQueue.LastError,
                    isFullBaseline,
                    cursor,
                    batch,
                    acceptedSequence,
                    CaptureLocalWall(binding, player, capture?.State ?? _operationQueue.State));

                Publish(gen, viewState);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Capture exception: {ex.Message}");
            }
        }

        private static bool BatchMatchesAccepted(
            TableVisibleEventBatch batch,
            TableSessionBinding? binding,
            PlayerSnapshot? player,
            PublicSnapshot? publicSnapshot)
        {
            if (batch == null || batch.Kind == TableVisibleEventBatchKind.None)
            {
                // Legacy fake session: no typed batch identity to cross-check.
                return true;
            }

            if (binding == null)
            {
                return false;
            }

            if (!string.Equals(batch.SessionId, binding.SessionId.Value, StringComparison.Ordinal) ||
                !string.Equals(batch.RoomId, binding.RoomId.Value, StringComparison.Ordinal) ||
                batch.Role != binding.Role ||
                batch.Seat != binding.SeatId ||
                batch.BindingEpoch != binding.BindingEpoch.Value ||
                batch.ConnectionEpoch != binding.ConnectionEpoch.Value ||
                batch.OwnerEpoch != binding.OwnerEpoch.Value ||
                !string.Equals(batch.ScopeId, binding.Scope.ScopeId.Value, StringComparison.Ordinal))
            {
                return false;
            }

            // The Client intentionally retains the old PlayerSnapshot when the
            // binding becomes Spectator. Validate against the snapshot owned by
            // the accepted batch role, never another role's cache.
            PlayerSnapshot? rolePlayer = batch.Role == ProtocolRole.Player ? player : null;
            PublicSnapshot? rolePublic = batch.Role == ProtocolRole.Spectator ? publicSnapshot : null;
            ulong? stateVersion = rolePlayer?.StateVersion ?? rolePublic?.StateVersion;
            ulong? eventSeq = rolePlayer?.EventSeq ?? rolePublic?.EventSeq;
            string? roundId = rolePlayer?.RoundId ?? rolePublic?.RoundId;
            if (stateVersion.HasValue && stateVersion.Value != batch.StateVersion)
            {
                return false;
            }

            if (eventSeq.HasValue && eventSeq.Value != batch.EventSeq)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(roundId) &&
                !string.IsNullOrEmpty(batch.RoundId) &&
                !string.Equals(roundId, batch.RoundId, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }

        private LocalWallPositionView? CaptureLocalWall(TableSessionBinding? binding, PlayerSnapshot? player, TableConnectionState state)
        {
            if (!_config.localLiteMode || state != TableConnectionState.Ready || binding == null || binding.Role != ProtocolRole.Player || player?.PrivateView == null ||
                player.Cursor == null || player.PrivateView.Control == null || player.PrivateView.Control.ControlledByComputer ||
                player.PrivateView.Seat != binding.SeatId || !string.Equals(player.SessionId, binding.SessionId.Value, StringComparison.Ordinal) ||
                _channel is not ILocalWallPositionSource source) return null;
            return source.TryGetLocalWallPositions(player.SessionId, player.RoundId, binding.SeatId, binding.BindingEpoch.Value,
                player.StateVersion, player.EventSeq, player.Cursor.StreamVersion, player.Cursor.ProjectionSeq, out var positions)
                ? positions : null;
        }

        public void TryRefreshLocalWallPositions()
        {
            SessionViewState current;
            long gen;
            lock (_stateGate)
            {
                if (_terminal != null || _quarantined || _shutdownRequested) return;
                current = _currentViewState;
                gen = _currentGeneration;
            }
            if (current.State != TableConnectionState.Ready || current.LocalWallPositions != null ||
                current.PlayerSnapshot?.PrivateView?.Cheat?.BeamSwap == null || current.AcceptanceSequence <= 0) return;
            TableSessionBinding? binding = _operationQueue?.Binding ?? _session?.Binding;
            LocalWallPositionView? positions = CaptureLocalWall(binding, current.PlayerSnapshot, current.State);
            if (positions == null || binding == null) return;
            var refreshed = new SessionViewState(gen, current.State, binding, current.PlayerSnapshot, current.PublicSnapshot,
                current.RoomSnapshot, current.PendingCommands, current.LastError, false, current.Cursor,
                TableVisibleEventBatch.Empty, current.AcceptanceSequence, positions);
            if (!SessionAuthority.FromView(current).Matches(refreshed)) return;
            lock (_stateGate)
            {
                if (_terminal != null || _quarantined || _shutdownRequested || gen != _currentGeneration ||
                    !ReferenceEquals(current, _currentViewState) || Interlocked.Read(ref _acceptedSequence) != current.AcceptanceSequence) return;
                _currentViewState = refreshed;
            }
            _dispatcher.Post(() =>
            {
                lock (_stateGate)
                {
                    if (_terminal != null || _quarantined || gen != _currentGeneration ||
                        !ReferenceEquals(_currentViewState, refreshed) || Interlocked.Read(ref _acceptedSequence) != refreshed.AcceptanceSequence) return;
                }
                Changed?.Invoke(this, refreshed);
            }, gen);
        }

        private void OnSessionReceiptResolved(object? sender, TableReceiptResolvedEventArgs e)
        {
            if (e == null) return;
            long gen;
            lock (_stateGate)
            {
                if (_terminal != null || _quarantined) return;
                gen = _currentGeneration;
            }

            _dispatcher.Post(() =>
            {
                lock (_stateGate)
                {
                    if (_terminal != null || _quarantined || gen != _currentGeneration)
                    {
                        return;
                    }
                }

                ReceiptResolved?.Invoke(this, e);
            }, gen);
        }

        public void Publish(long generation, SessionViewState state)
        {
            if (state == null) return;

            lock (_stateGate)
            {
                if (_terminal != null || _quarantined)
                {
                    return;
                }

                if (generation != _currentGeneration)
                {
                    return;
                }

                // A late capture may carry an older acceptance sequence than a
                // newer accepted revocation/binding/round. It must never roll
                // the authoritative view or AcceptedAuthority back to the old
                // identity, even when Current still holds an even older view.
                if (state.AcceptanceSequence <= 0)
                {
                    _currentViewState = state;
                }
                else
                {
                    long accepted = Interlocked.Read(ref _acceptedSequence);
                    if (state.AcceptanceSequence >= accepted)
                    {
                        if (state.AcceptanceSequence > accepted)
                        {
                            Interlocked.Exchange(ref _acceptedSequence, state.AcceptanceSequence);
                        }

                        _currentViewState = state;
                        _acceptedAuthority = SessionAuthority.FromView(state);
                    }
                }
            }

            _dispatcher.Post(() =>
            {
                lock (_stateGate)
                {
                    if (_terminal != null || _quarantined || generation != _currentGeneration)
                    {
                        return;
                    }
                }

                Changed?.Invoke(this, state);
            }, generation);
        }

        public async Task<CommandSubmission> SubmitAsync(ProtocolCommand command, CancellationToken cancellationToken)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));

            TableSessionOperationQueue? queue;
            lock (_stateGate)
            {
                if (_terminal != null || _quarantined || _shutdownRequested)
                {
                    throw new InvalidOperationException($"SessionCoordinator is closing, closed or quarantined (Outcome={_terminal?.Outcome}, Quarantined={_quarantined}).");
                }

                queue = _operationQueue;
                if (queue == null)
                {
                    throw new InvalidOperationException("No active TableSessionOperationQueue to submit command.");
                }
                _activeSubmissions++;
                if (_activeSubmissions == 1)
                    _submissionsDrained = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            try
            {
                using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _runCts.Token);
                return await queue.SubmitAsync(command, linkedCts.Token).ConfigureAwait(false);
            }
            finally
            {
                TaskCompletionSource<bool>? drained = null;
                lock (_stateGate)
                {
                    _activeSubmissions--;
                    if (_activeSubmissions == 0)
                    {
                        drained = _submissionsDrained;
                        _submissionsDrained = null;
                    }
                }
                drained?.TrySetResult(true);
            }
        }

        public Task<ShutdownResult> ShutdownAsync(string reason = "APP_QUIT")
        {
            lock (_stateGate)
            {
                if (_terminal != null)
                {
                    return Task.FromResult(ShutdownResult.AlreadyIncomplete(_terminal.Outcome, _terminal.Quarantined));
                }

                if (_shutdownTask != null)
                {
                    return _shutdownTask;
                }

                _shutdownRequested = true;
                _shutdownTask = RunShutdownOnceAsync(reason);
                return _shutdownTask;
            }
        }

        private async Task<ShutdownResult> RunShutdownOnceAsync(string reason)
        {
            try
            {
                // One deadline governs accepted submissions and all same-scope
                // reconciliation captures/queries. A timed out authority stays
                // alive and quarantined; it is never reported cleanly closed.
                if (_operationQueue != null)
                {
                    DateTime deadline = DateTime.UtcNow.AddMilliseconds(Math.Max(1, _config.closeTimeoutMs));
                    Task? drainSubmissions;
                    lock (_stateGate) drainSubmissions = _activeSubmissions == 0 ? null : _submissionsDrained?.Task;
                    if (drainSubmissions != null && !await WaitUntilAsync(drainSubmissions, deadline).ConfigureAwait(false))
                        return Quarantine(ShutdownResult.CloseTimeout());

                    TableSessionQueueSnapshot? pending = await CaptureUntilAsync(deadline).ConfigureAwait(false);
                    if (pending == null)
                        return Quarantine(ShutdownResult.CloseTimeout());

                    bool hasUnqueried = false;
                    bool hasInFlight = false;
                    foreach (PendingCommandSnapshot command in pending.PendingCommands)
                    {
                        hasUnqueried |= command.NeedsReconciliation && !command.QueryInFlight;
                        hasInFlight |= command.QueryInFlight;
                    }

                    if (hasUnqueried)
                    {
                        // A transiently disconnected Client still needs its
                        // unresolved commands captured. It cannot safely query
                        // the old authority until Ready again, so retain that
                        // authority and quarantine instead of treating the
                        // non-Ready state as an empty queue.
                        if (_operationQueue.State != TableConnectionState.Ready)
                            return Quarantine(ShutdownResult.CloseFault());

                        Task reconcile = _operationQueue.ReconcilePendingAsync(CancellationToken.None);
                        if (!await WaitUntilAsync(reconcile, deadline).ConfigureAwait(false))
                            return Quarantine(ShutdownResult.CloseTimeout());
                        await reconcile.ConfigureAwait(false);
                    }

                    pending = await CaptureUntilAsync(deadline).ConfigureAwait(false);
                    if (pending == null) return Quarantine(ShutdownResult.CloseTimeout());
                    hasInFlight = false;
                    bool unresolvedAfterQuery = false;
                    foreach (PendingCommandSnapshot command in pending.PendingCommands)
                    {
                        hasInFlight |= command.QueryInFlight;
                        unresolvedAfterQuery |= command.NeedsReconciliation;
                    }
                    if (!hasInFlight && unresolvedAfterQuery)
                    {
                        // Unknown is not proof of non-application. Preserve this
                        // authority and its durable request evidence for recovery.
                        return Quarantine(ShutdownResult.CloseFault());
                    }

                    while (hasInFlight)
                    {
                        if (!await WaitUntilAsync(Task.Delay(20), deadline).ConfigureAwait(false))
                            return Quarantine(ShutdownResult.CloseTimeout());
                        TableSessionQueueSnapshot? current = await CaptureUntilAsync(deadline).ConfigureAwait(false);
                        if (current == null)
                            return Quarantine(ShutdownResult.CloseTimeout());
                        hasInFlight = false;
                        bool unresolved = false;
                        foreach (PendingCommandSnapshot command in current.PendingCommands)
                        {
                            hasInFlight |= command.QueryInFlight;
                            unresolved |= command.NeedsReconciliation;
                        }
                        if (!hasInFlight && unresolved)
                        {
                            // Unknown is not proof of non-application. Preserve this
                            // authority and its durable request evidence for recovery.
                            return Quarantine(ShutdownResult.CloseFault());
                        }
                    }

                    // Capture once more under the same deadline before allowing the
                    // old writer to close, including if reconciliation settled fast.
                    if (hasUnqueried || unresolvedAfterQuery)
                    {
                        TableSessionQueueSnapshot? final = await CaptureUntilAsync(deadline).ConfigureAwait(false);
                        if (final == null)
                            return Quarantine(ShutdownResult.CloseTimeout());
                        foreach (PendingCommandSnapshot command in final.PendingCommands)
                        {
                            if (command.QueryInFlight) return Quarantine(ShutdownResult.CloseTimeout());
                            if (command.NeedsReconciliation) return Quarantine(ShutdownResult.CloseFault());
                        }
                    }
                }

                _runCts.Cancel();

                // Step 1: Pump barrier timeout & fault check
                if (_pumpTask != null)
                {
                    if (!_pumpTask.IsCompleted)
                    {
                        Task pumpBarrier = await Task.WhenAny(_pumpTask, Task.Delay(_config.pumpBarrierTimeoutMs)).ConfigureAwait(false);
                        if (pumpBarrier != _pumpTask)
                        {
                            lock (_stateGate)
                            {
                                _quarantined = true;
                                _terminal = ShutdownResult.PumpBarrierTimeout();
                                CleanupSubscriptions();
                                return _terminal;
                            }
                        }
                    }

                    if (_pumpTask.IsFaulted)
                    {
                        lock (_stateGate)
                        {
                            _quarantined = true;
                            _terminal = ShutdownResult.PumpFault();
                            CleanupSubscriptions();
                            return _terminal;
                        }
                    }
                }

                // Step 2: Independent close CTS
                using var closeCts = new CancellationTokenSource();
                Task closeTask;
                try
                {
                    if (_operationQueue != null)
                    {
                        closeTask = _operationQueue.CloseAsync(reason, closeCts.Token);
                    }
                    else if (_session != null)
                    {
                        closeTask = _session.CloseAsync(reason, closeCts.Token);
                    }
                    else
                    {
                        closeTask = Task.CompletedTask;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Session close threw synchronously: {ex.Message}");
                    lock (_stateGate)
                    {
                        _quarantined = true;
                        _terminal = ShutdownResult.CloseFault();
                        CleanupSubscriptions();
                        return _terminal;
                    }
                }

                Task closeWait = await Task.WhenAny(closeTask, Task.Delay(_config.closeTimeoutMs)).ConfigureAwait(false);
                if (closeWait != closeTask)
                {
                    // Timeout: must explicitly cancel close CTS
                    closeCts.Cancel();
                    // Bounded observation window
                    await Task.WhenAny(closeTask, Task.Delay(_config.cancelObservationMs)).ConfigureAwait(false);

                    lock (_stateGate)
                    {
                        _quarantined = true;
                        _terminal = ShutdownResult.CloseTimeout();
                        CleanupSubscriptions();
                        return _terminal;
                    }
                }

                // Verify closeTask did not fault or cancel
                try
                {
                    await closeTask.ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Session close faulted: {ex.Message}");
                    lock (_stateGate)
                    {
                        _quarantined = true;
                        _terminal = ShutdownResult.CloseFault();
                        CleanupSubscriptions();
                        return _terminal;
                    }
                }

                if (closeTask.IsCanceled || closeTask.IsFaulted)
                {
                    lock (_stateGate)
                    {
                        _quarantined = true;
                        _terminal = ShutdownResult.CloseFault();
                        CleanupSubscriptions();
                        return _terminal;
                    }
                }

                // Step 3: Dispose channel ONLY IF cleanly closed
                DisposeChannel();

                lock (_stateGate)
                {
                    _terminal = ShutdownResult.Completed();
                    CleanupSubscriptions();
                    return _terminal;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Shutdown unexpected exception: {ex.Message}");
                lock (_stateGate)
                {
                    _quarantined = true;
                    if (_terminal == null)
                    {
                        _terminal = ShutdownResult.CloseFault();
                    }
                    CleanupSubscriptions();
                    return _terminal;
                }
            }
        }

        private async Task<bool> WaitUntilAsync(Task task, DateTime deadline)
        {
            int remaining = (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalMilliseconds);
            if (remaining <= 0) return task.IsCompleted;
            return await Task.WhenAny(task, Task.Delay(remaining)).ConfigureAwait(false) == task;
        }

        private async Task<TableSessionQueueSnapshot?> CaptureUntilAsync(DateTime deadline)
        {
            Task<TableSessionQueueSnapshot?> capture = _captureProvider != null
                ? _captureProvider()
                : CaptureQueueAsync();
            int remaining = (int)Math.Ceiling((deadline - DateTime.UtcNow).TotalMilliseconds);
            if (remaining <= 0 || await Task.WhenAny(capture, Task.Delay(remaining)).ConfigureAwait(false) != capture)
                return null;
            return await capture.ConfigureAwait(false);
        }

        private async Task<TableSessionQueueSnapshot?> CaptureQueueAsync()
        {
            if (_operationQueue == null) return null;
            return await _operationQueue.CaptureAsync(CancellationToken.None).ConfigureAwait(false);
        }

        private ShutdownResult Quarantine(ShutdownResult result)
        {
            lock (_stateGate)
            {
                _quarantined = true;
                _terminal = result;
                CleanupSubscriptions();
            }
            return result;
        }

        private void CleanupSubscriptions()
        {
            if (_session != null)
            {
                _session.SnapshotChanged -= OnSessionSnapshotChanged;
                _session.ReceiptResolved -= OnSessionReceiptResolved;
            }
            _dispatcher.Overflowed -= OnDispatcherOverflowed;
            _currentGeneration++;
            _dispatcher.CurrentGeneration = _currentGeneration;
            lock (_stateGate)
            {
                _acceptedAuthority = null;
                _currentViewState = new SessionViewState(
                    _currentGeneration,
                    TableConnectionState.Closed,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    isFullBaseline: false,
                    cursor: null,
                    visibleEventBatch: TableVisibleEventBatch.Empty,
                    acceptanceSequence: Interlocked.Read(ref _acceptedSequence));
            }
        }

        private void DisposeChannel()
        {
            if (_channel is IDisposable disposable)
            {
                try
                {
                    disposable.Dispose();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Exception disposing channel: {ex.Message}");
                }
            }
        }
    }
}
