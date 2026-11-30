using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.TableRuntime;
using Xunit;

namespace Mahjong.LocalHost.Tests
{
    /// <summary>
    /// M2-02 D-2-01 regressions through real <see cref="LocalTableRuntime.OpenAsync"/>:
    /// verifies SaveCheckpointAsync + Dispose + cold reopen preserves DealExtra tsumogiri,
    /// opening tedashi, and StartStacking DealExtra across ordinary and cheat AI captures and
    /// all 7 encoded input tensors, while preserving AuthorityHash and ledger state.
    /// </summary>
    public sealed class M202LocalColdRecoveryTests
    {
        private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

        [Theory]
        [InlineData(false, true)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public async Task LocalTableRuntime_ColdReopen_PreservesOpeningTsumogiriAndTedashiTensors(
            bool useStartStacking,
            bool discardOpeningExtra)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string tempDir = Path.Combine(
                Path.GetTempPath(),
                "mahjong-m202-cold-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string roomId = "m202-local-cold";
                var options = new LocalTableHostOptions
                {
                    RoomId = roomId,
                    SaveDirectory = tempDir,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>())
                };
                typeof(LocalTableHostOptions).GetProperty("AutoPlay", PrivateInstance)!.SetValue(options, false);

                if (useStartStacking)
                {
                    const string roundId = "m202-local-stacking";
                    var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
                    var wall = TilePositionMap.CreateWall(RecordedRandomDraw.Create(
                        "m202-local-stacking-seed",
                        Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray()));
                    options.InitialRound = RoundStateMachine.CreateUnstarted(spec, wall);
                }

                TileId openingExtra;
                TileId discardedTile;
                bool liveCheatTsumogiri;
                bool liveOrdTsumogiri;
                string[] liveCheatDigests;
                string[] liveOrdDigests;
                string liveAuthorityHash;
                int[] liveCheatBalances;

                await using (LocalTableRuntime live = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(live);
                    object store = typeof(LocalTableRuntime).GetProperty("StoreForTest", PrivateInstance)!.GetValue(live)!;
                    ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var scope = (TableScopeRecord)store.GetType()
                        .GetMethod("IssueScope", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                        .Invoke(store, new object[] { "local-m202-user", TableScopeRole.Player, roomId, now, now + 600_000UL, "m202-scope" })!;

                    long cmdVer = 0;
                    if (useStartStacking)
                    {
                        RoundStateMachine unstarted = actor.GetRoundStateForHost();
                        const string stackReq = "m202-start-stacking";
                        var stackEnv = new TableCommandEnvelope(
                            RoundCommand.StartStacking(unstarted.RoundId),
                            new RequestId(stackReq),
                            new StateVersion((ulong)cmdVer++),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            0L,
                            scope.ScopeId,
                            "START_STACKING",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(stackReq)));
                        TableOperationResult stackRes = await actor.SubmitAsync(stackEnv, ct);
                        Assert.True(stackRes.Status == TableOperationStatus.Accepted, stackRes.ReasonCode + " " + stackRes.Detail);
                    }

                    RoundStateMachine round = actor.GetRoundStateForHost();
                    Assert.NotNull(round.Tiles.DrawnTile);
                    Assert.Equal(DrawSource.DealExtra, round.Tiles.DrawnTile!.Value.Source);
                    openingExtra = round.Tiles.DrawnTile.Value.Tile;
                    discardedTile = discardOpeningExtra
                        ? openingExtra
                        : round.Tiles.TilesInZone(TileZone.Hand, 0).First(t => t != openingExtra);

                    const string req = "m202-opening-discard";
                    var discardEnv = new TableCommandEnvelope(
                        RoundCommand.Discard(round.RoundId, 0, discardedTile),
                        new RequestId(req),
                        new StateVersion((ulong)cmdVer),
                        new OwnerEpoch(1),
                        new ControlEpoch(0),
                        null,
                        0L,
                        scope.ScopeId,
                        "DISCARD",
                        TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(req)));
                    TableOperationResult discRes = await actor.SubmitAsync(discardEnv, ct);
                    Assert.True(discRes.Status == TableOperationStatus.Accepted, discRes.ReasonCode + " " + discRes.Detail);

                    // Open decision on Seat 1 so ordinary capture is also verified live and across cold reopen.
                    RoundStateMachine afterDisc = actor.GetRoundStateForHost();
                    IReadOnlyList<TileId> s1Hand = afterDisc.Tiles.TilesInZone(TileZone.Hand, 1);
                    TileId s1Drawn = afterDisc.Tiles.DrawnTile!.Value.Tile;
                    var s1Cands = s1Hand.Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t)).ToArray();
                    TableOperationResult openDec = await actor.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(round.RoundId, 1, "dec-s1-cold"), 0L, s1Cands, s1Drawn), ct);
                    Assert.Equal(TableOperationStatus.Configured, openDec.Status);

                    (liveCheatTsumogiri, liveCheatDigests, liveOrdTsumogiri, liveOrdDigests, liveAuthorityHash) =
                        await CaptureAndEncodeBothAsync(actor, discardedTile, ct);
                    Assert.Equal(discardOpeningExtra, liveCheatTsumogiri);
                    Assert.Equal(discardOpeningExtra, liveOrdTsumogiri);
                    liveCheatBalances = actor.GetCheatLedgerForHost().Balances.ToArray();

                    TableOperationResult saved = await actor.SaveCheckpointAsync(ct);
                    Assert.True(saved.Status == TableOperationStatus.Configured, saved.ReasonCode + " " + saved.Detail);
                }

                // Clear InitialRound for cold reopen from persisted checkpoint ONLY.
                options.InitialRound = null;
                await using LocalTableRuntime cold = await LocalTableRuntime.OpenAsync(options, ct);
                TableActor coldActor = GetActor(cold);
                (bool coldCheatTsumogiri, string[] coldCheatDigests, bool coldOrdTsumogiri, string[] coldOrdDigests, string coldAuthorityHash) =
                    await CaptureAndEncodeBothAsync(coldActor, discardedTile, ct);

                Assert.Equal(discardOpeningExtra, coldCheatTsumogiri);
                Assert.Equal(discardOpeningExtra, coldOrdTsumogiri);
                Assert.Equal(liveCheatDigests, coldCheatDigests);
                Assert.Equal(liveOrdDigests, coldOrdDigests);
                Assert.Equal(liveAuthorityHash, coldAuthorityHash);
                Assert.Equal(liveCheatBalances, coldActor.GetCheatLedgerForHost().Balances.ToArray());
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        [Fact]
        public async Task LocalTableRuntime_LegacyV2StartStackingJournalTail_ColdReopenAndUpgradePreserveOpeningDraw()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string tempDir = Path.Combine(
                Path.GetTempPath(),
                "mahjong-m202-d301-tail-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string roomId = "m202-legacy-tail";
                var options = new LocalTableHostOptions
                {
                    RoomId = roomId,
                    SaveDirectory = tempDir,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>())
                };
                typeof(LocalTableHostOptions).GetProperty("AutoPlay", PrivateInstance)!.SetValue(options, false);

                const string roundId = "m202-legacy-tail-round";
                var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
                var wall = TilePositionMap.CreateWall(RecordedRandomDraw.Create(
                    "m202-legacy-tail-seed",
                    Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray()));
                options.InitialRound = RoundStateMachine.CreateUnstarted(spec, wall);

                TileId openingExtra;
                await using (LocalTableRuntime live = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(live);
                    TableScopeRecord scope = IssueTestScope(live, roomId, "m202-scope-tail-1");
                    RoundStateMachine unstarted = actor.GetRoundStateForHost();
                    const string stackReq = "m202-legacy-start-stacking";
                    TableOperationResult stackRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.StartStacking(unstarted.RoundId),
                            new RequestId(stackReq),
                            new StateVersion(0),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            0L,
                            scope.ScopeId,
                            "START_STACKING",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(stackReq))),
                        ct);
                    Assert.True(stackRes.Status == TableOperationStatus.Accepted, stackRes.ReasonCode + " " + stackRes.Detail);
                    RoundStateMachine dealt = actor.GetRoundStateForHost();
                    Assert.Equal(DrawSource.DealExtra, dealt.Tiles.DrawnTile!.Value.Source);
                    openingExtra = dealt.Tiles.DrawnTile.Value.Tile;
                }

                // Rewrite persisted checkpoint+tail into pre-v4 legacy format (v2) with matching v2 StateHash.
                (int baseFmt, TablePayloadSha256 legacyStateHash) = RewriteSaveToLegacyRoundFormat(tempDir, roomId);
                Assert.Equal(RoundRecoveryCodec.FormatVersion, baseFmt);

                options.InitialRound = null;
                string[] upgradedLiveDigests;
                string upgradedAuthHash;
                await using (LocalTableRuntime upgraded = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(upgraded);
                    RoundStateMachine recovered = actor.GetRoundStateForHost();
                    Assert.Equal(RoundPhase.CheatWindow, recovered.Phase);
                    Assert.Equal(openingExtra, recovered.Tiles.DrawnTile!.Value.Tile);
                    Assert.Equal(DrawSource.DealExtra, recovered.Tiles.DrawnTile.Value.Source);

                    // SaveCheckpointAsync at the recovered StateVersion(1) before advancing state must still match legacy hash.
                    TableOperationResult sameVersionSave = await actor.SaveCheckpointAsync(ct);
                    Assert.True(sameVersionSave.Status == TableOperationStatus.Configured, sameVersionSave.ReasonCode + " " + sameVersionSave.Detail);
                    object storeObj = typeof(LocalTableRuntime).GetProperty("StoreForTest", PrivateInstance)!.GetValue(upgraded)!;
                    TableStateRow storedAfterSave = (await ((ITableStore)storeObj).LoadStateAsync(roomId, ct))!;
                    Assert.Equal(legacyStateHash, storedAfterSave.StateHash);

                    TableScopeRecord scope = IssueTestScope(upgraded, roomId, "m202-scope-tail-2");
                    const string discReq = "m202-legacy-tail-discard";
                    TableOperationResult discRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(recovered.RoundId, 0, openingExtra),
                            new RequestId(discReq),
                            new StateVersion(1),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            actor.RecoveryGeneration,
                            scope.ScopeId,
                            "DISCARD",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(discReq))),
                        ct);
                    Assert.True(discRes.Status == TableOperationStatus.Accepted, discRes.ReasonCode + " " + discRes.Detail);

                    RoundStateMachine afterDisc = actor.GetRoundStateForHost();
                    TileId s1Drawn = afterDisc.Tiles.DrawnTile!.Value.Tile;
                    LegalActionOption[] s1Cands = afterDisc.Tiles.TilesInZone(TileZone.Hand, 1)
                        .Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t))
                        .ToArray();
                    TableOperationResult openDec = await actor.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(recovered.RoundId, 1, "dec-s1-tail"), 0L, s1Cands, s1Drawn),
                        ct);
                    Assert.Equal(TableOperationStatus.Configured, openDec.Status);

                    (bool cheatFlag, string[] cheatDigests, bool ordFlag, string[] _, string authHash) =
                        await CaptureAndEncodeBothAsync(actor, openingExtra, ct);
                    Assert.True(cheatFlag);
                    Assert.True(ordFlag);
                    upgradedLiveDigests = cheatDigests;
                    upgradedAuthHash = authHash;

                    TableOperationResult savedV4 = await actor.SaveCheckpointAsync(ct);
                    Assert.True(savedV4.Status == TableOperationStatus.Configured, savedV4.ReasonCode + " " + savedV4.Detail);
                }

                // Confirm checkpoint was upgraded to v4 and second cold reopen preserves tsumogiri & tensors.
                LocalSave upgradedSave = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(Path.Combine(tempDir, roomId + ".save")));
                TableCheckpoint upgradedCp = LocalSaveCodec.DecodeCheckpoint(upgradedSave.BaseCheckpointBlob);
                Assert.Equal(RoundRecoveryCodec.OpeningDrawFormatVersion, RoundRecoveryCodec.ReadFormatVersion(upgradedCp.StatePayload));

                await using (LocalTableRuntime cold = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor coldActor = GetActor(cold);
                    (bool coldCheatFlag, string[] coldCheatDigests, bool coldOrdFlag, string[] _, string coldAuthHash) =
                        await CaptureAndEncodeBothAsync(coldActor, openingExtra, ct);
                    Assert.True(coldCheatFlag);
                    Assert.True(coldOrdFlag);
                    Assert.Equal(upgradedLiveDigests, coldCheatDigests);
                    Assert.Equal(upgradedAuthHash, coldAuthHash);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public async Task LocalTableRuntime_LegacyPreDiscardCheckpoint_UpgradesAndPreservesOpeningTsumogiriAndTedashi(
            bool confirmSeatZeroDraw,
            bool discardOpeningExtra)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string tempDir = Path.Combine(
                Path.GetTempPath(),
                "mahjong-m202-d301-pre-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string roomId = "m202-legacy-pre-discard";
                var options = new LocalTableHostOptions
                {
                    RoomId = roomId,
                    SaveDirectory = tempDir,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>())
                };
                typeof(LocalTableHostOptions).GetProperty("AutoPlay", PrivateInstance)!.SetValue(options, false);

                if (confirmSeatZeroDraw)
                {
                    TilePositionMap dealt = TilePositionMap.CreateDealt(
                        RecordedRandomDraw.Create(
                            "m202-legacy-v3-seed",
                            Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray()),
                        0);
                    var spec = new RoundSpec(
                        "m202-legacy-v3-round",
                        0,
                        1,
                        0,
                        0,
                        new long[] { 25000, 25000, 25000, 25000 },
                        0,
                        confirmSeatZeroDraw: true);
                    options.InitialRound = RoundStateMachine.CreateDealt(spec, dealt, RoundPhase.Discard);
                }

                TileId discardedTile;
                await using (LocalTableRuntime initial = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    RoundStateMachine r = GetActor(initial).GetRoundStateForHost();
                    Assert.Equal(DrawSource.DealExtra, r.Tiles.DrawnTile!.Value.Source);
                    TileId extra = r.Tiles.DrawnTile.Value.Tile;
                    discardedTile = discardOpeningExtra
                        ? extra
                        : r.Tiles.TilesInZone(TileZone.Hand, 0).First(t => t != extra);
                }

                (int legacyFmt, _) = RewriteSaveToLegacyRoundFormat(tempDir, roomId);
                Assert.Equal(confirmSeatZeroDraw ? 3 : RoundRecoveryCodec.FormatVersion, legacyFmt);

                options.InitialRound = null;
                string[] liveCheatDigests;
                string[] liveOrdDigests;
                string liveAuthHash;
                await using (LocalTableRuntime upgraded = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(upgraded);
                    RoundStateMachine r = actor.GetRoundStateForHost();
                    Assert.Equal(DrawSource.DealExtra, r.Tiles.DrawnTile!.Value.Source);

                    TableScopeRecord scope = IssueTestScope(upgraded, roomId, "m202-scope-pre-1");
                    const string discReq = "m202-legacy-pre-discard-cmd";
                    TableOperationResult discRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(r.RoundId, 0, discardedTile),
                            new RequestId(discReq),
                            new StateVersion(0),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            actor.RecoveryGeneration,
                            scope.ScopeId,
                            "DISCARD",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(discReq))),
                        ct);
                    Assert.True(discRes.Status == TableOperationStatus.Accepted, discRes.ReasonCode + " " + discRes.Detail);

                    RoundStateMachine afterDisc = actor.GetRoundStateForHost();
                    TileId s1Drawn = afterDisc.Tiles.DrawnTile!.Value.Tile;
                    LegalActionOption[] s1Cands = afterDisc.Tiles.TilesInZone(TileZone.Hand, 1)
                        .Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t))
                        .ToArray();
                    TableOperationResult openDec = await actor.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(r.RoundId, 1, "dec-s1-pre"), 0L, s1Cands, s1Drawn),
                        ct);
                    Assert.Equal(TableOperationStatus.Configured, openDec.Status);

                    (bool cheatFlag, string[] cheatDigests, bool ordFlag, string[] ordDigests, string authHash) =
                        await CaptureAndEncodeBothAsync(actor, discardedTile, ct);
                    Assert.Equal(discardOpeningExtra, cheatFlag);
                    Assert.Equal(discardOpeningExtra, ordFlag);
                    liveCheatDigests = cheatDigests;
                    liveOrdDigests = ordDigests;
                    liveAuthHash = authHash;

                    TableOperationResult saved = await actor.SaveCheckpointAsync(ct);
                    Assert.True(saved.Status == TableOperationStatus.Configured, saved.ReasonCode + " " + saved.Detail);
                }

                LocalSave upgradedSave = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(Path.Combine(tempDir, roomId + ".save")));
                TableCheckpoint upgradedCp = LocalSaveCodec.DecodeCheckpoint(upgradedSave.BaseCheckpointBlob);
                Assert.Equal(RoundRecoveryCodec.OpeningDrawFormatVersion, RoundRecoveryCodec.ReadFormatVersion(upgradedCp.StatePayload));

                await using (LocalTableRuntime reopened = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor coldActor = GetActor(reopened);
                    (bool coldCheatFlag, string[] coldCheatDigests, bool coldOrdFlag, string[] coldOrdDigests, string coldAuthHash) =
                        await CaptureAndEncodeBothAsync(coldActor, discardedTile, ct);
                    Assert.Equal(discardOpeningExtra, coldCheatFlag);
                    Assert.Equal(discardOpeningExtra, coldOrdFlag);
                    Assert.Equal(liveCheatDigests, coldCheatDigests);
                    Assert.Equal(liveOrdDigests, coldOrdDigests);
                    Assert.Equal(liveAuthHash, coldAuthHash);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        [Fact]
        public async Task LocalTableRuntime_TamperedLegacyJournalStateHash_IsRejected()
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string tempDir = Path.Combine(
                Path.GetTempPath(),
                "mahjong-m202-d301-tamper-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string roomId = "m202-legacy-tamper";
                var options = new LocalTableHostOptions
                {
                    RoomId = roomId,
                    SaveDirectory = tempDir,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>())
                };
                typeof(LocalTableHostOptions).GetProperty("AutoPlay", PrivateInstance)!.SetValue(options, false);

                const string roundId = "m202-legacy-tamper-round";
                var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25000, 25000, 25000, 25000 }, 0);
                var wall = TilePositionMap.CreateWall(RecordedRandomDraw.Create(
                    "m202-legacy-tamper-seed",
                    Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray()));
                options.InitialRound = RoundStateMachine.CreateUnstarted(spec, wall);

                await using (LocalTableRuntime live = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(live);
                    TableScopeRecord scope = IssueTestScope(live, roomId, "m202-scope-tamper-1");
                    const string stackReq = "m202-legacy-tamper-stack";
                    TableOperationResult stackRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.StartStacking(roundId),
                            new RequestId(stackReq),
                            new StateVersion(0),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            0L,
                            scope.ScopeId,
                            "START_STACKING",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes(stackReq))),
                        ct);
                    Assert.True(stackRes.Status == TableOperationStatus.Accepted);
                }

                RewriteSaveToLegacyRoundFormat(tempDir, roomId, corruptFinalStateHash: true);

                options.InitialRound = null;
                LocalTableException ex = await Assert.ThrowsAsync<LocalTableException>(
                    async () => await LocalTableRuntime.OpenAsync(options, ct));
                Assert.Contains("RECOVERY_STATE_HASH_MISMATCH", ex.Message, StringComparison.Ordinal);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public async Task LocalTableRuntime_LegacyPostDiscardJournalTail_SameVersionCompactAndUpgrade_PreservesTsumogiriAndTensors(
            bool confirmSeatZeroDraw,
            bool discardOpeningExtra)
        {
            CancellationToken ct = TestContext.Current.CancellationToken;
            string tempDir = Path.Combine(
                Path.GetTempPath(),
                "mahjong-m202-d401-post-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                const string roomId = "m202-legacy-post-discard";
                var options = new LocalTableHostOptions
                {
                    RoomId = roomId,
                    SaveDirectory = tempDir,
                    SeatPlan = LocalTableSeatPlan.FromHumanSeats(Array.Empty<int>())
                };
                typeof(LocalTableHostOptions).GetProperty("AutoPlay", PrivateInstance)!.SetValue(options, false);

                string roundId = confirmSeatZeroDraw ? "m202-d401-v3-round" : "m202-d401-v2-round";
                var spec = new RoundSpec(
                    roundId,
                    0,
                    1,
                    0,
                    0,
                    new long[] { 25000, 25000, 25000, 25000 },
                    0,
                    confirmSeatZeroDraw: confirmSeatZeroDraw);
                TilePositionMap wall = TilePositionMap.CreateWall(RecordedRandomDraw.Create(
                    "m202-d401-seed",
                    Enumerable.Range(0, 136).Select(id => new TileId(id)).ToArray()));
                options.InitialRound = RoundStateMachine.CreateUnstarted(spec, wall);

                TileId openingExtra;
                TileId s0Discarded;
                await using (LocalTableRuntime live = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(live);
                    TableScopeRecord scope = IssueTestScope(live, roomId, "m202-d401-scope-write");
                    TableOperationResult stackRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.StartStacking(roundId),
                            new RequestId("m202-d401-start-stack"),
                            new StateVersion(0),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            0L,
                            scope.ScopeId,
                            "START_STACKING",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("m202-d401-start-stack"))),
                        ct);
                    Assert.True(stackRes.Status == TableOperationStatus.Accepted, stackRes.ReasonCode + " " + stackRes.Detail);

                    RoundStateMachine dealt = actor.GetRoundStateForHost();
                    Assert.Equal(DrawSource.DealExtra, dealt.Tiles.DrawnTile!.Value.Source);
                    openingExtra = dealt.Tiles.DrawnTile.Value.Tile;
                    s0Discarded = discardOpeningExtra
                        ? openingExtra
                        : dealt.Tiles.TilesInZone(TileZone.Hand, 0).First(t => t != openingExtra);

                    TableOperationResult discRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(roundId, 0, s0Discarded),
                            new RequestId("m202-d401-s0-discard"),
                            new StateVersion(1),
                            new OwnerEpoch(1),
                            new ControlEpoch(0),
                            null,
                            0L,
                            scope.ScopeId,
                            "DISCARD",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("m202-d401-s0-discard"))),
                        ct);
                    Assert.True(discRes.Status == TableOperationStatus.Accepted, discRes.ReasonCode + " " + discRes.Detail);
                }

                // Downgrade checkpoint(0) + StartStacking/Discard journal(1..2) to pre-v4 format (v2 or v3).
                int expectedLegacyFmt = confirmSeatZeroDraw ? 3 : RoundRecoveryCodec.FormatVersion;
                (int baseFmt, TablePayloadSha256 legacyTip2Hash) = RewriteSaveToLegacyRoundFormat(tempDir, roomId);
                Assert.Equal(expectedLegacyFmt, baseFmt);

                options.InitialRound = null;
                string[] firstCheatDigests;
                string[] firstOrdDigests;
                string firstAuthHash;
                long controlVersionBeforeSave;
                TablePayloadSha256 controlShaBeforeSave;

                // 1. First cold reopen -> verify ordinary/cheat captures & 7 tensors -> zero-commit SaveCheckpointAsync at StateVersion(2).
                await using (LocalTableRuntime firstReopen = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(firstReopen);
                    TableSnapshot snapBeforeSave = await actor.GetSnapshotAsync(ct);
                    Assert.Equal(2UL, snapBeforeSave.StateVersion.Value);
                    var firstStore = (ITableStore)typeof(LocalTableRuntime)
                        .GetProperty("StoreForTest", PrivateInstance)!
                        .GetValue(firstReopen)!;
                    TableCheckpoint baseCpBeforeSave = (await firstStore.LoadCheckpointAsync(roomId, ct))!;
                    controlVersionBeforeSave = baseCpBeforeSave.ControlVersion;
                    controlShaBeforeSave = baseCpBeforeSave.ControlPayloadSha256;

                    RoundStateMachine afterS0Disc = actor.GetRoundStateForHost();
                    TileId s1Drawn = afterS0Disc.Tiles.DrawnTile!.Value.Tile;
                    LegalActionOption[] s1Cands = afterS0Disc.Tiles.TilesInZone(TileZone.Hand, 1)
                        .Select(t => new LegalActionOption(LegalActionKind.Discard, 1, t))
                        .ToArray();
                    TableOperationResult openDec = await actor.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(roundId, 1, "dec-d401-s1"), 0L, s1Cands, s1Drawn),
                        ct);
                    Assert.Equal(TableOperationStatus.Configured, openDec.Status);

                    bool cheatFlag;
                    bool ordFlag;
                    (cheatFlag, firstCheatDigests, ordFlag, firstOrdDigests, firstAuthHash) =
                        await CaptureAndEncodeBothForViewerAsync(actor, 1, 0, s0Discarded, ct);
                    Assert.Equal(discardOpeningExtra, cheatFlag);
                    Assert.Equal(discardOpeningExtra, ordFlag);

                    TableOperationResult compacted = await actor.SaveCheckpointAsync(ct);
                    Assert.True(compacted.Status == TableOperationStatus.Configured, compacted.ReasonCode + " " + compacted.Detail);

                    TableCheckpoint compactedCp = (await firstStore.LoadCheckpointAsync(roomId, ct))!;
                    Assert.Equal(2UL, compactedCp.StateVersion.Value);
                    Assert.Equal(controlVersionBeforeSave, compactedCp.ControlVersion);
                    Assert.Equal(controlShaBeforeSave, compactedCp.ControlPayloadSha256);
                    Assert.Equal(expectedLegacyFmt, RoundRecoveryCodec.ReadFormatVersion(compactedCp.StatePayload));
                    Assert.Equal(legacyTip2Hash, (await firstStore.LoadStateAsync(roomId, ct))!.StateHash);
                }

                // 2. Second cold reopen directly from compacted same-version legacy checkpoint (StateVersion=2):
                // both ordinary/cheat tsumogiri flags and all 7 tensors must remain bit-exact, control unchanged;
                // then commit Seat 1's discard (StateVersion -> 3), save checkpoint -> upgrades to v4.
                string[] v4CheatDigests;
                string[] v4OrdDigests;
                string v4AuthHash;
                await using (LocalTableRuntime secondReopen = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(secondReopen);
                    TableSnapshot snapAfterReopen = await actor.GetSnapshotAsync(ct);
                    Assert.Equal(2UL, snapAfterReopen.StateVersion.Value);
                    var secondStore = (ITableStore)typeof(LocalTableRuntime)
                        .GetProperty("StoreForTest", PrivateInstance)!
                        .GetValue(secondReopen)!;
                    TableCheckpoint secondCp = (await secondStore.LoadCheckpointAsync(roomId, ct))!;
                    Assert.Equal(controlVersionBeforeSave, secondCp.ControlVersion);
                    Assert.Equal(controlShaBeforeSave, secondCp.ControlPayloadSha256);

                    (bool secondCheatFlag, string[] secondCheatDigests, bool secondOrdFlag, string[] secondOrdDigests, string secondAuthHash) =
                        await CaptureAndEncodeBothForViewerAsync(actor, 1, 0, s0Discarded, ct);
                    Assert.Equal(discardOpeningExtra, secondCheatFlag);
                    Assert.Equal(discardOpeningExtra, secondOrdFlag);
                    Assert.Equal(firstCheatDigests, secondCheatDigests);
                    Assert.Equal(firstOrdDigests, secondOrdDigests);
                    Assert.Equal(firstAuthHash, secondAuthHash);

                    RoundStateMachine beforeS1Disc = actor.GetRoundStateForHost();
                    TileId s1Disc = beforeS1Disc.Tiles.DrawnTile!.Value.Tile;
                    TableScopeRecord scope = IssueTestScope(secondReopen, roomId, "m202-d401-scope-s1");
                    TableOperationResult s1DiscRes = await actor.SubmitAsync(
                        new TableCommandEnvelope(
                            RoundCommand.Discard(roundId, 1, s1Disc),
                            new RequestId("m202-d401-s1-discard"),
                            new StateVersion(2),
                            snapAfterReopen.OwnerEpoch,
                            new ControlEpoch(0),
                            new DecisionId("dec-d401-s1"),
                            actor.RecoveryGeneration,
                            scope.ScopeId,
                            "DISCARD",
                            TablePayloadSha256.Compute(Encoding.UTF8.GetBytes("m202-d401-s1-discard"))),
                        ct);
                    Assert.True(s1DiscRes.Status == TableOperationStatus.Accepted, s1DiscRes.ReasonCode + " " + s1DiscRes.Detail);

                    RoundStateMachine afterS1Disc = actor.GetRoundStateForHost();
                    TileId s2Drawn = afterS1Disc.Tiles.DrawnTile!.Value.Tile;
                    LegalActionOption[] s2Cands = afterS1Disc.Tiles.TilesInZone(TileZone.Hand, 2)
                        .Select(t => new LegalActionOption(LegalActionKind.Discard, 2, t))
                        .ToArray();
                    TableOperationResult openS2 = await actor.OpenDecisionAsync(
                        new PendingDecision(new DecisionKey(roundId, 2, "dec-d401-s2"), 0L, s2Cands, s2Drawn),
                        ct);
                    Assert.Equal(TableOperationStatus.Configured, openS2.Status);

                    bool v4CheatFlag;
                    bool v4OrdFlag;
                    (v4CheatFlag, v4CheatDigests, v4OrdFlag, v4OrdDigests, v4AuthHash) =
                        await CaptureAndEncodeBothForViewerAsync(actor, 2, 0, s0Discarded, ct);
                    Assert.Equal(discardOpeningExtra, v4CheatFlag);
                    Assert.Equal(discardOpeningExtra, v4OrdFlag);

                    TableOperationResult savedV4 = await actor.SaveCheckpointAsync(ct);
                    Assert.True(savedV4.Status == TableOperationStatus.Configured, savedV4.ReasonCode + " " + savedV4.Detail);
                }

                LocalSave upgradedSave = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(Path.Combine(tempDir, roomId + ".save")));
                TableCheckpoint upgradedCp = LocalSaveCodec.DecodeCheckpoint(upgradedSave.BaseCheckpointBlob);
                Assert.Equal(RoundRecoveryCodec.OpeningDrawFormatVersion, RoundRecoveryCodec.ReadFormatVersion(upgradedCp.StatePayload));

                // 3. Third cold reopen from upgraded v4 checkpoint: Seat 0 opening tsumogiri & all 7 tensors remain bit-exact.
                await using (LocalTableRuntime thirdReopen = await LocalTableRuntime.OpenAsync(options, ct))
                {
                    TableActor actor = GetActor(thirdReopen);
                    (bool thirdCheatFlag, string[] thirdCheatDigests, bool thirdOrdFlag, string[] thirdOrdDigests, string thirdAuthHash) =
                        await CaptureAndEncodeBothForViewerAsync(actor, 2, 0, s0Discarded, ct);
                    Assert.Equal(discardOpeningExtra, thirdCheatFlag);
                    Assert.Equal(discardOpeningExtra, thirdOrdFlag);
                    Assert.Equal(v4CheatDigests, thirdCheatDigests);
                    Assert.Equal(v4OrdDigests, thirdOrdDigests);
                    Assert.Equal(v4AuthHash, thirdAuthHash);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            }
        }

        private static TableScopeRecord IssueTestScope(LocalTableRuntime runtime, string roomId, string scopeId)
        {
            object store = typeof(LocalTableRuntime).GetProperty("StoreForTest", PrivateInstance)!.GetValue(runtime)!;
            ulong now = (ulong)DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            return (TableScopeRecord)store.GetType()
                .GetMethod("IssueScope", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
                .Invoke(store, new object[] { "local-m202-user", TableScopeRole.Player, roomId, now, now + 600_000UL, scopeId })!;
        }

        private static (int BaseFormatVersion, TablePayloadSha256 FinalStateHash) RewriteSaveToLegacyRoundFormat(
            string saveDir,
            string roomId,
            bool corruptFinalStateHash = false)
        {
            string primaryPath = Path.Combine(saveDir, roomId + ".save");
            string backupPath = Path.Combine(saveDir, roomId + ".save.prev");
            LocalSave save = LocalSaveCodec.DecodeEnvelope(File.ReadAllBytes(primaryPath));

            TableCheckpoint downgradedBase = DowngradeCheckpoint(LocalSaveCodec.DecodeCheckpoint(save.BaseCheckpointBlob));
            int baseFormatVersion = RoundRecoveryCodec.ReadFormatVersion(downgradedBase.StatePayload);
            save.BaseCheckpointBlob = LocalSaveCodec.EncodeCheckpoint(downgradedBase);
            save.CheckpointSha256 = TablePayloadSha256.Compute(save.BaseCheckpointBlob);

            byte[] latestStatePayload = downgradedBase.StatePayload;
            for (int i = 0; i < save.Operations.Count; i++)
            {
                LocalDurableOperation op = save.Operations[i];
                if (op.NextStatePayload != null)
                {
                    RoundRecoveryState opState = RoundRecoveryCodec.Decode(op.NextStatePayload);
                    op.NextStatePayload = RoundRecoveryCodec.EncodeLegacy(opState);
                    latestStatePayload = op.NextStatePayload;
                }

                if (op.CheckpointBlob != null)
                {
                    TableCheckpoint opCp = DowngradeCheckpoint(LocalSaveCodec.DecodeCheckpoint(op.CheckpointBlob));
                    op.CheckpointBlob = LocalSaveCodec.EncodeCheckpoint(opCp);
                    latestStatePayload = opCp.StatePayload;
                }
            }

            TablePayloadSha256 legacyHash = TablePayloadSha256.Compute(latestStatePayload);
            if (corruptFinalStateHash)
            {
                byte[] tampered = legacyHash.ToArray();
                tampered[0] ^= 0xFF;
                legacyHash = new TablePayloadSha256(tampered);
            }

            save.CurrentState.StateHash = legacyHash;
            byte[] encoded = LocalSaveCodec.EncodeEnvelope(save);
            File.WriteAllBytes(primaryPath, encoded);
            if (File.Exists(backupPath))
            {
                File.WriteAllBytes(backupPath, encoded);
            }

            return (baseFormatVersion, legacyHash);
        }

        private static TableCheckpoint DowngradeCheckpoint(TableCheckpoint source)
        {
            RoundRecoveryState decoded = RoundRecoveryCodec.Decode(source.StatePayload);
            byte[] legacyPayload = RoundRecoveryCodec.EncodeLegacy(decoded);
            return new TableCheckpoint(
                source.RoomId,
                source.StateVersion,
                source.LastEventSeq,
                source.StateFingerprint,
                source.RulesetVersion,
                legacyPayload,
                TablePayloadSha256.Compute(legacyPayload),
                source.ControlVersion,
                source.ControlPayload,
                source.ControlPayloadSha256,
                source.TimingPayload,
                source.TimingPayloadSha256,
                source.CheatPayload,
                source.CheatPayloadSha256,
                source.CommittedFactsPayload,
                source.CommittedFactsPayloadSha256,
                source.CreatedAtUtcMs,
                source.BootId,
                source.SchemaVersion,
                source.TimingVersion,
                source.CapturedMonotonicMillis,
                source.CommittedHistoryPayload,
                source.CommittedHistoryPayloadSha256,
                source.CommittedCommandBindingsPayload,
                source.CommittedCommandBindingsPayloadSha256);
        }

        private static TableActor GetActor(LocalTableRuntime runtime) =>
            (TableActor)typeof(LocalTableRuntime).GetProperty("ActorForTest", PrivateInstance)!.GetValue(runtime)!;

        private static Task<(bool CheatFlag, string[] CheatDigests, bool OrdFlag, string[] OrdDigests, string AuthorityHash)>
            CaptureAndEncodeBothAsync(TableActor actor, TileId discarded, CancellationToken ct) =>
            CaptureAndEncodeBothForViewerAsync(actor, 1, 0, discarded, ct);

        private static async Task<(bool CheatFlag, string[] CheatDigests, bool OrdFlag, string[] OrdDigests, string AuthorityHash)>
            CaptureAndEncodeBothForViewerAsync(
                TableActor actor,
                int viewerSeat,
                int discardOwnerSeat,
                TileId discarded,
                CancellationToken ct)
        {
            TableAiCheatCaptureResult cheatCap = await actor.CaptureAiCheatOpportunityAsync(viewerSeat, false, ct);
            Assert.True(cheatCap.IsCaptured, cheatCap.ReasonCode + " " + cheatCap.Detail);
            AiCheatOpportunity opp = cheatCap.Opportunity!.View;
            int cheatIdx = cheatCap.Opportunity.VisibleContext!.VisibleDiscards.ToList()
                .FindIndex(d => d.Seat == discardOwnerSeat && d.Tile == discarded);
            Assert.True(cheatIdx >= 0);
            bool cheatFlag = cheatCap.Opportunity.EncodingContext!.DiscardTsumogiriFlags[cheatIdx];

            int relSeat = (discardOwnerSeat - viewerSeat + 4) % 4;
            int tsumogiriChannel = 16 + (relSeat * 6) + 4;

            var cheatBuf = new AiEncodedBuffers();
            AiFeatureEncodingResult cheatRes = AiFeatureEncoder.EncodeCheat(
                opp,
                cheatCap.Opportunity.VisibleContext,
                cheatCap.Opportunity.SpentThisRound,
                cheatBuf.AsInputSpans(),
                cheatCap.Opportunity.EncodingContext,
                new AiCheatPolicy(enabled: false),
                CharacterStyle.Neutral);
            Assert.True(cheatRes.IsSuccess, cheatRes.ReasonCode);
            Assert.Equal(cheatFlag ? 1.0f : 0.0f, cheatBuf.BoardFeatures[(tsumogiriChannel * 34) + discarded.TypeIndex]);

            TableAiObservationResult ordCap = await actor.CaptureAiObservationAsync(viewerSeat, ct);
            Assert.True(ordCap.IsCaptured, ordCap.ReasonCode + " " + ordCap.Detail);
            int ordIdx = ordCap.Observation!.VisibleDiscards.ToList()
                .FindIndex(d => d.Seat == discardOwnerSeat && d.Tile == discarded);
            Assert.True(ordIdx >= 0);
            bool ordFlag = ordCap.EncodingContext!.DiscardTsumogiriFlags[ordIdx];

            var ordBuf = new AiEncodedBuffers();
            AiFeatureEncodingResult ordRes = AiFeatureEncoder.EncodeOrdinary(
                ordCap.Observation,
                ordBuf.AsInputSpans(),
                ordCap.EncodingContext,
                CharacterStyle.Neutral);
            Assert.True(ordRes.IsSuccess, ordRes.ReasonCode);
            Assert.Equal(ordFlag ? 1.0f : 0.0f, ordBuf.BoardFeatures[(tsumogiriChannel * 34) + discarded.TypeIndex]);

            string authHash = new CommandIntent(
                ordCap.Observation,
                ordCap.Observation.LegalActions[0],
                "m202-cold",
                1).AuthorityHash;

            return (cheatFlag, ComputeDigests(cheatBuf), ordFlag, ComputeDigests(ordBuf), authHash);
        }

        private static string[] ComputeDigests(AiEncodedBuffers buffers) => new[]
        {
            Sha256Le(buffers.BoardFeatures),
            Sha256Le(buffers.LegalActionFeatures),
            Sha256Le(buffers.LegalActionMask),
            Sha256Le(buffers.CheatContext),
            Sha256Le(buffers.CharacterStyle),
            Sha256Le(buffers.CheatOptionFeatures),
            Sha256Le(buffers.CheatOptionMask)
        };

        private static string Sha256Le(float[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (int i = 0; i < values.Length; i++)
            {
                int bits = BitConverter.SingleToInt32Bits(values[i]);
                bytes[(i * 4) + 0] = (byte)(bits & 0xFF);
                bytes[(i * 4) + 1] = (byte)((bits >> 8) & 0xFF);
                bytes[(i * 4) + 2] = (byte)((bits >> 16) & 0xFF);
                bytes[(i * 4) + 3] = (byte)((bits >> 24) & 0xFF);
            }

            using SHA256 sha = SHA256.Create();
            byte[] digest = sha.ComputeHash(bytes);
            var sb = new StringBuilder(digest.Length * 2);
            foreach (byte b in digest)
            {
                sb.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }
    }
}
