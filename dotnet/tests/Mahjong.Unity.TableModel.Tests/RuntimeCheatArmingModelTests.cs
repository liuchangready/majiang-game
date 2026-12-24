using System;
using Mahjong.Contracts;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.Table;
using Xunit;
using WireBeamSwapCandidateView = Mahjong.Contracts.Wire.BeamSwapCandidateView;
using WireBeamSwapView = Mahjong.Contracts.Wire.BeamSwapView;
using WirePrivateCheatView = Mahjong.Contracts.Wire.PrivateCheatView;
using WireSleeveBloomView = Mahjong.Contracts.Wire.SleeveBloomView;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class RuntimeCheatArmingModelTests
    {
        private static readonly RequestId Request = new RequestId("rt-req-1");
        private static readonly RequestScopeId Scope = new RequestScopeId(P43TestData.ScopeId);

        private static TableCommandOwnerContext Owner() => new TableCommandOwnerContext(Request, Scope);

        private static PlayerSnapshot CreateRuntimeSnapshot(
            long cheatPoints = 100L,
            uint armedKind = 0U,
            ulong armRevision = 3UL,
            uint nextDrawOrdinal = 2U,
            string skipReason = "",
            bool riichi = false)
        {
            PlayerSnapshot snap = P43TestData.PlayerSnapshot(stateVersion: 12, eventSeq: 120);
            snap.PublicView.Board.Players[0].Riichi = riichi;
            snap.PrivateView.Cheat = new WirePrivateCheatView
            {
                CheatPoints = cheatPoints,
                ArmedCheatKind = armedKind,
                ArmRevision = armRevision,
                CompletedDrawOrdinal = nextDrawOrdinal - 1U,
                NextDrawOrdinal = nextDrawOrdinal,
                TargetDrawOrdinal = armedKind == 0U ? 0U : nextDrawOrdinal,
                CheatSkipReason = skipReason,
                CheatLifecycleMode = 1U
            };
            return snap;
        }

        [Fact]
        public void ProjectionAndIntents_ArmSwitchDisarmAndEnforceGuards()
        {
            var clock = new ManualTableClock();
            var mapper = new PlayerTableProjectionMapper(clock);
            var factory = new TableCommandIntentFactory(clock);
            var interaction = new TableInteractionState(factory);

            // 1. Arm SleeveBloom -> Carries RoundId, Choice=1, ExpectedArmRevision, ExpectedTargetDrawOrdinal.
            PlayerTableViewState view = mapper.Project(P43TestData.View(CreateRuntimeSnapshot(cheatPoints: 100L, armedKind: 0U)));
            Assert.Equal(PlayerCheatLifecycleMode.RuntimeArming, view.Own!.Cheat!.LifecycleMode);
            Assert.Equal(PlayerArmedDrawCheatKind.None, view.Own.Cheat.ArmedCheatKind);

            Assert.True(interaction.ApplyConfirmedView(view).Accepted);
            Assert.True(interaction.SelectArmDrawCheat(PlayerArmedDrawCheatKind.SleeveBloom).Accepted);
            TableInteractionOutcome built = interaction.BuildIntent(TableIntentKind.ArmDrawCheat, Owner());
            Assert.True(built.Accepted);
            Assert.Equal(CommandKind.ArmDrawCheat, built.Intent!.Kind);
            var doc = new TestPayload(built.Intent);
            Assert.Equal(1U, doc.RequireUInt32(CommandPayloadFields.Choice, "choice"));
            Assert.Equal(3UL, doc.RequireUInt64(CommandPayloadFields.ExpectedArmRevision, "rev"));
            Assert.Equal(2U, doc.RequireUInt32(CommandPayloadFields.ExpectedTargetDrawOrdinal, "ord"));

            // 2. Low balance (<10): switch to BeamSwap rejected, disarm (None) accepted!
            PlayerTableViewState lowView = mapper.Project(P43TestData.View(CreateRuntimeSnapshot(cheatPoints: 5L, armedKind: 1U, armRevision: 4UL)));
            var interactionLow = new TableInteractionState(factory);
            Assert.True(interactionLow.ApplyConfirmedView(lowView).Accepted);
            Assert.False(interactionLow.SelectArmDrawCheat(PlayerArmedDrawCheatKind.BeamSwap).Accepted);
            Assert.True(interactionLow.SelectArmDrawCheat(PlayerArmedDrawCheatKind.None).Accepted);
            Assert.True(interactionLow.BuildIntent(TableIntentKind.ArmDrawCheat, Owner()).Accepted);

            // 3. Riichi forbids BeamSwap arming.
            PlayerTableViewState riichiView = mapper.Project(P43TestData.View(CreateRuntimeSnapshot(cheatPoints: 100L, riichi: true)));
            var interactionRiichi = new TableInteractionState(factory);
            Assert.True(interactionRiichi.ApplyConfirmedView(riichiView).Accepted);
            Assert.False(interactionRiichi.SelectArmDrawCheat(PlayerArmedDrawCheatKind.BeamSwap).Accepted);
            Assert.True(interactionRiichi.SelectArmDrawCheat(PlayerArmedDrawCheatKind.SleeveBloom).Accepted);
        }

        [Fact]
        public void ProjectionPreservesBeamSwapRedactionCandidateIdAndRiichiHints()
        {
            var clock = new ManualTableClock();
            var mapper = new PlayerTableProjectionMapper(clock);
            var factory = new TableCommandIntentFactory(clock);

            PlayerSnapshot snap = CreateRuntimeSnapshot(riichi: true);
            snap.PrivateView.Cheat.SleeveBloom = new WireSleeveBloomView
            {
                OfferId = "arm-bloom-0-d2",
                Mode = "IMMEDIATE",
                FirstTileId = 17,
                SecondTileId = 3,
                ThirdTileId = 99,
                FirstCanTsumo = true,
                FirstCanClosedKan = false,
                SecondCanTsumo = false,
                SecondCanClosedKan = true,
                ThirdCanTsumo = false,
                ThirdCanClosedKan = false
            };
            snap.PrivateView.Cheat.BeamSwap = new WireBeamSwapView
            {
                OfferId = "arm-beam-0-d2",
                DrawnTileId = 17,
                Candidates =
                {
                    new WireBeamSwapCandidateView { Slot = 0, SlotKind = global::Mahjong.Contracts.Wire.BeamSwapSlotKind.DeadWall, SlotIndex = 0, CandidateId = "cand-0" },
                    new WireBeamSwapCandidateView { Slot = 0, SlotKind = global::Mahjong.Contracts.Wire.BeamSwapSlotKind.Replacement, SlotIndex = 0, TileId = 25, CandidateId = "cand-1" }
                },
                SelectableHandTileIds = { 1, 2 }
            };

            PlayerTableViewState projected = mapper.Project(P43TestData.View(snap));
            PlayerSleeveBloomState sb = projected.Own!.Cheat!.ImmediateSleeveBloom!;
            Assert.True(sb.FirstCanTsumo);
            Assert.False(sb.FirstCanClosedKan);
            Assert.False(sb.SecondCanTsumo);
            Assert.True(sb.SecondCanClosedKan);

            PlayerBeamSwapState bs = projected.Own.Cheat.BeamSwap!;
            Assert.Null(bs.Candidates[0].TileId); // unmarked tile redacted
            Assert.Equal("cand-0", bs.Candidates[0].CandidateId);
            Assert.Equal(25U, bs.Candidates[1].TileId);
            Assert.Equal("cand-1", bs.Candidates[1].CandidateId);

            // Submitting BeamSwapChoice carries CandidateIndex + TargetSlotKind to disambiguate DeadWall(0) vs Replacement(0).
            TableCommandIntent swapIntent = factory.CreateSubmitBeamSwapChoice(
                projected,
                BeamSwapChoice.Swap,
                1U,
                bs.Candidates[1],
                Owner());
            var payload = new TestPayload(swapIntent);
            Assert.Equal(1U, payload.RequireUInt32(CommandPayloadFields.CandidateIndex, "candIdx"));
            Assert.Equal("cand-1", payload.RequireString(CommandPayloadFields.CandidateId, "candId"));
            Assert.Equal((uint)PlayerBeamSwapSlotKind.Replacement, payload.RequireUInt32(CommandPayloadFields.TargetSlotKind, "slotKind"));
        }
    }
}
