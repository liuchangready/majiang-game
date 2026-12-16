#nullable enable
using System;
using System.Collections.Generic;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Unity.Table;
using Mahjong.Unity.UI.Session;

namespace Mahjong.Unity.App
{
    /// <summary>
    /// Bound submission context captured immediately from the active presenter pending intent.
    /// Requires non-empty ScopeId, RequestId, RoundId, and DecisionId so unrelated or failed
    /// commands can never be falsely credited.
    /// </summary>
    public sealed class V3PendingActionAttempt
    {
        public V3PendingActionAttempt(
            CommandKind expectedCommandKind,
            PlayerActionKind actionKind,
            string expectedScopeId,
            string expectedRequestId,
            string expectedRoundId,
            string expectedDecisionId,
            int ownSeat,
            int baselineDiscardCount,
            uint? expectedTileId,
            bool? expectedTsumogiri)
        {
            ExpectedCommandKind = expectedCommandKind;
            ActionKind = actionKind;
            ExpectedScopeId = expectedScopeId;
            ExpectedRequestId = expectedRequestId;
            ExpectedRoundId = expectedRoundId;
            ExpectedDecisionId = expectedDecisionId;
            OwnSeat = ownSeat;
            BaselineDiscardCount = baselineDiscardCount;
            ExpectedTileId = expectedTileId;
            ExpectedTsumogiri = expectedTsumogiri;
        }

        public CommandKind ExpectedCommandKind { get; }
        public PlayerActionKind ActionKind { get; }
        public string ExpectedScopeId { get; }
        public string ExpectedRequestId { get; }
        public string ExpectedRoundId { get; }
        public string ExpectedDecisionId { get; }
        public int OwnSeat { get; }
        public int BaselineDiscardCount { get; }
        public uint? ExpectedTileId { get; }
        public bool? ExpectedTsumogiri { get; }
    }

    public sealed class V3ReconciledActionEvidence
    {
        public V3ReconciledActionEvidence(
            V3PendingActionAttempt attempt,
            TableReceiptResolvedEventArgs receipt,
            ulong commandVersion,
            ulong eventSeq,
            string publicProof)
        {
            Attempt = attempt;
            Receipt = receipt;
            CommandVersion = commandVersion;
            EventSeq = eventSeq;
            PublicProof = publicProof;
        }

        public V3PendingActionAttempt Attempt { get; }
        public TableReceiptResolvedEventArgs Receipt { get; }
        public ulong CommandVersion { get; }
        public ulong EventSeq { get; }
        public string PublicProof { get; }
    }

    /// <summary>
    /// Shared receipt and authoritative public-event/projection reconciler for G2 Local Lite
    /// V3 round verification (used by both GameBootstrapper smoke and PlayMode tests).
    /// </summary>
    public sealed class V3RoundActionReconciler
    {
        private readonly List<TableReceiptResolvedEventArgs> _receipts = new List<TableReceiptResolvedEventArgs>();
        private readonly List<(SessionViewState Session, PlayerTableViewState? Projected)> _publications =
            new List<(SessionViewState, PlayerTableViewState?)>();

        public void Clear()
        {
            _receipts.Clear();
            _publications.Clear();
        }

        public void RecordReceipt(TableReceiptResolvedEventArgs? receipt)
        {
            if (receipt == null) return;
            _receipts.Add(receipt);
            if (_receipts.Count > 128)
            {
                _receipts.RemoveAt(0);
            }
        }

        public void RecordPublication(SessionViewState? sessionState, PlayerTableViewState? projectedView)
        {
            if (sessionState == null) return;
            _publications.Add((sessionState, projectedView));
            if (_publications.Count > 96)
            {
                _publications.RemoveAt(0);
            }
        }

