using System;
using System.IO;
using System.Text;
using Mahjong.Domain.Cheat;
using Xunit;

namespace Mahjong.TableRuntime.Tests
{
    public sealed class SeatCharacterCheckpointTests
    {
        // Captured from the v10 Windows player's unmodified Domain and TableRuntime assemblies.
        [Theory]
        [InlineData(6, "Q0xKTQYAAAAAAAAAAAAAAEJD95aO7fIBZAAAAGQAAABkAAAAZAAAAGQAAAAAAAAA//////////8CAAAABAAAABEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP////8AAAAAAAAAAAAAAAAAAAAAAAAAAAD/////AAdvY3RvcHVzAQAAAA==")]
        [InlineData(7, "Q0xKTQcAAAAAAAAAAAAAAHpAq5C1RziyZAAAAGQAAABkAAAAZAAAAGQAAAAAAAAA//////////8CAAAABAAAABEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAP////8AAAAAAAAAAAAAAAAAAAAAAAAAAAD/////AAdvY3RvcHVzAQAAAAEAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=")]
        public void V10SavesPreserveAllKnownSeatsAndDoNotGuessUnmarkedOpponents(int version, string payload)
        {
            byte[] bytes = Convert.FromBase64String(payload);
            Assert.Equal(version, BitConverter.ToInt32(bytes, 4));
            CheatState state = TableCheatLedgerCheckpointCodec.Decode(bytes).RestoreCheatState();
            Assert.Equal(new[] { "octopus", "snail", "skunk", "player" }, state.SeatCharacters.Ids);
            Assert.Equal(bytes, Encode(state));
        }

        [Theory]
        [InlineData(CheatLifecycleMode.RuntimeArming)]
        [InlineData(CheatLifecycleMode.Legacy)]
        public void NewCheckpointBindsEachComputerToItsSeat(CheatLifecycleMode mode)
        {
            CheatLedger ledger = CheatLedger.FromSnapshot(50, new[] { 50, 50, 50, 50 }, Array.Empty<CheatLedgerEntry>());
            var original = new CheatState(ledger, new TileMarkState(), new SleeveBloomState(),
                new BeamSwapState(), lifecycleMode: mode)
                .WithSeatCharacters(new SeatCharacters(new[] { "snail", "octopus", "owl", "octopus" }));
            byte[] bytes = Encode(original);
            Assert.Equal(8, BitConverter.ToInt32(bytes, 4));
            var restored = TableCheatLedgerCheckpointCodec.Decode(bytes).RestoreCheatState();
            Assert.Equal(original.SeatCharacters, restored.SeatCharacters);
            Assert.Equal(original.Fingerprint, restored.Fingerprint);
            Assert.Equal(mode, restored.LifecycleMode);
            Assert.Equal(bytes, Encode(restored));

            // Removing a real octopus changes no other trait mask. The fingerprint must still reject it.
            using var stream = new MemoryStream();
            stream.Write(bytes, 0, bytes.Length - 8);
            using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            writer.Write("player");
            writer.Flush();
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpointCodec.Decode(stream.ToArray()));
            bytes[bytes.Length - 1] = (byte)'x';
            Assert.Throws<InvalidDataException>(() => TableCheatLedgerCheckpointCodec.Decode(bytes));
        }

        private static byte[] Encode(CheatState state) =>
            TableCheatLedgerCheckpointCodec.Encode(TableCheatLedgerCheckpoint.FromCheatState(state));
    }
}
