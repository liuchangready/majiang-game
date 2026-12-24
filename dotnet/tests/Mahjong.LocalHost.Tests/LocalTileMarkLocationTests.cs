using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Client;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Mahjong.Domain.Rules;
using Mahjong.TableRuntime;
using Xunit;
using PlayerSnapshot = Mahjong.Contracts.Wire.PlayerSnapshot;
using PublicSnapshot = Mahjong.Contracts.Wire.PublicSnapshot;
using WireLegalActionView = Mahjong.Contracts.Wire.LegalActionView;
using WireMarkedTileView = Mahjong.Contracts.Wire.MarkedTileView;

namespace Mahjong.LocalHost.Tests
{
    [Collection("LocalHostSerial")]
    public sealed class LocalTileMarkLocationTests
    {
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task LocalWallSidecarMatchesExactPlayerSnapshotAndRejectsOtherIdentities(bool enabled)
        {
            await using var harness = new P41Harness();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            CancellationToken ct = timeout.Token;
            var options = new LocalTableHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = Path.Combine(harness.Root, "wall-sidecar"), RoomId = "wall-sidecar-room",
                OwnerInstanceId = "wall-sidecar-owner", Environment = harness.Options.Environment,
                SeatPlan = LocalTableSeatPlan.AllFourHumanSeats, RevealLocalWallPositions = enabled
            };
            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, ct);
            LocalTableConnectionTicket ownerTicket = room.CreatePlayerTicket(0);
            ITableChannel channel = await room.ConnectAsync(ownerTicket, ct);
            var session = new TableSession(channel, new InMemoryOutboxStore());
            await session.OpenAsync(new TableSessionOpenRequest(ownerTicket.Value, "wall-test"), ct);
            PlayerSnapshot snapshot = await PumpUntilReadyAsync(session, ct);
            var source = Assert.IsAssignableFrom<ILocalWallPositionSource>(channel);
            ulong binding = session.Binding!.BindingEpoch.Value;
            bool Get(string sessionId, string roundId, int seat, ulong epoch, ulong version, ulong eventSeq, ulong stream, ulong projection) =>
                source.TryGetLocalWallPositions(sessionId, roundId, seat, epoch, version, eventSeq, stream, projection, out _);
            var cursor = snapshot.Cursor;
            Assert.Equal(enabled, Get(snapshot.SessionId, snapshot.RoundId, 0, binding, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));
            if (enabled)
            {
                Assert.True(source.TryGetLocalWallPositions(snapshot.SessionId, snapshot.RoundId, 0, binding,
                    snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq, out var ownerCapture));
                Assert.Equal(1, ownerCapture!.DealtRoundOrdinal);
            }
            Assert.False(Get(snapshot.SessionId, snapshot.RoundId, 1, binding, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));
            Assert.False(Get(snapshot.SessionId, snapshot.RoundId, 0, binding + 1, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));
            Assert.False(Get(snapshot.SessionId, snapshot.RoundId, 0, binding, snapshot.StateVersion + 1, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));
            Assert.False(Get(snapshot.SessionId, snapshot.RoundId, 0, binding, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq + 1));
            Assert.False(Get(snapshot.SessionId, "wrong-round", 0, binding, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));

