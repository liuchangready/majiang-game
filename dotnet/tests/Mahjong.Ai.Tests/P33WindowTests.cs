using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Xunit;

namespace Mahjong.Ai.Tests
{
    public sealed class P33WindowTests
    {
        // Independent encode_obs(4, kan) fingerprints, including every zero,
        // all forecast blocks and all raw bits, before any host intersection.
        [Theory]
        [InlineData(0, "AD4AEAED5EDDE005067EDA2E625AAF29EA0308A35751F4FA0BBD29FFAE2E815E")]
        [InlineData(8, "760E2D3F1464221AF59F8293AE7F98CED3B2C6604A6FC35AA5BCB87548E4B0D0")]
        [InlineData(12, "5401590B81A47674FC1B23F839AE6A75ABF8F8F5FA4994445A9F64D7E02CCF54")]
        [InlineData(100, "1A765848929CDC6DC671DD3E9E68EC14A09E52C80DF2D1A6BE727C0D72A6AFEC")]
        [InlineData(101, "94DA4CEAB2E2E61B256C2228ABC3CCDE1D4EAD80FA00C4FBD26644280215D6F9")]
        [InlineData(102, "759B809B98F4AD8F1FFA6922840576568F42297D0154F7761AFCB23014A9D7D5")]
        [InlineData(103, "24F497915D17A81B7D6A4FBD3113E056D57B935017441DB02F7A715DE93CD9DC")]
        [InlineData(104, "DBA56E8E1B6EA1B56C7E169171B52CA06621CDFF82842327B4168D260B4DE764")]
        [InlineData(105, "AB0CD43296C8994F3620E60015F6F54BBE5983B286650D5922A9BAD5F233C0F6")]
        [InlineData(106, "FD683FC32999D08099599167536F0F524CB4819767D28194003A7B7DFB85C202")]
        [InlineData(107, "A0D7FFB20C085E8B89D64D988977544680093C2DF2A2C8BFC6831073382444AF")]
        [InlineData(108, "6BDF7A1FFE8E07A32604E2B735AC46C153D67DEE8F0026AA1F7A3FCB0F4F7A6B")]
        [InlineData(109, "63776F70B0500E46FF8FD793B8D9B55F74F52C483FA7CC9C8160AC6E09652ED6")]
        [InlineData(110, "D1FB8C978A3352809FFFFF98B43B35F7E2BB81000582C234880627BBE15A022D")]
        [InlineData(111, "7DA414997B7BF47252DD0939525882CB8471D6A990EBBB9C9BFC0B001C32F5B8")]
        [InlineData(112, "3FFD3BCDC4486346A43919332EC207626BB2169BE3C302EF9962B2F893E01655")]
        [InlineData(113, "9D0A939AEFA2FB30712D6755DC646FBCDF9D76DCA03FA7F16330DE0E946D6EDA")]
        [InlineData(114, "7C59128B732B3E9F73BB90F7F78C504C025EA46903F0ED9211ED65CF5C41C032")]
        [InlineData(115, "03C8437090D9BD50E0DD6E4D4561261A836FA4D3616376BA6C59FAD48528FC68")]
        [InlineData(116, "1520B986101D6C52A40A622B450CDCE7EB9B2DDC61F4DF0DD08044DD14398A15")]
        [InlineData(117, "6D2F950538B151C5BD84636337CDDF736F15B097E8D00C0B71E5279BDE30D744")]
        [InlineData(118, "881A0ACDFCF132988DD21BBE1ACB7C89AA74FEA1C87C614AB6DD57170763BA8E")]
        [InlineData(119, "2C0F2F79913FA8357D603565D69E44A7BC8F3594AE604D534E3EC5225AAF1F7D")]
        [InlineData(1000, "C6D545454BCF6FB12254F464C9A265F0C5B24F8C7BB93981847B053FB5F0B99E")]
        [InlineData(1006, "EB1BFF0F1A0B7A7D3F8E155E67B74785B84678B356A71DE5B0ABB8ABCBDEF592")]
        [InlineData(26045, "221A4BBCEB252E1A6A4AC59BA1BC5BFFD8895D1EFD5CCC1B365A566DFAD0F39F")]
        [InlineData(37037, "3D94541661B30512E7CDC68BB62EDEE15FAB95DB0047BD98653E444CFB49EBD1")]
        [InlineData(48000, "076DDB98BAA61C242160AB6E4ECE5EE3AB8283F4F1F4D016BA663E8E99109640")]
        [InlineData(62012, "BA6979976D941FD6A1608926EF39EC2DC4BF11CD3DB79BE9C0468B0E7BC3D777")]
        [InlineData(73002, "E3F0E0E80DEA757A5885A973CD5F1B06F3F7F58B3D68C8F9E0172DB8FEE573CF")]
        [InlineData(120, "1723F802C158AF90099B5DB7C68C51DCA72FE40AF15CE404BAD23C31489861E1")]
        [InlineData(121, "14B4EAA91AADD44810C3ACD0D36556EDEE89D67E69F927B40631F994B02966E8")]
        [InlineData(122, "B7CECF78CEFB07CCA0242CD7EF5FD650B12386E122F6947F40F43D0B86D357F3")]
        [InlineData(123, "D45DB720D9052CCBD9F45C643024671CC67F983A817B28E807E930025F02EC50")]
        [InlineData(124, "2ACB499B706106800BAD9D0FA010769BB570245E4E6B6402026CEABB6B024E62")]
        [InlineData(125, "261FAEC280BE3EBD08E97D9C6DB6995322F9CBC5CAB0A4C7F11CBF791D2D92D3")]
        public void EntireWindowMatchesReference(int id, string expected)
        {
            var (f, stage) = id < 16
                ? (P31OpenRound.Make(id % 4, (id & 4) == 0, id < 8), EncoderStage.Normal)
                : id < 1000 ? P33ReferenceRound.Make(id) : (P3SyntheticRound.Create(id), EncoderStage.Normal);
            var d = Local1300V4Encoder.DiagnoseWindow(f, stage, TestContext.Current.CancellationToken);
            Assert.Equal(LayoutStatus.LayoutUnverified, d.Status);
            Assert.True(d.AllRowsWritten);
            var mask = d.NativeMask;
            Assert.NotNull(mask);
            Assert.Equal(46, mask.Count);
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            for (int row = 0; row < 1012; row++)
            {
                var values = d.ReadRow(row);
                Assert.Equal(34, values.Count);
                foreach (float value in values)
                {
                    Assert.InRange(value, 0f, 1f);
                    writer.Write((int)Math.Round(value * 10000d, MidpointRounding.ToEven));
                }
            }
            foreach (bool bit in mask) writer.Write(bit);
            Assert.Equal(34408 * 4 + 46, stream.Length);
            Assert.Equal(expected, Convert.ToHexString(SHA256.HashData(stream.ToArray())));
        }

