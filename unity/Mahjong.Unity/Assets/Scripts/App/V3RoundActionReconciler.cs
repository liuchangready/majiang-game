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

    public enum V3PostClickStatus
    {
        SubmittedPending = 0,
        SubmittedAlreadyResolved = 1,
        RevokedWithoutSubmission = 2,
        Failed = 3
    }

    public sealed class V3PreClickMarker
    {
        public V3PreClickMarker(int receiptCount, int publicationCount, int submissionCount, string? prePendingRequestId)
        {
            ReceiptCount = receiptCount;
            PublicationCount = publicationCount;
            SubmissionCount = submissionCount;
            PrePendingRequestId = prePendingRequestId;
        }

        public int ReceiptCount { get; }
        public int PublicationCount { get; }
        public int SubmissionCount { get; }
        public string? PrePendingRequestId { get; }
    }

    public sealed class V3RevokedDecisionEvidence
    {
        public V3RevokedDecisionEvidence(
            string decisionId,
            string? optionId,
            ulong controlEpoch,
            PlayerGamePhase latestPhase,
            ulong latestStateVersion,
            ulong latestEventSeq,
            string reason)
        {
            DecisionId = decisionId;
            OptionId = optionId ?? string.Empty;
            ControlEpoch = controlEpoch;
            LatestPhase = latestPhase;
            LatestStateVersion = latestStateVersion;
            LatestEventSeq = latestEventSeq;
            Reason = reason;
        }

        public string DecisionId { get; }
        public string OptionId { get; }
        public ulong ControlEpoch { get; }
        public PlayerGamePhase LatestPhase { get; }
        public ulong LatestStateVersion { get; }
        public ulong LatestEventSeq { get; }
        public string Reason { get; }

        public override string ToString()
        {
            return $"dec={DecisionId}:opt={OptionId}:epoch={ControlEpoch}:phase={LatestPhase}:ver={LatestStateVersion}:seq={LatestEventSeq}:why={Reason}";
        }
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
        private readonly List<TableCommandIntent> _submissions = new List<TableCommandIntent>();

        public void Clear()
        {
            _receipts.Clear();
            _publications.Clear();
            _submissions.Clear();
        }

        public void RecordSubmission(TableCommandIntent? intent)
        {
            if (intent == null) return;
            _submissions.Add(intent);
            if (_submissions.Count > 128)
            {
                _submissions.RemoveAt(0);
            }
        }

        public V3PreClickMarker CapturePreClickMarker(TablePresenter? presenter)
        {
            return new V3PreClickMarker(
                _receipts.Count,
                _publications.Count,
                _submissions.Count,
                presenter?.InteractionState.Pending?.Intent.Command.RequestId.Value);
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
            return TryBuildAttemptFromIntent(
                presenter?.InteractionState.Pending?.Intent,
                preActionView,
                actionKind,
                null,
                null,
                expectedTileId,
                expectedTsumogiri,
                out attempt,
                out failure);
        }

        public bool IsAuthoritativelyRevokedWithoutSubmission(
            TablePresenter presenter,
            PlayerTableViewState? preActionView,
            string? expectedOptionId,
            V3PreClickMarker marker,
            out V3RevokedDecisionEvidence? revokedEvidence)
        {
            revokedEvidence = null;
            if (presenter == null || marker == null || preActionView?.Own?.Decision == null)
            {
                return false;
            }

            if (presenter.InteractionState.Pending != null)
            {
                return false;
            }

            string preScopeId = preActionView.Identity.ScopeId ?? string.Empty;
            string preRoundId = preActionView.Identity.RoundId ?? string.Empty;
            string preDecisionId = preActionView.Own.Decision.DecisionId ?? string.Empty;
            ulong preEpoch = preActionView.Own.Decision.ControlEpoch;

            // Prove zero SubmitAction submission or receipt occurred since marker for this decision/scope.
            for (int i = Math.Max(0, marker.SubmissionCount); i < _submissions.Count; i++)
            {
                TableCommandIntent sub = _submissions[i];
                if (sub.Kind == CommandKind.SubmitAction &&
                    string.Equals(sub.Command.ScopeId?.Value, preScopeId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            for (int i = Math.Max(0, marker.ReceiptCount); i < _receipts.Count; i++)
            {
                TableReceiptResolvedEventArgs rec = _receipts[i];
                if (rec.Command != null &&
                    rec.Command.Kind == CommandKind.SubmitAction &&
                    string.Equals(rec.Command.ScopeId, preScopeId, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            PlayerTableViewState? latest = presenter.LatestView;
            if (latest == null)
            {
                return false;
            }

            bool roundEnded = latest.Board.Phase == PlayerGamePhase.RoundEnd ||
                              latest.Board.Phase == PlayerGamePhase.MatchEnd;
            if (latest.Own?.Control?.ControlledByComputer == true && !roundEnded)
            {
                return false;
            }

            string? revokeReason = null;
            if (roundEnded)
            {
                revokeReason = $"terminal_phase_{latest.Board.Phase}";
            }
            else if (!string.Equals(latest.Identity.RoundId, preRoundId, StringComparison.Ordinal))
            {
                revokeReason = $"round_changed_{latest.Identity.RoundId}";
            }
            else if (latest.Own?.Decision == null)
            {
                revokeReason = "decision_cleared";
            }
            else if (!string.Equals(latest.Own.Decision.DecisionId, preDecisionId, StringComparison.Ordinal))
            {
                revokeReason = $"decision_superseded_{latest.Own.Decision.DecisionId}";
            }
            else if (latest.Own.Decision.ControlEpoch != preEpoch)
            {
                revokeReason = $"epoch_advanced_{latest.Own.Decision.ControlEpoch}";
            }

            if (revokeReason == null)
            {
                return false;
            }

            revokedEvidence = new V3RevokedDecisionEvidence(
                preDecisionId,
                expectedOptionId,
                preEpoch,
                latest.Board.Phase,
                latest.Identity.StateVersion,
                latest.Identity.EventSeq,
                revokeReason);
            return true;
        }

        public V3PostClickStatus TryBeginOrDetectRevocation(
            TablePresenter presenter,
            PlayerTableViewState? preActionView,
            PlayerActionKind actionKind,
            string? expectedOptionId,
            ulong expectedEpoch,
            uint? expectedTileId,
            bool? expectedTsumogiri,
            V3PreClickMarker marker,
            out V3PendingActionAttempt? attempt,
            out V3RevokedDecisionEvidence? revokedEvidence,
            out string failure)
        {
            attempt = null;
            revokedEvidence = null;
            failure = string.Empty;

            if (presenter == null || marker == null)
            {
                failure = "RECONCILER_NULL_PRESENTER_OR_MARKER";
                return V3PostClickStatus.Failed;
            }

            TablePendingIntent? pending = presenter.InteractionState.Pending;
            if (pending != null)
            {
                if (TryBuildAttemptFromIntent(
                        pending.Intent,
                        preActionView,
                        actionKind,
                        expectedOptionId,
                        expectedEpoch,
                        expectedTileId,
                        expectedTsumogiri,
                        out attempt,
                        out failure))
                {
                    return V3PostClickStatus.SubmittedPending;
                }
                return V3PostClickStatus.Failed;
            }

            if (preActionView == null || preActionView.Own?.Decision == null)
            {
                failure = $"PRE_ACTION_DECISION_MISSING:action={actionKind}";
                return V3PostClickStatus.Failed;
            }

            string preScopeId = preActionView.Identity.ScopeId ?? string.Empty;
            string preDecisionId = preActionView.Own.Decision.DecisionId ?? string.Empty;

            // Check if a submission occurred synchronously and already resolved before Pending was observed.
            TableCommandIntent? newSubmission = null;
            for (int i = _submissions.Count - 1; i >= Math.Max(0, marker.SubmissionCount); i--)
            {
                TableCommandIntent cand = _submissions[i];
                if (cand.Kind == CommandKind.SubmitAction &&
                    string.Equals(cand.Command.ScopeId?.Value, preScopeId, StringComparison.Ordinal))
                {
                    newSubmission = cand;
                    break;
                }
            }

            if (newSubmission != null)
            {
                if (TryBuildAttemptFromIntent(
                        newSubmission,
                        preActionView,
                        actionKind,
                        expectedOptionId,
                        expectedEpoch,
                        expectedTileId,
                        expectedTsumogiri,
                        out attempt,
                        out failure))
                {
                    return V3PostClickStatus.SubmittedAlreadyResolved;
                }
                return V3PostClickStatus.Failed;
            }

            // Fail if any receipt arrived in scope without matching submission (e.g. rejected/unexpected command).
            for (int i = Math.Max(0, marker.ReceiptCount); i < _receipts.Count; i++)
            {
                TableReceiptResolvedEventArgs rec = _receipts[i];
                if (rec.Command != null &&
                    rec.Command.Kind == CommandKind.SubmitAction &&
                    string.Equals(rec.Command.ScopeId, preScopeId, StringComparison.Ordinal))
                {
                    failure = $"UNTRACKED_SUBMIT_RECEIPT:status={rec.Resolution.ReceiptStatus}:reason={rec.Resolution.ReasonCode}:req={rec.Command.RequestId}";
                    return V3PostClickStatus.Failed;
                }
            }

            // Prove decision was authoritatively revoked without any command submission.
            if (IsAuthoritativelyRevokedWithoutSubmission(presenter, preActionView, expectedOptionId, marker, out revokedEvidence))
            {
                return V3PostClickStatus.RevokedWithoutSubmission;
            }

            PlayerTableViewState? latest = presenter.LatestView;
            failure = $"PENDING_INTENT_MISSING:action={actionKind}:tile={expectedTileId?.ToString() ?? "-"}:dec={preDecisionId}:latestPhase={latest?.Board.Phase}:latestDec={latest?.Own?.Decision?.DecisionId ?? "-"}";
            return V3PostClickStatus.Failed;
        }

        private bool TryBuildAttemptFromIntent(
            TableCommandIntent? intent,
            PlayerTableViewState? preActionView,
            PlayerActionKind actionKind,
            string? expectedOptionId,
            ulong? expectedEpoch,
            uint? expectedTileId,
            bool? expectedTsumogiri,
            out V3PendingActionAttempt? attempt,
            out string failure)
        {
            attempt = null;
            failure = string.Empty;

            if (intent == null)
            {
                failure = $"PENDING_INTENT_MISSING:action={actionKind}:tile={expectedTileId?.ToString() ?? "-"}";
                return false;
            }

            if (preActionView == null || preActionView.Own?.Decision == null)
            {
                failure = $"PRE_ACTION_DECISION_MISSING:action={actionKind}";
                return false;
            }

            string scopeId = intent.Command.ScopeId?.Value ?? string.Empty;
            string requestId = intent.Command.RequestId.Value ?? string.Empty;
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

            if (intent.Kind != CommandKind.SubmitAction)
            {
                failure = $"UNEXPECTED_COMMAND_KIND:{intent.Kind}";
                return false;
            }

            try
            {
                CanonicalPayloadDocument parsed = CanonicalPayloadParser.Parse(intent.Command.Payload);
                string cmdRoundId = ReadCanonicalString(parsed, CommandPayloadFields.RoundIdField, "roundId");
                string cmdDecisionId = ReadCanonicalString(parsed, CommandPayloadFields.DecisionIdField, "decisionId");
                ulong cmdEpoch = parsed.RequireUInt64(CommandPayloadFields.ControlEpochField, "controlEpoch");
                uint cmdActionType = parsed.RequireUInt32(CommandPayloadFields.ActionType, "actionType");

                if (!string.Equals(cmdRoundId, roundId, StringComparison.Ordinal))
                {
                    failure = $"COMMAND_ROUND_MISMATCH:expected={roundId}:actual={cmdRoundId}";
                    return false;
                }

                if (!string.Equals(cmdDecisionId, decisionId, StringComparison.Ordinal))
                {
                    failure = $"COMMAND_DECISION_MISMATCH:expected={decisionId}:actual={cmdDecisionId}";
                    return false;
                }

                if (expectedEpoch.HasValue && cmdEpoch != expectedEpoch.Value)
                {
                    failure = $"COMMAND_EPOCH_MISMATCH:expected={expectedEpoch.Value}:actual={cmdEpoch}";
                    return false;
                }

                if (!MatchesProtocolActionType(actionKind, cmdActionType))
                {
                    failure = $"COMMAND_ACTION_MISMATCH:expected={actionKind}:actualRaw={cmdActionType}";
                    return false;
                }

                if (!string.IsNullOrEmpty(expectedOptionId))
                {
                    string cmdOptionId = parsed.HasField(CommandPayloadFields.OptionId)
                        ? ReadCanonicalString(parsed, CommandPayloadFields.OptionId, "optionId")
                        : string.Empty;
                    if (!string.Equals(cmdOptionId, expectedOptionId, StringComparison.Ordinal))
                    {
                        failure = $"COMMAND_OPTION_MISMATCH:expected={expectedOptionId}:actual={cmdOptionId}";
                        return false;
                    }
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

                    IReadOnlyList<uint> cmdTiles = parsed.RequireRepeatedUInt32(CommandPayloadFields.TileIds, "tileIds");
                    if (cmdTiles.Count == 0 || cmdTiles[0] != expectedTileId.Value)
                    {
                        failure = $"COMMAND_PAYLOAD_TILE_MISMATCH:expected={expectedTileId.Value}:actual={(cmdTiles.Count > 0 ? cmdTiles[0].ToString() : "empty")}";
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                failure = $"COMMAND_PAYLOAD_PARSE_FAILED:{ex.GetType().Name}:{ex.Message}";
                return false;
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

        private static string ReadCanonicalString(CanonicalPayloadDocument document, ushort fieldNumber, string fieldName)
        {
            byte[] encoded = System.Text.Encoding.UTF8.GetBytes(document.RequireString(fieldNumber, fieldName));
            if (encoded.Length < 4 || BitConverter.ToUInt32(encoded, 0) != encoded.Length - 4)
            {
                throw new System.IO.InvalidDataException("Canonical string field " + fieldName + " has an invalid inner length.");
            }
            return new System.Text.UTF8Encoding(false, true).GetString(encoded, 4, encoded.Length - 4);
        }

        private static bool MatchesProtocolActionType(PlayerActionKind actionKind, uint rawActionType)
        {
            return actionKind switch
            {
                PlayerActionKind.DrawTile => rawActionType == (uint)ProtocolActionType.DrawTile,
                PlayerActionKind.DiscardTile => rawActionType == (uint)ProtocolActionType.DiscardTile,
                PlayerActionKind.DeclareChi => rawActionType == (uint)ProtocolActionType.DeclareChi,
                PlayerActionKind.DeclarePon => rawActionType == (uint)ProtocolActionType.DeclarePon,
                PlayerActionKind.DeclareKan => rawActionType == (uint)ProtocolActionType.DeclareKan,
                PlayerActionKind.DeclareRiichi => rawActionType == (uint)ProtocolActionType.DeclareRiichi,
                PlayerActionKind.DeclareTsumo => rawActionType == (uint)ProtocolActionType.DeclareTsumo,
                PlayerActionKind.DeclareRon => rawActionType == (uint)ProtocolActionType.DeclareRon,
                PlayerActionKind.Pass => rawActionType == (uint)ProtocolActionType.Pass,
                PlayerActionKind.DeclareAbortiveDraw => rawActionType == (uint)ProtocolActionType.DeclareAbortiveDraw,
                PlayerActionKind.DeclareAgariYame => rawActionType == (uint)ProtocolActionType.DeclareAgariYame,
                _ => false
            };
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