        public bool TryBeginAttempt(
            TablePresenter presenter,
            PlayerTableViewState? preActionView,
            PlayerActionKind actionKind,
            uint? expectedTileId,
            bool? expectedTsumogiri,
            out V3PendingActionAttempt? attempt,
            out string failure)
        {
            attempt = null;
            failure = string.Empty;

            TablePendingIntent? pending = presenter?.InteractionState.Pending;
            if (pending == null)
            {
                failure = $"PENDING_INTENT_MISSING:action={actionKind}:tile={expectedTileId?.ToString() ?? "-"}";
                return false;
            }

            if (preActionView == null || preActionView.Own?.Decision == null)
            {
                failure = $"PRE_ACTION_DECISION_MISSING:action={actionKind}";
                return false;
            }

            string scopeId = pending.Intent.Command.ScopeId?.Value ?? string.Empty;
            string requestId = pending.Intent.Command.RequestId.Value ?? string.Empty;
            string roundId = preActionView.Identity.RoundId ?? string.Empty;
            string decisionId = preActionView.Own.Decision.DecisionId ?? string.Empty;
            if (string.IsNullOrEmpty(scopeId) ||
                string.IsNullOrEmpty(requestId) ||
                string.IsNullOrEmpty(roundId) ||
                string.IsNullOrEmpty(decisionId))
            {
                failure = $"INVALID_ACTION_BINDING:scope={scopeId}:req={requestId}:round={roundId}:dec={decisionId}";
                return false;
            }

            if (!string.Equals(scopeId, preActionView.Identity.ScopeId, StringComparison.Ordinal))
            {
                failure = $"SCOPE_BINDING_MISMATCH:cmdScope={scopeId}:viewScope={preActionView.Identity.ScopeId}";
                return false;
            }

            if (pending.Intent.Kind != CommandKind.SubmitAction)
            {
                failure = $"UNEXPECTED_COMMAND_KIND:{pending.Intent.Kind}";
                return false;
            }

            if (actionKind == PlayerActionKind.DiscardTile || actionKind == PlayerActionKind.DeclareRiichi)
            {
                    if (!expectedTileId.HasValue || !expectedTsumogiri.HasValue)
                    {
                        failure = "DISCARD_EXPECTATION_MISSING";
                        return false;
                    }

                    bool actuallyDrawn = preActionView.Own.DrawnTileId.HasValue &&
                                         preActionView.Own.DrawnTileId.Value == expectedTileId.Value;
                    if (expectedTsumogiri.Value != actuallyDrawn)
                    {
                        failure = $"TSUMOGIRI_EXPECTATION_MISMATCH:expected={expectedTsumogiri.Value}:drawnTile={preActionView.Own.DrawnTileId}:tile={expectedTileId.Value}";
                        return false;
                    }

                // Verify the actual outbound canonical command payload encodes the exact expected tile entity.
                try
                {
                    CanonicalPayloadDocument parsed = CanonicalPayloadParser.Parse(pending.Intent.Command.Payload);
                    IReadOnlyList<uint> cmdTiles = parsed.RequireRepeatedUInt32(CommandPayloadFields.TileIds, "tileIds");
                    if (cmdTiles.Count == 0 || cmdTiles[0] != expectedTileId.Value)
                    {
                        failure = $"COMMAND_PAYLOAD_TILE_MISMATCH:expected={expectedTileId.Value}:actual={(cmdTiles.Count > 0 ? cmdTiles[0].ToString() : "empty")}";
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    failure = $"COMMAND_PAYLOAD_PARSE_FAILED:{ex.GetType().Name}:{ex.Message}";
                    return false;
                }
            }

            int ownSeat = PlayerTableV3Mapper.ResolveOwnSeat(preActionView);
            int baselineDiscardCount = preActionView.Seat(ownSeat)?.Discards.Count ?? 0;
            attempt = new V3PendingActionAttempt(
                CommandKind.SubmitAction,
                actionKind,
                scopeId,
                requestId,
                roundId,
                decisionId,
                ownSeat,
                baselineDiscardCount,
                expectedTileId,
                expectedTsumogiri);
            return true;
        }

        public bool TryReconcile(
            V3PendingActionAttempt attempt,
            PlayerTableViewState? latestProjectedView,
            out V3ReconciledActionEvidence? evidence,
            out string? terminalFailure)
        {
            evidence = null;
            terminalFailure = null;
            if (attempt == null)
            {
                terminalFailure = "NULL_ACTION_ATTEMPT";
                return false;
            }

            if (string.IsNullOrEmpty(attempt.ExpectedScopeId) ||
                string.IsNullOrEmpty(attempt.ExpectedRequestId) ||
                string.IsNullOrEmpty(attempt.ExpectedRoundId))
            {
                terminalFailure = "EMPTY_ATTEMPT_IDENTITY";
                return false;
            }

            // Fail fast if human lost control (timeout automation) before reconciliation completed.
            if (latestProjectedView != null && latestProjectedView.Own?.Control?.ControlledByComputer == true)
            {
                terminalFailure = $"CONTROL_HANDED_TO_COMPUTER:dec={attempt.ExpectedDecisionId}:req={attempt.ExpectedRequestId}";
                return false;
            }

            // 1. Exact ScopeId + RequestId + CommandKind receipt match. Never accept mismatched receipts.
            TableReceiptResolvedEventArgs? matchedReceipt = null;
            for (int i = 0; i < _receipts.Count; i++)
            {
                TableReceiptResolvedEventArgs candidate = _receipts[i];
                if (candidate.Command == null) continue;
                if (string.IsNullOrEmpty(candidate.Command.ScopeId) || string.IsNullOrEmpty(candidate.Command.RequestId)) continue;
                if (!string.Equals(candidate.Command.ScopeId, attempt.ExpectedScopeId, StringComparison.Ordinal)) continue;
                if (!string.Equals(candidate.Command.RequestId, attempt.ExpectedRequestId, StringComparison.Ordinal)) continue;
                if (candidate.Command.Kind != attempt.ExpectedCommandKind) continue;
                matchedReceipt = candidate;
                break;
            }

            if (matchedReceipt == null)
            {
                return false;
            }

            if (matchedReceipt.Resolution.ReceiptStatus != ReceiptStatus.Applied)
            {
                terminalFailure = $"RECEIPT_REJECTED:status={matchedReceipt.Resolution.ReceiptStatus}:reason={matchedReceipt.Resolution.ReasonCode}:req={attempt.ExpectedRequestId}:scope={attempt.ExpectedScopeId}";
                return false;
            }

            ulong receiptCmdVer = matchedReceipt.Resolution.CommandVersion?.Value ?? 0UL;
            ulong receiptEventSeq = matchedReceipt.Resolution.EventSeq?.Value ?? 0UL;

            // 2. Action-specific same-round public event + projection verification.
            if (attempt.ActionKind == PlayerActionKind.Pass)
            {
                if (TryFindSameRoundProgression(attempt, latestProjectedView, out PlayerTableViewState? progressed))
                {
                    evidence = new V3ReconciledActionEvidence(
                        attempt,
                        matchedReceipt,
                        receiptCmdVer,
                        receiptEventSeq,
                        $"pass-progressed:phase={progressed!.Board.Phase}");
                    return true;
                }
                return false;
            }

            if (!matchedReceipt.Resolution.CommandVersion.HasValue || !matchedReceipt.Resolution.EventSeq.HasValue)
            {
                terminalFailure = $"APPLIED_RECEIPT_MISSING_VERSION_OR_EVENTSEQ:req={attempt.ExpectedRequestId}";
                return false;
            }

            if (attempt.ActionKind == PlayerActionKind.DiscardTile || attempt.ActionKind == PlayerActionKind.DeclareRiichi)
            {
                uint targetTile = attempt.ExpectedTileId!.Value;
                bool targetTsumogiri = attempt.ExpectedTsumogiri!.Value;

                TableVisibleEvent? matchedDiscardEvent = null;
                TableVisibleEvent? claimEventForTile = null;

                for (int i = 0; i < _publications.Count; i++)
                {
                    SessionViewState pub = _publications[i].Session;
                    TableVisibleEventBatch batch = pub.VisibleEventBatch;
                    if (batch.Kind != TableVisibleEventBatchKind.Incremental) continue;
                    if (!string.Equals(batch.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal)) continue;
                    if (!string.Equals(batch.ScopeId, attempt.ExpectedScopeId, StringComparison.Ordinal)) continue;

                    for (int eIdx = 0; eIdx < batch.Events.Count; eIdx++)
                    {
                        TableVisibleEvent ev = batch.Events[eIdx];
                        if (ev.Type == ProtocolEventType.TileDiscarded &&
                            ev.Seat == attempt.OwnSeat &&
                            ev.CommandVersion == receiptCmdVer &&
                            ev.EventSeq <= receiptEventSeq)
                        {
                            // Note: LocalSnapshotFacts populates true Tsumogiri on DiscardView (checked below),
                            // while TableProjectionEventFacts leaves ev.Payload.Tsumogiri at false; verify exact Seat+TileId here.
                            if (!EventHasTileId(ev, targetTile))
                            {
                                terminalFailure = $"DISCARD_EVENT_MISMATCH:expectedTile={targetTile}:actualTile={ev.TileId}:req={attempt.ExpectedRequestId}";
                                return false;
                            }
                            matchedDiscardEvent = ev;
                        }
                        else if (matchedDiscardEvent != null && ev.EventSeq >= matchedDiscardEvent.EventSeq)
                        {
                            if ((ev.Type == ProtocolEventType.ChiDeclared ||
                                 ev.Type == ProtocolEventType.PonDeclared ||
                                 ev.Type == ProtocolEventType.KanDeclared) &&
                                ev.Payload.Meld != null &&
                                ev.Payload.Meld.FromSeat == attempt.OwnSeat &&
                                ev.Payload.Meld.CalledTileId == targetTile)
                            {
                                claimEventForTile = ev;
                            }
                            else if (ev.Type == ProtocolEventType.RonWin &&
                                     ev.Payload.LoserSeat == attempt.OwnSeat &&
                                     (ev.Payload.DiscardTileId == targetTile || EventHasTileId(ev, targetTile)))
                            {
                                claimEventForTile = ev;
                            }
                        }
                    }
                }

                if (matchedDiscardEvent == null)
                {
                    return false;
                }

                // Confirm river tile entity + tsumogiri flag OR confirmed claim event explaining river removal.
                for (int i = _publications.Count - 1; i >= 0; i--)
                {
                    PlayerTableViewState? proj = _publications[i].Projected;
                    if (proj == null ||
                        !string.Equals(proj.Identity.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal) ||
                        !string.Equals(proj.Identity.ScopeId, attempt.ExpectedScopeId, StringComparison.Ordinal) ||
                        proj.Identity.EventSeq < matchedDiscardEvent.EventSeq)
                    {
                        continue;
                    }

                    PlayerSeatState? seatPub = proj.Seat(attempt.OwnSeat);
                    if (seatPub != null)
                    {
                        for (int d = attempt.BaselineDiscardCount; d < seatPub.Discards.Count; d++)
                        {
                            PlayerDiscardState ds = seatPub.Discards[d];
                            if (ds.TileId == targetTile)
                            {
                                if (ds.Tsumogiri != targetTsumogiri)
                                {
                                    terminalFailure = $"RIVER_TSUMOGIRI_MISMATCH:tile={targetTile}:expected={targetTsumogiri}:actual={ds.Tsumogiri}";
                                    return false;
                                }
                                evidence = new V3ReconciledActionEvidence(
                                    attempt,
                                    matchedReceipt,
                                    receiptCmdVer,
                                    matchedDiscardEvent.EventSeq,
                                    $"riverIdx={d}:tile={targetTile}:tsumogiri={ds.Tsumogiri}");
                                return true;
                            }
                        }
                    }
                }

                if (latestProjectedView != null &&
                    string.Equals(latestProjectedView.Identity.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal) &&
                    latestProjectedView.Identity.EventSeq >= matchedDiscardEvent.EventSeq)
                {
                    PlayerSeatState? seatPub = latestProjectedView.Seat(attempt.OwnSeat);
                    if (seatPub != null)
                    {
                        for (int d = attempt.BaselineDiscardCount; d < seatPub.Discards.Count; d++)
                        {
                            PlayerDiscardState ds = seatPub.Discards[d];
                            if (ds.TileId == targetTile)
                            {
                                if (ds.Tsumogiri != targetTsumogiri)
                                {
                                    terminalFailure = $"RIVER_TSUMOGIRI_MISMATCH:tile={targetTile}:expected={targetTsumogiri}:actual={ds.Tsumogiri}";
                                    return false;
                                }
                                evidence = new V3ReconciledActionEvidence(
                                    attempt,
                                    matchedReceipt,
                                    receiptCmdVer,
                                    matchedDiscardEvent.EventSeq,
                                    $"riverIdx={d}:tile={targetTile}:tsumogiri={ds.Tsumogiri}");
                                return true;
                            }
                        }
                    }
                }

                if (claimEventForTile != null)
                {
                    evidence = new V3ReconciledActionEvidence(
                        attempt,
                        matchedReceipt,
                        receiptCmdVer,
                        matchedDiscardEvent.EventSeq,
                        $"claimed:{claimEventForTile.Type}:bySeat={claimEventForTile.Seat}:calledTile={targetTile}");
                    return true;
                }

                return false;
            }

            // DrawTile / DeclareTsumo / DeclareRon
            for (int i = 0; i < _publications.Count; i++)
            {
                SessionViewState pub = _publications[i].Session;
                TableVisibleEventBatch batch = pub.VisibleEventBatch;
                if (batch.Kind != TableVisibleEventBatchKind.Incremental) continue;
                if (!string.Equals(batch.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal)) continue;
                if (!string.Equals(batch.ScopeId, attempt.ExpectedScopeId, StringComparison.Ordinal)) continue;

                for (int eIdx = 0; eIdx < batch.Events.Count; eIdx++)
                {
                    TableVisibleEvent ev = batch.Events[eIdx];
                    if (ev.CommandVersion != receiptCmdVer || ev.EventSeq > receiptEventSeq) continue;
                    if (IsRequiredNonDiscardEvent(attempt.ActionKind, attempt.OwnSeat, ev))
                    {
                        evidence = new V3ReconciledActionEvidence(
                            attempt,
                            matchedReceipt,
                            receiptCmdVer,
                            ev.EventSeq,
                            $"event={ev.Type}");
                        return true;
                    }
                }
            }

            return false;
        }

        private bool TryFindSameRoundProgression(
            V3PendingActionAttempt attempt,
            PlayerTableViewState? latestProjectedView,
            out PlayerTableViewState? progressed)
        {
            for (int i = _publications.Count - 1; i >= 0; i--)
            {
                PlayerTableViewState? p = _publications[i].Projected;
                if (p == null) continue;
                if (!string.Equals(p.Identity.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal)) continue;
                if (p.Board.Phase == PlayerGamePhase.RoundEnd ||
                    p.Board.Phase == PlayerGamePhase.MatchEnd ||
                    !string.Equals(p.Own?.Decision?.DecisionId, attempt.ExpectedDecisionId, StringComparison.Ordinal))
                {
                    progressed = p;
                    return true;
                }
            }

            if (latestProjectedView != null &&
                string.Equals(latestProjectedView.Identity.RoundId, attempt.ExpectedRoundId, StringComparison.Ordinal) &&
                (latestProjectedView.Board.Phase == PlayerGamePhase.RoundEnd ||
                 latestProjectedView.Board.Phase == PlayerGamePhase.MatchEnd ||
                 !string.Equals(latestProjectedView.Own?.Decision?.DecisionId, attempt.ExpectedDecisionId, StringComparison.Ordinal)))
            {
                progressed = latestProjectedView;
                return true;
            }

            progressed = null;
            return false;
        }

        private static bool IsRequiredNonDiscardEvent(PlayerActionKind action, int seat, TableVisibleEvent ev)
        {
            switch (action)
            {
                case PlayerActionKind.DrawTile:
                    return ev.Type == ProtocolEventType.TileDrawn && ev.Seat == seat;
                case PlayerActionKind.DeclareTsumo:
                    return ev.Type == ProtocolEventType.TsumoWin && ev.Seat == seat;
                case PlayerActionKind.DeclareRon:
                    return ev.Type == ProtocolEventType.RonWin && ev.Seat == seat;
                default:
                    return false;
            }
        }

        private static bool EventHasTileId(TableVisibleEvent ev, uint tileId)
        {
            if (ev.TileId.HasValue && ev.TileId.Value == tileId) return true;
            if (ev.TileIds != null)
            {
                for (int i = 0; i < ev.TileIds.Count; i++)
                {
                    if (ev.TileIds[i] == tileId) return true;
                }
            }
            return ev.Payload.DiscardTileId.HasValue && ev.Payload.DiscardTileId.Value == tileId;
        }
    }
}
