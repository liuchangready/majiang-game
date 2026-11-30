using System;
using System.Collections.Generic;
using System.Linq;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class M203ModelInferenceContractsTests
    {
        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        [InlineData(float.NegativeInfinity)]
        public void DecoderRejectsNonFiniteOrdinaryAndCheatLogits(float badValue)
        {
            var ordLogits = new float[AiFeatureEncoder.OrdinaryMaxActions];
            var ordMask = new float[AiFeatureEncoder.OrdinaryMaxActions];
            ordMask[0] = 1.0f;
            ordLogits[0] = 1.0f;
            ordLogits[17] = badValue;

            Assert.False(AiLogitDecoder.TrySelectOrdinaryIndex(
                ordLogits, ordMask, explicitSlot: null, out int ordIdx, out string ordReason));
            Assert.Equal("NON_FINITE_MODEL_OUTPUT", ordReason);
            Assert.Equal(-1, ordIdx);

            var cheatLogits = new float[AiFeatureEncoder.CheatTotalSlots];
            var cheatMask = new float[AiFeatureEncoder.CheatTotalSlots];
            cheatMask[1] = 1.0f;
            cheatLogits[1] = 1.0f;
            cheatLogits[64] = badValue;

            Assert.False(AiLogitDecoder.TrySelectCheatSlot(
                cheatLogits, cheatMask, explicitSlot: null, out int cheatSlot, out string cheatReason));
            Assert.Equal("NON_FINITE_MODEL_OUTPUT", cheatReason);
            Assert.Equal(-1, cheatSlot);
        }

        [Fact]
        public void DecoderRejectsMaskedOrOutOfRangeExplicitSlotAndSelectsDeterministicArgmax()
        {
            var cheatLogits = new float[AiFeatureEncoder.CheatTotalSlots];
            var cheatMask = new float[AiFeatureEncoder.CheatTotalSlots];
            // Paid offer pattern: slot 0 masked, slots 1..3 unmasked.
            cheatMask[0] = 0.0f;
            cheatMask[1] = 1.0f;
            cheatMask[2] = 1.0f;
            cheatMask[3] = 1.0f;
            cheatLogits[0] = 100.0f; // masked padding/skip logit must be ignored by argmax
            cheatLogits[1] = 0.5f;
            cheatLogits[2] = 2.0f;
            cheatLogits[3] = 2.0f;   // tie with slot 2 -> lowest index (2) wins deterministically

            Assert.True(AiLogitDecoder.TrySelectCheatSlot(
                cheatLogits, cheatMask, explicitSlot: null, out int bestSlot, out string okReason));
            Assert.Equal(string.Empty, okReason);
            Assert.Equal(2, bestSlot);

            // Explicit slot pointing to masked slot 0 -> rejected.
            Assert.False(AiLogitDecoder.TrySelectCheatSlot(
                cheatLogits, cheatMask, explicitSlot: 0, out _, out string maskedReason));
            Assert.Equal("MODEL_SELECTED_MASKED_SLOT", maskedReason);

            // Explicit slot out of range -> rejected.
            Assert.False(AiLogitDecoder.TrySelectCheatSlot(
                cheatLogits, cheatMask, explicitSlot: 65, out _, out string oobReason));
            Assert.Equal("MODEL_SLOT_OUT_OF_RANGE", oobReason);

            // All-zero mask -> rejected.
            Array.Clear(cheatMask, 0, cheatMask.Length);
            Assert.False(AiLogitDecoder.TrySelectCheatSlot(
                cheatLogits, cheatMask, explicitSlot: null, out _, out string noValidReason));
            Assert.Equal("NO_VALID_MASK_SLOT", noValidReason);
        }

        [Fact]
        public void ManagedCancelHandleSeparatesRequestTerminateFromDispose()
        {
            var handle = new ManagedModelInferenceCancelHandle();
            Assert.False(handle.IsTerminationRequested);
            Assert.False(handle.IsDisposed);

            handle.RequestTerminate();
            Assert.True(handle.IsTerminationRequested);
            Assert.False(handle.IsDisposed);

            handle.Dispose();
            Assert.True(handle.IsTerminationRequested);
            Assert.True(handle.IsDisposed);
        }

        [Fact]
        public void ModelProfileFactoryRegistersBuiltInStrategyId()
        {
            Assert.True(AiProfileIds.IsBuiltIn(AiProfileIds.ModelInference));
            CharacterAiProfile profile = CharacterAiProfile.CreateModel(
                profileId: "m203-octopus-model",
                style: new CharacterStyle(aggression: 0.7, cheatAggression: 0.8),
                cheatPolicy: new AiCheatPolicy(enabled: true, maxSpendPerRound: 30, reservePoints: 10),
                modelVersion: "m203-v1",
                fallbackStrategyId: AiProfileIds.Basic,
                seed: 42UL);
            Assert.Equal(AiProfileIds.ModelInference, profile.StrategyId);
            Assert.Equal("m203-v1", profile.ModelVersion);
            Assert.Equal(AiProfileIds.Basic, profile.FallbackStrategyId);
        }
    }
}
