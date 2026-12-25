using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P34CoverageTests
    {
        // Per-group fingerprints from the independent legacy V4 encoder.
        // An input contributes every row, then the 46 raw bits in slot order.
        [Theory]
        [InlineData(200, 23, "56EECBEA56CBD6C5680560DAFEE4588FBD2333CD221F7FE952A10802D39C4C82")]
        [InlineData(223, 23, "B0EC2D76B45417405404B76FBBBF21E82DE45E5727397059EECC7CF45A101DD5")]
        [InlineData(246, 23, "94D0989DE2D2098B6FBE20988C9777157379E151EF9F0B13429D7D6F6550959C")]
        [InlineData(269, 23, "5DD5979875914381DE7D184D3CD21460EA19262428AE45C9FD0B4F9F34944D28")]
        [InlineData(292, 23, "1F0542E9E65B80B94F67A8B3E6AFFED4B4C94D733E874720737E851C2D878D30")]
        [InlineData(315, 23, "7AC0224E69024870B4983CEB587D1D19B0DA3BC6378099A347E0DACAB5DBB035")]
        [InlineData(338, 23, "E98581CEE7CC9D2DE801C6DBA6258E92AAB74E8F09DADC8F0873DD13DF56C44A")]
        [InlineData(361, 23, "2DDAC607A214ED28C5784E6D0ACB24CB2A967BAA4A5ECA6E1DBEFC199EFB6B34")]
        [InlineData(384, 23, "FE4F11D77CDA8DFBDB56A2235F4FA19CC2C3D70C5C365C68780326E37B2AF9E2")]
        [InlineData(407, 23, "D327E043E79AF2745E63860BA6F360816BF75CFE057D5E4E4302C2EA7A337243")]
        [InlineData(430, 20, "155836ACF2BCA0B848B00E2B137ABA56DDA05A394D7EEAA46DDAFF24DCAAC741")]
        [InlineData(450, 2, "E6A7340255649C547D551107CF6F15168FE8233B8CDEF5E9EF87693B0B5CA538")]
        [InlineData(452, 8, "DB1B6340355CBE6D6944B07BE813BC5DBEF858336EA7F9BBE7D4EAA0F523DE78")]
        [InlineData(460, 1, "B1174CB960E9D3BE5B127D03371B8FCDAB44B287B11754E5A0707090D42716F8")]
        [InlineData(95000, 48, "324F8AD4EDC387F1A8CBA9294EF9D466E0EB29C5CA90DBDCF4F3281BD3172F5D")]
        [InlineData(461, 2, "5A5F8319FF9ED3089EDDCC0BAF05F5152A6748E247AD02C617FFFDAC14BD2836")]
        public void AllColumnsAndRawMaskMatchReference(int first, int count, string expected)
        {
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using var stream = new MemoryStream(34408 * 4 + 46);
            using var writer = new BinaryWriter(stream);
            for (int id = first; id < first + count; id++)
            {
                var frame = P34CoverageRound.Make(id);
                var history = frame.History.Events.ToArray();
                var d = Local1300V4Encoder.DiagnoseWindow(frame, EncoderStage.Normal, TestContext.Current.CancellationToken);
                Assert.Equal(LayoutStatus.LayoutUnverified, d.Status);
                Assert.True(d.AllRowsWritten, $"Case {id} incomplete ({d.ProbabilityStatus})");
                Assert.Equal(history, frame.History.Events);
                Assert.NotNull(d.NativeMask);
                Assert.Equal(46, d.NativeMask.Count);
                stream.SetLength(0);
                for (int row = 0; row < 1012; row++)
                {
                    var values = d.ReadRow(row);
                    Assert.Equal(34, values.Count);
                    foreach (float v in values)
                    {
                        if (!(v >= 0 && v <= 1)) Assert.Fail($"Invalid value in case {id} row {row}");
                        writer.Write((int)Math.Round(v * 10000d, MidpointRounding.ToEven));
                    }
                }
                foreach (bool bit in d.NativeMask) writer.Write(bit);
                Assert.Equal(34408 * 4 + 46, stream.Length);
                digest.AppendData(stream.GetBuffer(), 0, (int)stream.Length);
            }
            Assert.Equal(expected, Convert.ToHexString(digest.GetHashAndReset()));
        }

        [Fact]
        public void ReplacementCannotCreateARetroactivePassedRon()
        {
            // Reverse the safe exchange in case 462. The incoming 5m would
            // turn a previously irrelevant 4s discard into a structural win.
            var sample = P34CoverageRound.Make(462);
            var original = sample.History;
            var events = original.Events.ToList();
            var delta = events.Last();
            var opening = events[0].Tiles.ToArray();
            opening[4] = delta.Tiles[1];
            events[0] = new VisibleEvent(VisibleEventKind.Start, 0, opening);
            events[events.Count - 1] = new VisibleEvent(VisibleEventKind.PrivateHandDelta, 0,
                new[] {delta.Tiles[1], delta.Tiles[0]});
            int opponent = events.FindIndex(e => e.Seat == 1 && e.Kind == VisibleEventKind.Discard);
            var target = ModelTileMapping.ToTile(21, 3);
            events[opponent] = new VisibleEvent(VisibleEventKind.Discard, 1, new[] {target}, tsumogiri: true);
            var history = new VisibleHistory(original.SessionId, original.DecisionKey, original.ControlEpoch,
                original.StateVersion, original.DeadlineMillis, original.Phase, original.StartingScores, 0, events);
            var o = sample.Observation;
            var hand = o.MyHandTileIds.Select(t => t == delta.Tiles[1] ? delta.Tiles[0] : t).ToArray();
            var observation = new AiObservation(o.SessionId, o.DecisionKey, o.ControlEpoch, o.StateVersion,
                o.DecisionDeadlineMillis, o.Phase, o.DealerSeat, o.RoundWind, o.RoundNumber, o.HonbaSticks,
                o.RiichiSticks, o.RemainingWallCount, hand, o.MyDrawnTileId, o.MyMelds, o.VisibleMelds,
                o.VisibleDiscards.Select(d => d.Seat == 1 ? new AiVisibleDiscard(1, target) : d).ToArray(),
                o.VisibleDoraIndicators, o.Scores, hand.Select(t => new Mahjong.Domain.LegalActionOption(
                    Mahjong.Domain.LegalActionKind.Discard, 0, t)).ToArray());
            var frame = new SeatFrame(observation, history);
            Assert.Throws<NotSupportedException>(() => Local1300V4Encoder.DiagnoseWindow(
                frame, EncoderStage.Normal, TestContext.Current.CancellationToken));
            Assert.Throws<NotSupportedException>(() => Local1300V4Encoder.DiagnoseNativeMask(
                frame, EncoderStage.Normal, TestContext.Current.CancellationToken));
        }

        [Fact]
        public void GuaranteedProgressIsNotAStateLimit()
        {
            var f = P34CoverageRound.Make(460);
            var stop = TestContext.Current.CancellationToken;
            var d = Local1300V4Encoder.DiagnoseWindow(f, EncoderStage.Normal, stop);
            Assert.True(d.AllRowsWritten);
            Assert.Equal(33f, d.ReadRow(960).Sum());
            Assert.True(d.ReadRow(961)[0] > 0);
            Assert.True(d.ReadRow(978)[0] > 0);
            Assert.True(d.ReadRow(995)[0] > 0);
            foreach (int start in new[] {961,978,995})
                for (int i = 1; i < 17; i++) Assert.All(d.ReadRow(start + i), v => Assert.Equal(0f, v));
            var limited = Local1300V4Encoder.DiagnoseWindow(f, EncoderStage.Normal, stop, 1);
            Assert.Equal(CurveStatus.StateLimit, limited.ProbabilityStatus);
            Assert.False(limited.AllRowsWritten);
        }
    }
}
