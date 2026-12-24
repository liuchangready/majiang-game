using System;
using Mahjong.Domain;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class TileMarkCheckpointTests
    {
        // Captured from the pre-character (v4) and snail (v5) local builds.
        [Theory]
        [InlineData(3, "Q0xKTQQAAAACAAAAAAAAAKHNMrdVLUGVKAAAACgAAAAoAAAAKAAAACgAAAAAAAAAAgAAAAAAAAABAAAAAQAAAAJyMQAAAAABAAAABWdyb3VwAAAAAAMAAAAAAAAAAQAAAAIAAAACcjEBAAAAAAAAAAAAAAAAAAAA/////wAAAAAAAAAAAAAAAAAAAAAAAAAAAP////8A")]
        [InlineData(4, "Q0xKTQUAAAACAAAAAAAAALtN6tAp1FV/KAAAACgAAAAoAAAAKAAAACgAAAAAAAAAAQAAAAIAAAAAAAAAAQAAAAEAAAACcjEAAAAAAQAAAAVncm91cAAAAAAEAAAAAAAAAAEAAAACAAAAAwAAAAJyMQEAAAAAAAAAAAAAAAAAAAD/////AAAAAAAAAAAAAAAAAAAAAAAAAAAA/////wA=")]
        public void PreviousSavesKeepTheirCharacterAndDuration(int size, string payload)
        {
            var marks = TableCheatLedgerCheckpointCodec.Decode(Convert.FromBase64String(payload))
                .RestoreCheatState().TileMarks;
            Assert.False(marks.IsSkunk(0));
            Assert.Equal(size, marks.RequiredTiles(0));
            var group = Assert.Single(marks.Groups);
            Assert.Equal(size, group.TileIds.Count);
            Assert.Equal(0, group.ExtendedMask);
            Assert.Equal(3, group.ExpiresAfterRoundOrdinal);
        }

        [Fact]
        public void SkunkCanRestoreAPartiallyExpiredGroup()
        {
            var marks = new TileMarkState(skunkSeatMask: 1).RegisterDealtRound("r1").State;
            marks = marks.AddGroup(new TileMarkGroup("g", 0,
                new[] { new TileId(0), new TileId(1), new TileId(2) }, "r1", 1)).State;
            for (int i = 1; i <= 3; i++)
                marks = marks.CompleteRound("r" + i).State.RegisterDealtRound("r" + (i + 1)).State;
            var ledger = CheatLedger.FromSnapshot(40, new[] { 40, 40, 40, 40 }, Array.Empty<CheatLedgerEntry>());
            var state = new CheatState(ledger, marks, new SleeveBloomState(), new BeamSwapState());
            byte[] data = TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(state));
            var loaded = TableCheatLedgerCheckpointCodec.Decode(data).RestoreCheatState().TileMarks;
            Assert.True(loaded.IsSkunk(0));
            Assert.Equal(new[] { new TileId(0), new TileId(2) }, Assert.Single(loaded.Groups).TileIds);
            Assert.Empty(loaded.CompleteRound("r4").State.Groups);
        }
    }
}