        [Theory]
        [InlineData(103, 43)]
        [InlineData(108, 38)]
        [InlineData(109, 42)]
        [InlineData(113, 41)]
        public void NativeResponseCannotAddAnActionToTheHost(int id, int nativeSlot)
        {
            var (f, stage) = P33ReferenceRound.Make(id);
            var d = Local1300V4Encoder.DiagnoseWindow(f, stage, TestContext.Current.CancellationToken);
            Assert.True(d.NativeMask![nativeSlot]);
            var map = Local1300V4Encoder.MapCandidates(f.Observation, stage);
            var offered = map.Intersect(d.NativeMask);
            Assert.Single(offered, x => x);
            Assert.True(offered[45]);
            Assert.False(offered[nativeSlot]);
        }

        [Fact]
        public void EmptyResponseCannotBeConvertedToPass()
        {
            var (f, stage) = P33ReferenceRound.Make(102);
            var d = Local1300V4Encoder.DiagnoseWindow(f, stage, TestContext.Current.CancellationToken);
            Assert.DoesNotContain(true, d.NativeMask!);
            var map = Local1300V4Encoder.MapCandidates(f.Observation, stage);
            Assert.Throws<InvalidOperationException>(() => map.Intersect(d.NativeMask!));
            Assert.False(Local1300V4Encoder.TryLastTurnPass(f, map, d.NativeMask!, out _));
        }

        [Fact]
        public void BudgetAndGuardAreIndependentOfMaskAvailability()
        {
            var f = P3SyntheticRound.Create(1004);
            var d = Local1300V4Encoder.DiagnoseWindow(f, EncoderStage.Normal, TestContext.Current.CancellationToken, 1);
            Assert.Equal(CurveStatus.StateLimit, d.ProbabilityStatus);
            Assert.NotNull(d.NativeMask);
            Assert.False(d.AllRowsWritten);
            Assert.False(d.WasWritten(995));
            Assert.Null(Local1300V4Encoder.Diagnose(f, EncoderStage.Normal, TestContext.Current.CancellationToken).NativeMask);
            Assert.Throws<OperationCanceledException>(() => Local1300V4Encoder.DiagnoseWindow(
                f, EncoderStage.Normal, new CancellationToken(true)));
            Assert.Throws<InvalidOperationException>(() => Local1300V4Encoder.Encode(f, EncoderStage.Normal));
        }
    }
}