            LocalTableConnectionTicket spectatorTicket = room.CreateSpectatorTicket();
            ITableChannel spectatorChannel = await room.ConnectAsync(spectatorTicket, ct);
            var spectator = new TableSession(spectatorChannel, new InMemoryOutboxStore());
            await spectator.OpenAsync(new TableSessionOpenRequest(spectatorTicket.Value, "wall-spectator"), ct);
            await PumpSpectatorUntilReadyAsync(spectator, ct);
            var spectatorSource = Assert.IsAssignableFrom<ILocalWallPositionSource>(spectatorChannel);
            Assert.False(spectatorSource.TryGetLocalWallPositions(snapshot.SessionId, snapshot.RoundId, 0, binding,
                snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq, out _));
            await spectator.CloseAsync("DONE", ct);
            await session.CloseAsync("DONE", ct);
            Assert.False(Get(snapshot.SessionId, snapshot.RoundId, 0, binding, snapshot.StateVersion, snapshot.EventSeq, cursor.StreamVersion, cursor.ProjectionSeq));
        }

        private static async Task<PlayerSnapshot> PumpUntilReadyAsync(TableSession session, CancellationToken ct)
        {
            for (int i = 0; i < 40 && (session.State != TableConnectionState.Ready || session.PlayerSnapshot == null); i++)
            {
                await session.PumpOnceAsync(ct);
            }

            Assert.Equal(TableConnectionState.Ready, session.State);
            Assert.NotNull(session.PlayerSnapshot);
            return session.PlayerSnapshot!;
        }

        private static async Task<PublicSnapshot> PumpSpectatorUntilReadyAsync(TableSession session, CancellationToken ct)
        {
            for (int i = 0; i < 40 && (session.State != TableConnectionState.Ready || session.PublicSnapshot == null); i++)
            {
                await session.PumpOnceAsync(ct);
            }

            Assert.Equal(TableConnectionState.Ready, session.State);
            Assert.Null(session.PlayerSnapshot);
            Assert.NotNull(session.PublicSnapshot);
            return session.PublicSnapshot!;
        }

        private static async Task PumpUntilStateAdvancesAsync(TableSession session, ulong previousVersion, CancellationToken ct)
        {
            for (int i = 0; i < 60 && session.PlayerSnapshot!.StateVersion <= previousVersion; i++)
            {
                await session.PumpOnceAsync(ct);
                await Task.Delay(5, ct);
            }

            Assert.True(session.PlayerSnapshot!.StateVersion > previousVersion,
                $"Snapshot version did not advance beyond {previousVersion}.");
        }

        private static async Task PumpUntilAsync(
            TableSession session,
            Func<PlayerSnapshot, bool> predicate,
            string failureMessage,
            CancellationToken ct)
        {
            try
            {
                for (int i = 0; i < 120; i++)
                {
                    if (session.PlayerSnapshot != null && predicate(session.PlayerSnapshot))
                    {
                        return;
                    }

                    await session.PumpOnceAsync(ct);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }

            if (session.PlayerSnapshot != null && predicate(session.PlayerSnapshot))
            {
                return;
            }

            var snap = session.PlayerSnapshot;
            string disc = snap == null
                ? "null"
                : string.Join(";", snap.PublicView.Board.Players.Select(p => $"s{p.Seat}:[{string.Join(",", p.Discards.Select(d => d.TileId))}]"));
            string acts = snap?.PrivateView?.Decision == null
                ? "none"
                : string.Join(",", snap.PrivateView.Decision.Actions.Select(a => $"{a.ActionType}({string.Join("/", a.TileIds)})"));
            Assert.Fail($"{failureMessage} (round={snap?.RoundId} seq={snap?.EventSeq} phase={snap?.PublicView?.Board?.Phase} curSeat={snap?.PublicView?.Board?.CurrentSeat} draw={snap?.PrivateView?.DrawnTileId} acts=[{acts}] discards={disc} armed={snap?.PrivateView?.Cheat?.ArmedCheatKind} sleeve={snap?.PrivateView?.Cheat?.SleeveBloom?.OfferId})");
        }

        private static RoundStateMachine BuildPonMeldRound(string roundId)
        {
            // Seat 0 holds 1, 2 (two 1m copies) + 17, 19 (5m & red-5m) + other tiles;
            // Seat 0 discards safe 120 (North), then AI Seat 1 holds isolated 0 (1m) and draws 126 (White):
            // Basic AI discards isolated 0 -> Seat 0 receives a real DeclarePon claim on {0, 1, 2}!
            var wall = Enumerable.Repeat(-1, TileId.Count).ToArray();
            var used = new HashSet<int>();
            void Place(int slot, int tileId)
            {
                Assert.True(used.Add(tileId), $"Duplicate tile {tileId}");
                wall[slot] = tileId;
            }

            int[][] hands =
            {
                new[] { 1, 2, 17, 19, 8, 12, 20, 24, 28, 108, 109, 110, 120 },
                new[] { 0, 48, 52, 56, 76, 77, 80, 84, 88, 113, 114, 115, 125 },
                new[] { 37, 41, 45, 69, 73, 78, 81, 105, 116, 117, 121, 124, 129 },
                new[] { 38, 42, 46, 70, 74, 79, 82, 106, 118, 119, 122, 127, 130 }
            };
            for (int seat = 0; seat < 4; seat++)
            {
                int idx = 0;
                for (int r = 0; r < 3; r++)
                {
                    int baseSlot = r * 16 + 4 * seat;
                    for (int i = 0; i < 4; i++) Place(baseSlot + i, hands[seat][idx++]);
                }

                Place(48 + seat, hands[seat][idx]);
            }

            Place(52, 123); // Dealer draw North (safe discard)
            Place(53, 126); // Seat 1 draws White (pair with 125), discards isolated 0 (1m)!
            int nextUnused = 0;
            for (int slot = 0; slot < wall.Length; slot++)
            {
                if (wall[slot] >= 0) continue;
                while (!used.Add(nextUnused)) nextUnused++;
                wall[slot] = nextUnused;
            }

            var spec = new RoundSpec(roundId, 0, 1, 0, 0, new long[] { 25_000L, 25_000L, 25_000L, 25_000L }, 0);
            return RoundStateMachine.CreateDealt(
                spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("pon-wall-" + roundId, wall.Select(i => new TileId(i)).ToArray()), 0),
                RoundPhase.CheatWindow);
        }

        [Fact]
        public async Task LocalTableHost_TracksDiscardRealPonMeldReconnectAndSpectatorNonOwnerIsolation()
        {
            await using var harness = new P41Harness();
            using var testTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            testTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            CancellationToken ct = testTimeout.Token;

            // Part A: AllFourHumanSeats + Spectator proves real non-owner seats 1..3 and Spectator NEVER receive Seat 0 mark locations.
            var isoOptions = new LocalTableHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = Path.Combine(harness.Root, "pon-iso-all4"),
                RoomId = "pon-iso-room",
                OwnerInstanceId = "pon-iso-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                SeatPlan = LocalTableSeatPlan.AllFourHumanSeats,
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                UseFourSecondTurns = true,
                RevealMarkedTileLocations = true,
                InitialRound = BuildPonMeldRound("pon-iso-r1")
            };
            await using (LocalTableRoom isoRoom = await LocalTableHost.OpenRoomAsync(isoOptions, ct))
            {
                var isoSessions = new TableSession[4];
                for (int seat = 0; seat < 4; seat++)
                {
                    LocalTableConnectionTicket t = isoRoom.CreatePlayerTicket(seat);
                    ITableChannel ch = await isoRoom.ConnectAsync(t, ct);
                    isoSessions[seat] = new TableSession(ch, new InMemoryOutboxStore());
                    await isoSessions[seat].OpenAsync(new TableSessionOpenRequest(t.Value, $"iso-seat{seat}"), ct);
                }
                LocalTableConnectionTicket tsIso = isoRoom.CreateSpectatorTicket();
                ITableChannel chsIso = await isoRoom.ConnectAsync(tsIso, ct);
                var specIso = new TableSession(chsIso, new InMemoryOutboxStore());
                await specIso.OpenAsync(new TableSessionOpenRequest(tsIso.Value, "iso-spec"), ct);

                foreach (TableSession session in isoSessions) await PumpUntilReadyAsync(session, ct);
                await PumpSpectatorUntilReadyAsync(specIso, ct);
                await PumpUntilAsync(isoSessions[0], p => p.PrivateView.Decision != null, "Iso Seat 0 decision missing.", ct);

                PlayerSnapshot s0Iso = isoSessions[0].PlayerSnapshot!;
                uint[] isoMark = { 1u, 2u, 17u, 19u };
                ulong vIso = s0Iso.StateVersion;
                await isoSessions[0].SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitTileMark,
                    CommandPayloadFactory.SubmitTileMark(s0Iso.RoundId, s0Iso.PrivateView.Decision!.DecisionId, 0UL, isoMark),
                    new RequestId("iso-mark"),
                    isoSessions[0].Binding!.Scope.ScopeId,
                    new StateVersion(vIso),
                    new RoundId(s0Iso.RoundId),
                    controlEpoch: new ControlEpoch(s0Iso.PrivateView.Decision.ControlEpoch)), ct);
                await PumpUntilStateAdvancesAsync(isoSessions[0], vIso, ct);
                Assert.All(isoSessions[0].PlayerSnapshot!.PrivateView.Cheat!.TileMark!.Groups[0].Tiles, t =>
                {
                    Assert.Equal("OWN_HAND", t.Area);
                    Assert.Equal(0, t.Seat);
                });

                using (var probeCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    probeCts.CancelAfter(TimeSpan.FromMilliseconds(150));
                    try { await isoSessions[1].PumpOnceAsync(probeCts.Token); } catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                }
                for (int seat = 1; seat < 4; seat++)
                {
                    Assert.Equal(0, isoSessions[seat].PlayerSnapshot!.PrivateView.Cheat?.TileMark?.Groups.Count ?? 0);
                }
                Assert.Null(specIso.PlayerSnapshot);

                for (int seat = 0; seat < 4; seat++) await isoSessions[seat].CloseAsync("ISO_DONE", ct);
                await specIso.CloseAsync("ISO_DONE", ct);
            }

            // Part B: SingleHumanSeatZero (Basic AI) + Spectator: Seat 0 marks {1, 2, 17, 19}, discards 120 (North),
            // Seat 1 AI discards isolated 0 (1m) -> Seat 0 executes real DeclarePon -> {1, 2} move from OWN_HAND to EXPOSED_MELD!
            string roomRoot = Path.Combine(harness.Root, "pon-real");
            var options = new LocalTableHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = roomRoot,
                RoomId = "pon-room",
                OwnerInstanceId = "pon-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                SeatPlan = LocalTableSeatPlan.SingleHumanSeatZero,
                Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, AllowCheats = false },
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                UseFourSecondTurns = true,
                RevealMarkedTileLocations = true,
                InitialRound = BuildPonMeldRound("pon-r1")
            };

            await using LocalTableRoom room = await LocalTableHost.OpenRoomAsync(options, ct);
            LocalTableConnectionTicket t0 = room.CreatePlayerTicket(0);
            ITableChannel ch0 = await room.ConnectAsync(t0, ct);
            var s0 = new TableSession(ch0, new InMemoryOutboxStore());
            await s0.OpenAsync(new TableSessionOpenRequest(t0.Value, "seat0-owner"), ct);

            LocalTableConnectionTicket ts = room.CreateSpectatorTicket();
            ITableChannel chs = await room.ConnectAsync(ts, ct);
            var specSession = new TableSession(chs, new InMemoryOutboxStore());
            await specSession.OpenAsync(new TableSessionOpenRequest(ts.Value, "spectator"), ct);

            await PumpUntilReadyAsync(s0, ct);
            await PumpSpectatorUntilReadyAsync(specSession, ct);
            await PumpUntilAsync(s0, p => p.PrivateView.Decision != null, "Seat 0 opening decision not published.", ct);
            PlayerSnapshot snap0 = s0.PlayerSnapshot!;

            uint[] markTargets = { 1u, 2u, 17u, 19u };
            Assert.True(markTargets.All(id => snap0.PrivateView.Cheat!.TileMark!.SelectableTileIds.Contains(id)));
            ulong v0 = snap0.StateVersion;
            await s0.SubmitAsync(new ProtocolCommand(
                CommandKind.SubmitTileMark,
                CommandPayloadFactory.SubmitTileMark(snap0.RoundId, snap0.PrivateView.Decision!.DecisionId, 0UL, markTargets),
                new RequestId("pon-mark-0"),
                s0.Binding!.Scope.ScopeId,
                new StateVersion(v0),
                new RoundId(snap0.RoundId),
                controlEpoch: new ControlEpoch(snap0.PrivateView.Decision.ControlEpoch)), ct);
            await PumpUntilStateAdvancesAsync(s0, v0, ct);

            Assert.All(s0.PlayerSnapshot!.PrivateView.Cheat!.TileMark!.Groups[0].Tiles, t =>
            {
                Assert.Equal("OWN_HAND", t.Area);
                Assert.Equal(0, t.Seat);
            });

            // Seat 0 discards safe 120 (North) so AI Seat 1 draws 126 and discards isolated 0 (1m).
            PlayerSnapshot afterMark0 = s0.PlayerSnapshot!;
            v0 = afterMark0.StateVersion;
            await s0.SubmitAsync(new ProtocolCommand(
                CommandKind.SubmitAction,
                CommandPayloadFactory.SubmitAction(
                    afterMark0.RoundId,
                    afterMark0.PrivateView.Decision!.DecisionId,
                    afterMark0.PrivateView.Decision.ControlEpoch,
                    ProtocolActionType.DiscardTile,
                    null,
                    new[] { 120u }),
                new RequestId("pon-discard-120"),
                s0.Binding.Scope.ScopeId,
                new StateVersion(v0),
                new RoundId(afterMark0.RoundId),
                decisionId: new DecisionId(afterMark0.PrivateView.Decision!.DecisionId),
                controlEpoch: new ControlEpoch(afterMark0.PrivateView.Decision.ControlEpoch)), ct);

            await PumpUntilAsync(s0, p => p.PrivateView.Decision != null &&
                p.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclarePon),
                "Seat 0 did not receive DeclarePon decision after Seat 1 discarded 0u.", ct);
            snap0 = s0.PlayerSnapshot!;
            WireLegalActionView ponAct = snap0.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclarePon);
            await s0.SubmitAsync(new ProtocolCommand(
                CommandKind.SubmitAction,
                CommandPayloadFactory.SubmitAction(
                    snap0.RoundId,
                    snap0.PrivateView.Decision.DecisionId,
                    snap0.PrivateView.Decision.ControlEpoch,
                    ProtocolActionType.DeclarePon,
                    string.IsNullOrEmpty(ponAct.OptionId) ? null : ponAct.OptionId,
                    ponAct.TileIds),
                new RequestId("pon-claim-0"),
                s0.Binding.Scope.ScopeId,
                new StateVersion(snap0.StateVersion),
                new RoundId(snap0.RoundId),
                decisionId: new DecisionId(snap0.PrivateView.Decision.DecisionId),
                controlEpoch: new ControlEpoch(snap0.PrivateView.Decision.ControlEpoch)), ct);

            await PumpUntilAsync(s0, p =>
                p.PublicView.Board.Players[0].Melds.Count > 0 &&
                p.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.Single(t => t.TileId == 1u).Area == "EXPOSED_MELD",
                "Marked tiles 1u/2u did not transition from OWN_HAND to EXPOSED_MELD on Seat 0 Pon.", ct);

            Dictionary<uint, WireMarkedTileView> ponMap = s0.PlayerSnapshot!.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.ToDictionary(t => t.TileId);
            Assert.Equal("EXPOSED_MELD", ponMap[1u].Area);
            Assert.Equal(0, ponMap[1u].Seat);
            Assert.Equal("EXPOSED_MELD", ponMap[2u].Area);
            Assert.Equal(0, ponMap[2u].Seat);
            Assert.Equal("OWN_HAND", ponMap[17u].Area);
            Assert.Equal("OWN_HAND", ponMap[19u].Area);
            Assert.Contains(1u, s0.PlayerSnapshot.PublicView.Board.Players[0].Melds[0].TileIds);

            for (int i = 0; i < 10 && specSession.PublicSnapshot!.StateVersion < s0.PlayerSnapshot.StateVersion; i++)
            {
                await specSession.PumpOnceAsync(ct);
            }
            Assert.Null(specSession.PlayerSnapshot);
            Assert.NotEmpty(specSession.PublicSnapshot!.View.Board.Players[0].Melds);

            // Reconnect Seat 0 -> EXPOSED_MELD(1,2 Seat=0) + OWN_HAND(17,19) preserved!
            await s0.CloseAsync("PON_BEFORE_RECON", ct);
            LocalTableConnectionTicket t0Rec = room.CreatePlayerTicket(0);
            ITableChannel ch0Rec = await room.ConnectAsync(t0Rec, ct);
            var s0Rec = new TableSession(ch0Rec, new InMemoryOutboxStore());
            await s0Rec.OpenAsync(new TableSessionOpenRequest(t0Rec.Value, "seat0-reconnect"), ct);
            PlayerSnapshot reconSnap = await PumpUntilReadyAsync(s0Rec, ct);
            Dictionary<uint, WireMarkedTileView> byId = reconSnap.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.ToDictionary(t => t.TileId);
            Assert.Equal("EXPOSED_MELD", byId[1u].Area);
            Assert.Equal(0, byId[1u].Seat);
            Assert.Equal("EXPOSED_MELD", byId[2u].Area);
            Assert.Equal(0, byId[2u].Seat);
            Assert.Equal("OWN_HAND", byId[17u].Area);
            Assert.Equal("OWN_HAND", byId[19u].Area);

            await s0Rec.CloseAsync("DONE", ct);
            await specSession.CloseAsync("DONE", ct);
        }

        [Fact]
        public async Task LocalMatchCoordinator_CrossRoundFixture_TracksOppHandsSameCopiesRed5AndOpponentDiscard()
        {
            await using var harness = new P41Harness();
            using var testTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            testTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            CancellationToken ct = testTimeout.Token;
            var options = new LocalMatchHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = Path.Combine(harness.Root, "cross-round-fixture"),
                MatchId = "tm-cross",
                OwnerInstanceId = "tm-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, AllowCheats = false },
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                RevealMarkedTileLocations = true,
                FixtureKind = LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1,
                Rules = new MatchRuleConfig(MatchLength.Tonpuusen, handsPerWind: 2, allowWestExtension: false)
            };

            LocalMatchCoordinator match = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                // Round 1: mark {0, 1, 19, 32}, arm SleeveBloom, discard 32 -> DISCARD(0), swap draw 16 -> Tsumo!
                LocalMatchRound r1 = await match.OpenRoundAsync(ct);
                await r1.Channel.OpenAsync(new TableChannelConnectRequest(r1.Ticket, "r1-ch", null), ct);
                var s1 = new TableSession(r1.Channel, new InMemoryOutboxStore());
                await s1.OpenAsync(new TableSessionOpenRequest(r1.Ticket, "r1-cl"), ct);
                PlayerSnapshot p1 = await PumpUntilReadyAsync(s1, ct);

                uint[] markIds = { 0u, 1u, 19u, 32u };
                ulong v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitTileMark,
                    CommandPayloadFactory.SubmitTileMark(p1.RoundId, p1.PrivateView.Decision!.DecisionId, 0UL, markIds),
                    new RequestId("cr-mark"),
                    s1.Binding!.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);
                await PumpUntilStateAdvancesAsync(s1, v, ct);

                p1 = s1.PlayerSnapshot!;
                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(p1.RoundId, (uint)ArmedDrawCheatKind.SleeveBloom, p1.PrivateView.Cheat!.ArmRevision, p1.PrivateView.Cheat.NextDrawOrdinal),
                    new RequestId("cr-arm"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Control!.ControlEpoch)), ct);
                await PumpUntilStateAdvancesAsync(s1, v, ct);

                p1 = s1.PlayerSnapshot!;
                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p1.RoundId, p1.PrivateView.Decision!.DecisionId, p1.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DiscardTile, null, new[] { 32u }),
                    new RequestId("cr-d32"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    decisionId: new DecisionId(p1.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);

                // Wait for SleeveBloom offer on Seat 0's next draw!
                await PumpUntilAsync(s1, snap => snap.PrivateView.Cheat?.SleeveBloom != null,
                    "Cross-round fixture did not trigger SleeveBloom offer in Round 1.", ct);
                p1 = s1.PlayerSnapshot!;
                var sb = p1.PrivateView.Cheat!.SleeveBloom!;
                string diag = $"First={sb.FirstTileId}, Second={sb.SecondTileId}, Drawn={p1.PrivateView.DrawnTileId}, StateVersion={p1.StateVersion}, OfferId={sb.OfferId}";
                Assert.True(sb.SecondTileId == 16u, diag);
                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitSleeveBloomChoice,
                    CommandPayloadFactory.SubmitSleeveBloomChoice(p1.PrivateView.Cheat.SleeveBloom.OfferId, Mahjong.Contracts.SleeveBloomChoice.Second),
                    new RequestId("cr-sleeve-2"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Control!.ControlEpoch)), ct);

                await PumpUntilAsync(s1, snap =>
                    snap.PrivateView.DrawnTileId == 16u &&
                    snap.PrivateView.Decision != null &&
                    snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                    "Swapping into 16u did not yield Tsumo in Round 1.", ct);

                p1 = s1.PlayerSnapshot!;
                WireLegalActionView tsumoAct = p1.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p1.RoundId, p1.PrivateView.Decision.DecisionId, p1.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(tsumoAct.OptionId) ? null : tsumoAct.OptionId, tsumoAct.TileIds),
                    new RequestId("cr-tsumo"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(p1.StateVersion),
                    new RoundId(p1.RoundId),
                    decisionId: new DecisionId(p1.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s1, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                    "Round 1 did not settle after Tsumo.", ct);

                LocalMatchSnapshot afterR1 = await match.RecordRoundCompletionAsync(ct);
                await s1.CloseAsync("R1_DONE", ct);
                Assert.False(afterR1.Finished);

                // Round 2: Marks from Round 1 persist across rounds into OPPONENT_HAND on seats 3, 2, 1!
                LocalMatchRound r2 = await match.OpenRoundAsync(ct);
                await r2.Channel.OpenAsync(new TableChannelConnectRequest(r2.Ticket, "r2-ch", null), ct);
                var s2 = new TableSession(r2.Channel, new InMemoryOutboxStore());
                await s2.OpenAsync(new TableSessionOpenRequest(r2.Ticket, "r2-cl"), ct);
                PlayerSnapshot p2 = await PumpUntilReadyAsync(s2, ct);

                Dictionary<uint, WireMarkedTileView> r2Map = p2.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.ToDictionary(t => t.TileId);
                Assert.Equal("OPPONENT_HAND", r2Map[0u].Area);
                Assert.Equal(3, r2Map[0u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[1u].Area);
                Assert.Equal(3, r2Map[1u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[19u].Area);
                Assert.Equal(2, r2Map[19u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[32u].Area);
                Assert.Equal(1, r2Map[32u].Seat);

                // Seat 0 discards safe drawn 123u -> Seat 1 draws and discards 32u -> transitions OPPONENT_HAND(1) -> DISCARD(1)!
                await s2.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p2.RoundId, p2.PrivateView.Decision!.DecisionId, p2.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DiscardTile, null, new[] { 123u }),
                    new RequestId("cr-r2-d0"),
                    s2.Binding!.Scope.ScopeId,
                    new StateVersion(p2.StateVersion),
                    new RoundId(p2.RoundId),
                    decisionId: new DecisionId(p2.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p2.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s2, snap =>
                    snap.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.Single(t => t.TileId == 32u).Area == "DISCARD",
                    "AI Seat 1 discard of marked entity 32u did not track to DISCARD.", ct);

                WireMarkedTileView disc32 = s2.PlayerSnapshot!.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.Single(t => t.TileId == 32u);
                Assert.Equal("DISCARD", disc32.Area);
                Assert.Equal(1, disc32.Seat);
                Assert.Equal(0u, disc32.RiverPosition);

                // Round 2 also deterministically draws 105u -> DeclareTsumo -> Round 3 starts cleanly for real round-change UI tests.
                await PumpUntilAsync(s2, snap =>
                    snap.PrivateView.Decision != null &&
                    snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                    "Round 2 did not reach Seat 0 Tsumo.", ct);
                p2 = s2.PlayerSnapshot!;
                WireLegalActionView r2Tsumo = p2.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                await s2.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p2.RoundId, p2.PrivateView.Decision.DecisionId, p2.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(r2Tsumo.OptionId) ? null : r2Tsumo.OptionId, r2Tsumo.TileIds),
                    new RequestId("cr-r2-tsumo"),
                    s2.Binding!.Scope.ScopeId,
                    new StateVersion(p2.StateVersion),
                    new RoundId(p2.RoundId),
                    decisionId: new DecisionId(p2.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p2.PrivateView.Decision.ControlEpoch)), ct);
                await PumpUntilAsync(s2, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                    "Round 2 did not settle after Tsumo.", ct);

                await match.RecordRoundCompletionAsync(ct);
                await s2.CloseAsync("R2_DONE", ct);
                await r2.Channel.CloseAsync(new TableChannelCloseReason("R2_DONE", true), ct);

                LocalMatchRound r3 = await match.OpenRoundAsync(ct);
                await r3.Channel.OpenAsync(new TableChannelConnectRequest(r3.Ticket, "r3-ch", null), ct);
                var s3 = new TableSession(r3.Channel, new InMemoryOutboxStore());
                await s3.OpenAsync(new TableSessionOpenRequest(r3.Ticket, "r3-cl"), ct);
                PlayerSnapshot p3 = await PumpUntilReadyAsync(s3, ct);
                Assert.NotEqual(r2.RoundId, p3.RoundId);
                await s3.CloseAsync("R3_DONE", ct);
                await r3.Channel.CloseAsync(new TableChannelCloseReason("R3_DONE", true), ct);
            }
            finally
            {
                await match.DisposeAsync();
            }
        }

        [Fact]
        public async Task ExplicitRevealFalse_WithRuntimeArmingAndFourSecondTurns_StaysRedactedAcrossInitialAndReload()
        {
            await using var harness = new P41Harness();
            using var testTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            testTimeout.CancelAfter(TimeSpan.FromSeconds(20));
            CancellationToken ct = testTimeout.Token;
            string roomRoot = Path.Combine(harness.Root, "explicit-false-rt4s");

            LocalPlayerCheatScenarioFacts facts = LocalPlayerCheatScenario.GetFacts(LocalPlayerCheatScenarioKind.AuthorizedThreeCheats);
            LocalTableHostOptions options = LocalPlayerCheatScenario.CreateOptions(
                roomRoot,
                "redact-rt4s",
                LocalPlayerCheatScenarioKind.AuthorizedThreeCheats);
            options.Environment = harness.Options.Environment;
            options.CheatLifecycleMode = CheatLifecycleMode.RuntimeArming;
            options.UseFourSecondTurns = true;
            options.RevealMarkedTileLocations = false;

            ITableChannel ch = await LocalTableHost.CreateChannelAsync(options, ct);
            await ch.OpenAsync(new TableChannelConnectRequest(LocalTableHost.IssueTicket(options), "red-ch", null), ct);
            var s = new TableSession(ch, new InMemoryOutboxStore());
            await s.OpenAsync(new TableSessionOpenRequest(LocalTableHost.IssueTicket(options), "red-cl"), ct);
            PlayerSnapshot snap = await PumpUntilReadyAsync(s, ct);

            uint[] picked = facts.ProposedTileMarkTileIds.ToArray();
            ulong v = snap.StateVersion;
            await s.SubmitAsync(new ProtocolCommand(
                CommandKind.SubmitTileMark,
                CommandPayloadFactory.SubmitTileMark(snap.RoundId, snap.PrivateView.Decision!.DecisionId, 0UL, picked),
                new RequestId("red-rt4s-mark"),
                s.Binding!.Scope.ScopeId,
                new StateVersion(v),
                new RoundId(snap.RoundId),
                controlEpoch: new ControlEpoch(snap.PrivateView.Decision.ControlEpoch)), ct);
            await PumpUntilStateAdvancesAsync(s, v, ct);

            Assert.All(s.PlayerSnapshot!.PrivateView.Cheat!.TileMark!.Groups[0].Tiles, t =>
            {
                Assert.Equal(string.Empty, t.Area);
                Assert.Equal(-1, t.Seat);
                Assert.Equal(0u, t.RiverPosition);
            });

            await s.CloseAsync("PAUSE", ct);
            await ch.CloseAsync(new TableChannelCloseReason("PAUSE", true), ct);

            // Re-open the durable save with RevealMarkedTileLocations = false (FileFormatVersion == FourSecondTurnFileFormatVersion): must STAY redacted!
            var reloadOptions = new LocalTableHostOptions
            {
                SaveDirectory = roomRoot,
                RoomId = "redact-rt4s",
                OwnerInstanceId = "redact-rt4s-reload",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, AllowCheats = false },
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                UseFourSecondTurns = true,
                RevealMarkedTileLocations = false
            };
            ITableChannel ch2 = await LocalTableHost.CreateChannelAsync(reloadOptions, ct);
            await ch2.OpenAsync(new TableChannelConnectRequest(LocalTableHost.IssueTicket(reloadOptions), "red-ch2", null), ct);
            var s2 = new TableSession(ch2, new InMemoryOutboxStore());
            await s2.OpenAsync(new TableSessionOpenRequest(LocalTableHost.IssueTicket(reloadOptions), "red-cl2"), ct);
            PlayerSnapshot snap2 = await PumpUntilReadyAsync(s2, ct);

            Assert.All(snap2.PrivateView.Cheat!.TileMark!.Groups[0].Tiles, t =>
            {
                Assert.Equal(string.Empty, t.Area);
                Assert.Equal(-1, t.Seat);
                Assert.Equal(0u, t.RiverPosition);
            });

            await s2.CloseAsync("DONE", ct);
            await ch2.CloseAsync(new TableChannelCloseReason("DONE", true), ct);
        }

        [Fact]
        public async Task LocalMatchCoordinator_ColdRestartAcrossSettledAndOpenedRounds_RestoresTileMarksExpiryAndIsolation()
        {
            await using var harness = new P41Harness();
            using var testTimeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            testTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            CancellationToken ct = testTimeout.Token;
            string root = Path.Combine(harness.Root, "cold-restart-cross-round");
            var options = new LocalMatchHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = root,
                MatchId = "tm-cold",
                OwnerInstanceId = "tm-cold-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                Ai = new LocalAiOptions { ProfileId = LocalAiProfiles.Basic, AllowCheats = false },
                CheatLifecycleMode = CheatLifecycleMode.RuntimeArming,
                RevealMarkedTileLocations = true,
                FixtureKind = LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1,
                Rules = new MatchRuleConfig(MatchLength.Hanchan, handsPerWind: 2, allowWestExtension: false, allowBankruptcy: false)
            };

            string r1GroupId;
            string r1CreatedRoundId;
            int r1CreatedOrdinal;
            int r1ExpiresOrdinal;
            int expectedRound2SeatZeroPoints;

            // Round 1: mark {0,1,19,32}, swap 124->16, Tsumo, settle & dispose BEFORE Round 2 room is created.
            LocalMatchCoordinator match1 = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                LocalMatchRound r1 = await match1.OpenRoundAsync(ct);
                await r1.Channel.OpenAsync(new TableChannelConnectRequest(r1.Ticket, "cr1-ch", null), ct);
                var s1 = new TableSession(r1.Channel, new InMemoryOutboxStore());
                await s1.OpenAsync(new TableSessionOpenRequest(r1.Ticket, "cr1-cl"), ct);
                PlayerSnapshot p1 = await PumpUntilReadyAsync(s1, ct);

                uint[] markIds = { 0u, 1u, 19u, 32u };
                ulong v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitTileMark,
                    CommandPayloadFactory.SubmitTileMark(p1.RoundId, p1.PrivateView.Decision!.DecisionId, 0UL, markIds),
                    new RequestId("cold-mark"),
                    s1.Binding!.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);
                await PumpUntilStateAdvancesAsync(s1, v, ct);

                p1 = s1.PlayerSnapshot!;
                var g1 = Assert.Single(p1.PrivateView.Cheat!.TileMark!.Groups);
                r1GroupId = g1.GroupId;
                r1CreatedRoundId = g1.CreatedRoundId;
                r1CreatedOrdinal = g1.CreatedRoundOrdinal;
                r1ExpiresOrdinal = g1.ExpiresAfterRoundOrdinal;
                Assert.Equal(r1.RoundId, r1CreatedRoundId);
                Assert.Equal(1, r1CreatedOrdinal);
                Assert.Equal(3, r1ExpiresOrdinal);

                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.ArmDrawCheat,
                    CommandPayloadFactory.ArmDrawCheat(p1.RoundId, (uint)ArmedDrawCheatKind.SleeveBloom, p1.PrivateView.Cheat.ArmRevision, p1.PrivateView.Cheat.NextDrawOrdinal),
                    new RequestId("cold-arm"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Control!.ControlEpoch)), ct);
                await PumpUntilStateAdvancesAsync(s1, v, ct);

                p1 = s1.PlayerSnapshot!;
                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p1.RoundId, p1.PrivateView.Decision!.DecisionId, p1.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DiscardTile, null, new[] { 32u }),
                    new RequestId("cold-d32"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    decisionId: new DecisionId(p1.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s1, snap => snap.PrivateView.Cheat?.SleeveBloom != null,
                    "Cold-restart Round 1 did not trigger SleeveBloom offer.", ct);
                p1 = s1.PlayerSnapshot!;
                v = p1.StateVersion;
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitSleeveBloomChoice,
                    CommandPayloadFactory.SubmitSleeveBloomChoice(p1.PrivateView.Cheat!.SleeveBloom!.OfferId, Mahjong.Contracts.SleeveBloomChoice.Second),
                    new RequestId("cold-sl-2"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(v),
                    new RoundId(p1.RoundId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Control!.ControlEpoch)), ct);

                await PumpUntilAsync(s1, snap =>
                    snap.PrivateView.DrawnTileId == 16u &&
                    snap.PrivateView.Decision != null &&
                    snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                    "Cold-restart Round 1 did not yield Tsumo after swapping 16u.", ct);

                p1 = s1.PlayerSnapshot!;
                WireLegalActionView tsumoAct = p1.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                await s1.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p1.RoundId, p1.PrivateView.Decision.DecisionId, p1.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(tsumoAct.OptionId) ? null : tsumoAct.OptionId, tsumoAct.TileIds),
                    new RequestId("cold-r1-tsumo"),
                    s1.Binding.Scope.ScopeId,
                    new StateVersion(p1.StateVersion),
                    new RoundId(p1.RoundId),
                    decisionId: new DecisionId(p1.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p1.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s1, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                    "Cold-restart Round 1 did not settle.", ct);

                expectedRound2SeatZeroPoints = LocalSnapshotFacts.InitialCheatState.Ledger.BalanceOf(0);
                LocalMatchSnapshot afterR1 = await match1.RecordRoundCompletionAsync(ct);
                Assert.Equal(2, afterR1.Ordinal);
                await s1.CloseAsync("COLD_R1_DONE", ct);
                await r1.Channel.CloseAsync(new TableChannelCloseReason("COLD_R1_DONE", true), ct);
            }
            finally
            {
                await match1.DisposeAsync();
            }

            // Window 1 (exact D-3-1): cold-restart AFTER Round 1 settlement and BEFORE Round 2 room is created!
            LocalMatchCoordinator match2 = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                Assert.Equal(2, match2.Snapshot.Ordinal);
                LocalMatchRound r2 = await match2.OpenRoundAsync(ct);
                await r2.Channel.OpenAsync(new TableChannelConnectRequest(r2.Ticket, "cr2-ch", null), ct);
                var s2 = new TableSession(r2.Channel, new InMemoryOutboxStore());
                await s2.OpenAsync(new TableSessionOpenRequest(r2.Ticket, "cr2-cl"), ct);
                PlayerSnapshot p2 = await PumpUntilReadyAsync(s2, ct);

                var r2Group = Assert.Single(p2.PrivateView.Cheat!.TileMark!.Groups);
                Assert.Equal(r1GroupId, r2Group.GroupId);
                Assert.Equal(r1CreatedRoundId, r2Group.CreatedRoundId);
                Assert.Equal(r1CreatedOrdinal, r2Group.CreatedRoundOrdinal);
                Assert.Equal(r1ExpiresOrdinal, r2Group.ExpiresAfterRoundOrdinal);
                Assert.Equal(new[] { 0u, 1u, 19u, 32u }, r2Group.Tiles.Select(t => t.TileId).ToArray());
                Assert.Equal(expectedRound2SeatZeroPoints, p2.PrivateView.Cheat.CheatPoints);

                Dictionary<uint, WireMarkedTileView> r2Map = r2Group.Tiles.ToDictionary(t => t.TileId);
                Assert.Equal("OPPONENT_HAND", r2Map[0u].Area);
                Assert.Equal(3, r2Map[0u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[1u].Area);
                Assert.Equal(3, r2Map[1u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[19u].Area);
                Assert.Equal(2, r2Map[19u].Seat);
                Assert.Equal("OPPONENT_HAND", r2Map[32u].Area);
                Assert.Equal(1, r2Map[32u].Seat);

                // Verify carried TileMark ownership & spectator isolation on restored Round 2 actor
                var persistedState = LocalMatchStateCodec.Load(Path.Combine(LocalTableHostPaths.ResolveSaveDirectory(root), options.MatchId + ".match"));
                Assert.NotNull(persistedState?.CarriedTileMarks);
                var persistedGroup = Assert.Single(persistedState!.CarriedTileMarks!.Groups);
                Assert.Equal(0, persistedGroup.OwnerSeat);
                Assert.Empty(persistedState.CarriedTileMarks.GroupsForSeat(1));
                Assert.Empty(persistedState.CarriedTileMarks.GroupsForSeat(2));
                Assert.Empty(persistedState.CarriedTileMarks.GroupsForSeat(3));

                await s2.CloseAsync("COLD_R2_PAUSE", ct);
                await r2.Channel.CloseAsync(new TableChannelCloseReason("COLD_R2_PAUSE", true), ct);
            }
            finally
            {
                await match2.DisposeAsync();
            }

            // Connect a real Spectator session against the durable Round 2 room to prove unauthorized isolation
            string r2Dir = Path.Combine(LocalTableHostPaths.ResolveSaveDirectory(root), options.MatchId, "r2");
            var r2SpectatorOpts = new LocalTableHostOptions
            {
                SaveDirectory = r2Dir,
                RoomId = "tm-cold-r2",
                OwnerInstanceId = "tm-cold-spec",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = options.Environment,
                RevealMarkedTileLocations = true
            };
            await using (LocalTableRoom r2SpecRoom = await LocalTableHost.OpenRoomAsync(r2SpectatorOpts, ct))
            {
                LocalTableConnectionTicket specT = r2SpecRoom.CreateSpectatorTicket();
                ITableChannel specCh = await r2SpecRoom.ConnectAsync(specT, ct);
                var specSession = new TableSession(specCh, new InMemoryOutboxStore());
                await specSession.OpenAsync(new TableSessionOpenRequest(specT.Value, "cold-r2-spec"), ct);
                PublicSnapshot specPub = await PumpSpectatorUntilReadyAsync(specSession, ct);
                Assert.Null(specSession.PlayerSnapshot);
                Assert.Equal("tm-cold-r2", specPub.RoundId);
                await specSession.CloseAsync("COLD_R2_SPEC_DONE", ct);
            }

            // Window 2: cold-restart AFTER Round 2 room already exists on disk, play Round 2 -> settle -> cold-restart Round 3!
            var round3Options = new LocalMatchHostOptions
            {
                SaveDirectory = root,
                MatchId = options.MatchId,
                OwnerInstanceId = options.OwnerInstanceId,
                LeaseDuration = options.LeaseDuration,
                Environment = options.Environment,
                Ai = options.Ai,
                CheatLifecycleMode = options.CheatLifecycleMode,
                RevealMarkedTileLocations = true,
                RevealLocalWallPositions = true,
                FixtureKind = LocalMatchFixtureKind.TileMarkCrossRoundTrackingV1,
                Rules = options.Rules,
                RoundFactory = (st, _) => BuildInstantSeatZeroTsumoRound(
                    st.CurrentRoundId, st.DealerSeat, st.RoundWind, st.RoundNumber, st.Honba, st.Scores, st.RiichiSticks)
            };
            LocalMatchCoordinator match2Recover = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                LocalMatchRound r2Rec = await match2Recover.OpenRoundAsync(ct);
                await r2Rec.Channel.OpenAsync(new TableChannelConnectRequest(r2Rec.Ticket, "cr2r-ch", null), ct);
                var s2Rec = new TableSession(r2Rec.Channel, new InMemoryOutboxStore());
                await s2Rec.OpenAsync(new TableSessionOpenRequest(r2Rec.Ticket, "cr2r-cl"), ct);
                PlayerSnapshot p2Rec = await PumpUntilReadyAsync(s2Rec, ct);

                var r2RecGroup = Assert.Single(p2Rec.PrivateView.Cheat!.TileMark!.Groups);
                Assert.Equal(r1GroupId, r2RecGroup.GroupId);
                Assert.Equal(new[] { 0u, 1u, 19u, 32u }, r2RecGroup.Tiles.Select(t => t.TileId).ToArray());

                await s2Rec.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p2Rec.RoundId, p2Rec.PrivateView.Decision!.DecisionId, p2Rec.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DiscardTile, null, new[] { 123u }),
                    new RequestId("cold-r2-d0"),
                    s2Rec.Binding!.Scope.ScopeId,
                    new StateVersion(p2Rec.StateVersion),
                    new RoundId(p2Rec.RoundId),
                    decisionId: new DecisionId(p2Rec.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p2Rec.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s2Rec, snap =>
                    snap.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.Single(t => t.TileId == 32u).Area == "DISCARD" &&
                    snap.PrivateView.Decision != null &&
                    snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                    "Recovered Round 2 did not track AI discard 32u to DISCARD and reach Tsumo.", ct);

                p2Rec = s2Rec.PlayerSnapshot!;
                WireMarkedTileView r2Disc32 = p2Rec.PrivateView.Cheat!.TileMark!.Groups[0].Tiles.Single(t => t.TileId == 32u);
                Assert.Equal("DISCARD", r2Disc32.Area);
                Assert.Equal(1, r2Disc32.Seat);
                Assert.Equal(0u, r2Disc32.RiverPosition);

                WireLegalActionView r2Tsumo = p2Rec.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                await s2Rec.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p2Rec.RoundId, p2Rec.PrivateView.Decision.DecisionId, p2Rec.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(r2Tsumo.OptionId) ? null : r2Tsumo.OptionId, r2Tsumo.TileIds),
                    new RequestId("cold-r2-tsumo"),
                    s2Rec.Binding.Scope.ScopeId,
                    new StateVersion(p2Rec.StateVersion),
                    new RoundId(p2Rec.RoundId),
                    decisionId: new DecisionId(p2Rec.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p2Rec.PrivateView.Decision.ControlEpoch)), ct);

                await PumpUntilAsync(s2Rec, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                    "Recovered Round 2 did not settle.", ct);
                await match2Recover.RecordRoundCompletionAsync(ct);
                await s2Rec.CloseAsync("COLD_R2_DONE", ct);
                await r2Rec.Channel.CloseAsync(new TableChannelCloseReason("COLD_R2_DONE", true), ct);
            }
            finally
            {
                await match2Recover.DisposeAsync();
            }

            // Last visible on round 3. Cold round 4 must already be unmarked.
            for (int ord = 3; ord <= 4; ord++)
            {
                LocalMatchCoordinator matchN = await LocalMatchCoordinator.OpenAsync(round3Options, ct);
                try
                {
                    Assert.Equal(ord, matchN.Snapshot.Ordinal);
                    LocalMatchRound rn = await matchN.OpenRoundAsync(ct);
                    await rn.Channel.OpenAsync(new TableChannelConnectRequest(rn.Ticket, $"cr{ord}-ch", null), ct);
                    var sn = new TableSession(rn.Channel, new InMemoryOutboxStore());
                    await sn.OpenAsync(new TableSessionOpenRequest(rn.Ticket, $"cr{ord}-cl"), ct);
                    PlayerSnapshot pn = await PumpUntilReadyAsync(sn, ct);

                    if (ord == 3) Assert.Equal(r1GroupId, Assert.Single(pn.PrivateView.Cheat!.TileMark!.Groups).GroupId);
                    else Assert.Empty(pn.PrivateView.Cheat!.TileMark!.Groups);

                    await PumpUntilAsync(sn, snap =>
                        snap.PrivateView.Decision != null &&
                        snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                        $"Round {ord} instant-win fixture did not expose Tsumo.", ct);
                    pn = sn.PlayerSnapshot!;
                    WireLegalActionView rnTsumo = pn.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                    await sn.SubmitAsync(new ProtocolCommand(
                        CommandKind.SubmitAction,
                        CommandPayloadFactory.SubmitAction(pn.RoundId, pn.PrivateView.Decision.DecisionId, pn.PrivateView.Decision.ControlEpoch,
                            ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(rnTsumo.OptionId) ? null : rnTsumo.OptionId, rnTsumo.TileIds),
                        new RequestId($"cold-r{ord}-tsumo"),
                        sn.Binding!.Scope.ScopeId,
                        new StateVersion(pn.StateVersion),
                        new RoundId(pn.RoundId),
                        decisionId: new DecisionId(pn.PrivateView.Decision.DecisionId),
                        controlEpoch: new ControlEpoch(pn.PrivateView.Decision.ControlEpoch)), ct);

                    await PumpUntilAsync(sn, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                        $"Round {ord} did not settle.", ct);
                    PlayerSnapshot settled = sn.PlayerSnapshot!;
                    Assert.Equal(settled.RoundId, settled.PublicView.SettlementRoundId);
                    Assert.Equal(ord == 3 ? 1 : 0, settled.PrivateView.Cheat!.TileMark!.Groups.Count);
                    var positions = Assert.IsAssignableFrom<ILocalWallPositionSource>(rn.Channel);
                    Assert.True(positions.TryGetLocalWallPositions(settled.SessionId, settled.RoundId, 0, sn.Binding!.BindingEpoch.Value,
                        settled.StateVersion, settled.EventSeq, settled.Cursor.StreamVersion, settled.Cursor.ProjectionSeq, out var settlementSidecar));
                    Assert.Equal(ord, settlementSidecar!.DealtRoundOrdinal);
                    await matchN.RecordRoundCompletionAsync(ct);
                    await sn.CloseAsync($"COLD_R{ord}_DONE", ct);
                    await rn.Channel.CloseAsync(new TableChannelCloseReason($"COLD_R{ord}_DONE", true), ct);
                }
                finally
                {
                    await matchN.DisposeAsync();
                }
            }

            LocalMatchState? afterR4Disk = LocalMatchStateCodec.Load(Path.Combine(LocalTableHostPaths.ResolveSaveDirectory(root), options.MatchId + ".match"));
            Assert.NotNull(afterR4Disk);
            Assert.False(afterR4Disk!.Finished);
            Assert.Empty(afterR4Disk.CarriedTileMarks!.Groups);
            Assert.Equal(4, afterR4Disk.CarriedTileMarks.RequiredTiles(0));

            LocalMatchCoordinator match5 = await LocalMatchCoordinator.OpenAsync(round3Options, ct);
            try
            {
                Assert.Equal(5, match5.Snapshot.Ordinal);
                LocalMatchRound r5 = await match5.OpenRoundAsync(ct);
                await r5.Channel.OpenAsync(new TableChannelConnectRequest(r5.Ticket, "cr5-ch", null), ct);
                var s5 = new TableSession(r5.Channel, new InMemoryOutboxStore());
                await s5.OpenAsync(new TableSessionOpenRequest(r5.Ticket, "cr5-cl"), ct);
                PlayerSnapshot p5 = await PumpUntilReadyAsync(s5, ct);
                Assert.Equal(0, p5.PrivateView.Cheat?.TileMark?.Groups.Count ?? 0);
                await s5.CloseAsync("COLD_R5_DONE", ct);
                await r5.Channel.CloseAsync(new TableChannelCloseReason("COLD_R5_DONE", true), ct);
            }
            finally
            {
                await match5.DisposeAsync();
            }
        }

        [Fact]
        public async Task LocalMatchCoordinator_LegacyMatchWithoutTrailer_LoadsAndRejectsDuplicateRoundReplay()
        {
            await using var harness = new P41Harness();
            CancellationToken ct = TestContext.Current.CancellationToken;
            string root = Path.Combine(harness.Root, "legacy-match-format");
            string saveDir = LocalTableHostPaths.ResolveSaveDirectory(root);
            Directory.CreateDirectory(saveDir);
            string statePath = Path.Combine(saveDir, "legacy-m.match");

            var legacyState = new LocalMatchState();
            legacyState.Restore(
                "legacy-m",
                2,
                2,
                "legacy-m-r2",
                "legacy-m-r2",
                0,
                1,
                0,
                1,
                0,
                new[] { 33_000L, 23_000L, 22_000L, 22_000L },
                Array.Empty<long>(),
                false,
                string.Empty,
                new List<RankingEntry>(),
                new List<LocalMatchRoundRecord>
                {
                    new LocalMatchRoundRecord("legacy-m-r1", "res-1", RoundOutcomeKind.Tsumo, 0, -1, new[] { 33_000L, 23_000L, 22_000L, 22_000L }, 0)
                });
            LocalMatchStateCodec.Save(statePath, legacyState, 0);

            var options = new LocalMatchHostOptions
            {
                SnailSeatMask = 1,
                SaveDirectory = root,
                MatchId = "legacy-m",
                OwnerInstanceId = "legacy-owner",
                LeaseDuration = TimeSpan.FromMinutes(5),
                Environment = harness.Options.Environment,
                RevealMarkedTileLocations = true,
                Rules = new MatchRuleConfig(MatchLength.Hanchan, handsPerWind: 2, allowWestExtension: false),
                RoundFactory = (st, _) => BuildInstantSeatZeroTsumoRound(st.CurrentRoundId, st.DealerSeat, st.RoundWind, st.RoundNumber, st.Honba, st.Scores, st.RiichiSticks)
            };

            LocalMatchCoordinator loaded = await LocalMatchCoordinator.OpenAsync(options, ct);
            try
            {
                Assert.Equal(2, loaded.Snapshot.Ordinal);
                Assert.Equal("legacy-m-r2", loaded.Snapshot.RoundId);
                LocalMatchRound r2 = await loaded.OpenRoundAsync(ct);
                await r2.Channel.OpenAsync(new TableChannelConnectRequest(r2.Ticket, "leg-ch", null), ct);
                var s2 = new TableSession(r2.Channel, new InMemoryOutboxStore());
                await s2.OpenAsync(new TableSessionOpenRequest(r2.Ticket, "leg-cl"), ct);
                PlayerSnapshot p2 = await PumpUntilReadyAsync(s2, ct);
                Assert.Equal(0, p2.PrivateView.Cheat?.TileMark?.Groups.Count ?? 0);

                await PumpUntilAsync(s2, snap =>
                    snap.PrivateView.Decision != null &&
                    snap.PrivateView.Decision.Actions.Any(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo),
                    "Legacy compat Round 2 instant-win fixture did not expose Tsumo.", ct);
                p2 = s2.PlayerSnapshot!;
                WireLegalActionView tsumoAct = p2.PrivateView.Decision!.Actions.First(a => a.ActionType == (uint)ProtocolActionType.DeclareTsumo);
                await s2.SubmitAsync(new ProtocolCommand(
                    CommandKind.SubmitAction,
                    CommandPayloadFactory.SubmitAction(p2.RoundId, p2.PrivateView.Decision.DecisionId, p2.PrivateView.Decision.ControlEpoch,
                        ProtocolActionType.DeclareTsumo, string.IsNullOrEmpty(tsumoAct.OptionId) ? null : tsumoAct.OptionId, tsumoAct.TileIds),
                    new RequestId("leg-r2-tsumo"),
                    s2.Binding!.Scope.ScopeId,
                    new StateVersion(p2.StateVersion),
                    new RoundId(p2.RoundId),
                    decisionId: new DecisionId(p2.PrivateView.Decision.DecisionId),
                    controlEpoch: new ControlEpoch(p2.PrivateView.Decision.ControlEpoch)), ct);
                await PumpUntilAsync(s2, snap => snap.PublicView.Session.Finished || !string.IsNullOrEmpty(snap.PublicView.SettlementRoundId),
                    "Legacy compat Round 2 did not settle.", ct);

                RoundResult realR2Result = ((LocalTableChannel)r2.Channel).RuntimeForMatch!.CurrentRoundResult!;
                LocalMatchSnapshot afterR2 = await loaded.RecordRoundCompletionAsync(ct);
                Assert.Equal(3, afterR2.Ordinal);

                // Replaying terminal settlement or re-applying an already-recorded round must fail closed without advancing ordinal/version.
                await Assert.ThrowsAsync<InvalidOperationException>(() => loaded.RecordRoundCompletionAsync(ct));
                LocalMatchState? afterR2Disk = LocalMatchStateCodec.Load(statePath);
                Assert.NotNull(afterR2Disk);
                Assert.Throws<InvalidOperationException>(() =>
                    afterR2Disk!.ApplyResult(realR2Result, "legacy-m", options.Rules, declareAgariYameAtFinalRound: false));
                Assert.Equal(3, LocalMatchStateCodec.Load(statePath)!.Ordinal);

                await s2.CloseAsync("LEG_DONE", ct);
                await r2.Channel.CloseAsync(new TableChannelCloseReason("LEG_DONE", true), ct);
            }
            finally
            {
                await loaded.DisposeAsync();
            }
        }

        private static RoundStateMachine BuildInstantSeatZeroTsumoRound(
            string roundId,
            int dealerSeat,
            int roundWind,
            int roundNumber,
            int honba,
            long[] scores,
            int riichiSticks)
        {
            var wall = Enumerable.Repeat(-1, TileId.Count).ToArray();
            var used = new HashSet<int>();
            void Place(int slot, int tileId)
            {
                Assert.True(used.Add(tileId), $"Duplicate tile {tileId}");
                wall[slot] = tileId;
            }

            int[] dealerHand = { 4, 8, 12, 20, 24, 28, 40, 44, 48, 56, 60, 64, 72 };
            for (int r = 0; r < 3; r++)
            {
                int baseSlot = r * 16;
                for (int i = 0; i < 4; i++) Place(baseSlot + i, dealerHand[r * 4 + i]);
            }
            Place(48, dealerHand[12]);
            Place(52, 73);
            Place(130, 132);
            int nextUnused = 0;
            for (int slot = 0; slot < wall.Length; slot++)
            {
                if (wall[slot] >= 0) continue;
                while (!used.Add(nextUnused)) nextUnused++;
                wall[slot] = nextUnused;
            }

            var spec = new RoundSpec(roundId, dealerSeat, roundWind, roundNumber, honba, scores, riichiSticks);
            return RoundStateMachine.CreateDealt(
                spec,
                TilePositionMap.CreateDealt(RecordedRandomDraw.Create("instant-tsumo-" + roundId, wall.Select(i => new TileId(i)).ToArray()), dealerSeat),
                RoundPhase.CheatWindow);
        }
    }
}
