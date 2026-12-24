using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Mahjong.Validation;
using Xunit;

namespace Mahjong.Unity.TableModel.Tests
{
    public sealed class V3MotionMatrixGateTests
    {
        [Fact]
        public void CompleteSyntheticMatrixPassesGate()
        { using var f = new Fixture(); Assert.Equal("", V3MotionMatrixGate.Validate(f.Xml, f.Shots)); }
        [Theory]
        [InlineData(1)] [InlineData(2)] [InlineData(3)]
        public void OverlappingAnonymousBacksAreRejectedByGeometry(int seat)
        {
            using var f = new Fixture();
            string dir = Directory.GetDirectories(f.Shots, $"matrix-{seat}-ClosedKan-*").Single();
            string formation = Path.Combine(dir, "formation.csv"), draws = Path.Combine(dir, "public-draws.csv");
            File.WriteAllLines(formation, File.ReadAllLines(formation).Select(s => s.StartsWith("4,1,", StringComparison.Ordinal) ? s.Replace(",34,20,", ",14,20,") : s));
            int screen = (4 - seat) % 4;
            File.WriteAllLines(draws, File.ReadAllLines(draws).Select(s => s.StartsWith($"4,anonymous,{screen},0,1,", StringComparison.Ordinal) ? s.Replace(",34,20", ",14,20") : s));
            Assert.Contains("formation-overlap:4", V3MotionMatrixGate.Validate(f.Xml, f.Shots));
        }
        [Fact]
        public void ClosedKanAllowsUnrelatedPublicMeld()
        {
            using var f = new Fixture(); string closed = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single();
            File.AppendAllText(Path.Combine(closed, "public-draws.csv"), "3,42,3,1,0,False,0,0,10,20\n");
            Assert.Equal("", V3MotionMatrixGate.Validate(f.Xml, f.Shots));
        }
        [Fact]
        public void QueuedCallAllowsUnrelatedRiverAndAddedKanRetainsOriginalPon()
        {
            using var f = new Fixture();
            string chi = Directory.GetDirectories(f.Shots, "matrix-1-Chi-*").Single(); string chiFile = Path.Combine(chi, "public-draws.csv");
            File.WriteAllLines(chiFile, File.ReadAllLines(chiFile).Where(s => !s.StartsWith("2,", StringComparison.Ordinal)).Append("2,65,2,-1,0,False,0,0,10,20"));
            string add = Directory.GetDirectories(f.Shots, "matrix-1-AddedKan-*").Single(); string addFile = Path.Combine(add, "public-draws.csv");
            File.WriteAllLines(addFile, File.ReadAllLines(addFile).Where(s => !s.StartsWith("2,23,3,0,3,", StringComparison.Ordinal)));
            Assert.Equal("", V3MotionMatrixGate.Validate(f.Xml, f.Shots));
        }
        [Fact]
        public void QueuedClosedKanAllowsSourceRiverWithoutTargetAndUnrelatedPublicGroup()
        {
            using var f = new Fixture();
            string closed = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single(); string file = Path.Combine(closed, "public-draws.csv");
            File.WriteAllLines(file, File.ReadAllLines(file).Where(s => !s.StartsWith("2,", StringComparison.Ordinal))
                .Append("2,65,0,-1,0,False,0,0,10,20").Append("2,42,3,1,0,False,0,0,10,20"));
            Assert.Equal("", V3MotionMatrixGate.Validate(f.Xml, f.Shots));
        }
        [Theory]
        [InlineData("all-skipped")] [InlineData("missing-case")] [InlineData("duplicate-case")]
        [InlineData("missing-frame")] [InlineData("missing-draws")] [InlineData("missing-frame-row")]
        [InlineData("missing-dir")] [InlineData("duplicate-dir")] [InlineData("invalid-png")] [InlineData("failed")]
        [InlineData("wrong-event")] [InlineData("missing-phase")] [InlineData("missing-draw-frame")]
        [InlineData("closed-exposed")] [InlineData("only-unrelated")] [InlineData("corrupt-idat")]
        [InlineData("zlib-invalid-crc-valid")] [InlineData("wrong-dimensions")] [InlineData("target-slot-missing")]
        [InlineData("queued-pon-missing")] [InlineData("closed-exposed-tail")] [InlineData("target-tail-missing")]
        [InlineData("adler-invalid-crc-valid")]
        [InlineData("queued-duplicate")] [InlineData("queued-wrong-slot")]
        [InlineData("formation-missing")] [InlineData("formation-overlap")]
        public void IncompleteSyntheticMatrixFailsGate(string mode)
        {
            using var f = new Fixture(); var doc = XDocument.Load(f.Xml); var cases = doc.Descendants("test-case").ToArray();
            string directory = Directory.GetDirectories(f.Shots, "matrix-1-Chi-*").Single();
            switch (mode)
            {
                case "all-skipped": foreach (var test in cases) test.SetAttributeValue("result", "Skipped"); break;
                case "missing-case": cases[0].Remove(); break;
                case "duplicate-case": cases[1].SetAttributeValue("fullname", (string)cases[0].Attribute("fullname")!); break;
                case "failed": cases[0].SetAttributeValue("result", "Failed"); break;
                case "missing-frame": File.Delete(Path.Combine(directory, "000004.png")); break;
                case "missing-draws": File.Delete(Path.Combine(directory, "public-draws.csv")); break;
                case "missing-frame-row": var lines = File.ReadAllLines(Path.Combine(directory, "frames.csv")); File.WriteAllLines(Path.Combine(directory, "frames.csv"), lines.Where(s => !s.StartsWith("4,", StringComparison.Ordinal))); break;
                case "missing-dir": Directory.Delete(directory, true); break;
                case "duplicate-dir": Directory.CreateDirectory(Path.Combine(f.Shots, "matrix-1-Chi-" + Guid.NewGuid().ToString("N"))); break;
                case "invalid-png": File.WriteAllText(Path.Combine(directory, "000004.png"), "not a png"); break;
                case "wrong-event": string drawPath = Path.Combine(directory, "public-draws.csv"); File.WriteAllText(drawPath, File.ReadAllText(drawPath).Replace(",True,10,1,", ",True,12,1,")); break;
                case "missing-phase": string framesPath = Path.Combine(directory, "frames.csv"); File.WriteAllText(framesPath, File.ReadAllText(framesPath).Replace("first-mesh", "")); break;
                case "missing-draw-frame": string drawFile = Path.Combine(directory, "public-draws.csv"); File.WriteAllLines(drawFile, File.ReadAllLines(drawFile).Where(s => !s.StartsWith("4,", StringComparison.Ordinal))); break;
                case "closed-exposed": string closed = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single(); string closedFile = Path.Combine(closed, "public-draws.csv"); File.WriteAllLines(closedFile, File.ReadAllLines(closedFile).Select(s => s.StartsWith("3,anonymous,3,0,1,", StringComparison.Ordinal) ? s.Replace("3,anonymous,", "3,42,") : s)); break;
                case "only-unrelated": string target = Path.Combine(directory, "public-draws.csv"); File.WriteAllLines(target, File.ReadAllLines(target).Where(s => !s.StartsWith("4,", StringComparison.Ordinal)).Append("4,42,2,-1,0,False,0,0,10,20")); break;
                case "corrupt-idat": string image = Path.Combine(directory, "000004.png"); byte[] bytes = File.ReadAllBytes(image); bytes[41] ^= 0x7f; File.WriteAllBytes(image, bytes); break;
                case "zlib-invalid-crc-valid":
                    string zfile = Path.Combine(directory, "000004.png"); byte[] zb = File.ReadAllBytes(zfile); int length = (zb[33] << 24) | (zb[34] << 16) | (zb[35] << 8) | zb[36]; zb[41] ^= 0x7f;
                    uint crc = V3MotionMatrixGate.PngCrc(zb.Skip(37).Take(length + 4).ToArray()); int at = 41 + length;
                    zb[at] = (byte)(crc >> 24); zb[at + 1] = (byte)(crc >> 16); zb[at + 2] = (byte)(crc >> 8); zb[at + 3] = (byte)crc; File.WriteAllBytes(zfile, zb); break;
                case "adler-invalid-crc-valid":
                    string afile = Path.Combine(directory, "000004.png"); byte[] ab = File.ReadAllBytes(afile); int alen = (ab[33] << 24) | (ab[34] << 16) | (ab[35] << 8) | ab[36]; ab[40 + alen] ^= 1;
                    uint ac = V3MotionMatrixGate.PngCrc(ab.Skip(37).Take(alen + 4).ToArray()); int ap = 41 + alen;
                    ab[ap] = (byte)(ac >> 24); ab[ap + 1] = (byte)(ac >> 16); ab[ap + 2] = (byte)(ac >> 8); ab[ap + 3] = (byte)ac; File.WriteAllBytes(afile, ab); break;
                case "wrong-dimensions": File.WriteAllBytes(Path.Combine(directory, "000004.png"), CreatePng(31, 24)); break;
                case "target-slot-missing": string slotfile = Path.Combine(directory, "public-draws.csv"); File.WriteAllLines(slotfile, File.ReadAllLines(slotfile).Where(s => !s.StartsWith("4,21,3,0,1,", StringComparison.Ordinal))); break;
                case "queued-pon-missing": string addDir = Directory.GetDirectories(f.Shots, "matrix-1-AddedKan-*").Single(); string addFile = Path.Combine(addDir, "public-draws.csv"); File.WriteAllLines(addFile, File.ReadAllLines(addFile).Where(s => !s.StartsWith("2,21,3,0,1,", StringComparison.Ordinal))); break;
                case "closed-exposed-tail": string endDir = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single(); string endFile = Path.Combine(endDir, "public-draws.csv"); File.WriteAllLines(endFile, File.ReadAllLines(endFile).Select(s => s.StartsWith("7,anonymous,3,0,1,", StringComparison.Ordinal) ? s.Replace("7,anonymous,", "7,42,") : s)); break;
                case "target-tail-missing": string tailFile = Path.Combine(directory, "public-draws.csv"); File.WriteAllLines(tailFile, File.ReadAllLines(tailFile).Where(s => !s.StartsWith("7,21,3,0,1,", StringComparison.Ordinal))); break;
                case "queued-duplicate":
                    string queuedDir = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single(); string queuedFile = Path.Combine(queuedDir, "public-draws.csv");
                    string duplicate = File.ReadAllLines(queuedFile).Single(s => s.StartsWith("2,anonymous,3,0,0,", StringComparison.Ordinal));
                    File.AppendAllText(queuedFile, duplicate + Environment.NewLine); break;
                case "queued-wrong-slot":
                    string wrongDir = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single(); string wrongFile = Path.Combine(wrongDir, "public-draws.csv");
                    File.WriteAllLines(wrongFile, File.ReadAllLines(wrongFile).Select(s => s.StartsWith("2,anonymous,3,0,1,", StringComparison.Ordinal) ? s.Replace(",3,0,1,", ",3,0,0,") : s)); break;
                case "formation-missing": File.Delete(Path.Combine(directory, "formation.csv")); break;
                case "formation-overlap":
                    string overlapDir = Directory.GetDirectories(f.Shots, "matrix-1-ClosedKan-*").Single();
                    string overlapFile = Path.Combine(overlapDir, "formation.csv"), overlapDraw = Path.Combine(overlapDir, "public-draws.csv");
                    File.WriteAllLines(overlapFile, File.ReadAllLines(overlapFile).Select(s => s.StartsWith("4,1,", StringComparison.Ordinal) ? s.Replace(",34,20,", ",14,20,") : s));
                    File.WriteAllLines(overlapDraw, File.ReadAllLines(overlapDraw).Select(s => s.StartsWith("4,anonymous,3,0,1,", StringComparison.Ordinal) ? s.Replace(",34,20", ",14,20") : s)); break;
            }
            doc.Save(f.Xml); Assert.NotEqual("", V3MotionMatrixGate.Validate(f.Xml, f.Shots));
        }
        private sealed class Fixture : IDisposable
        {
            private readonly string _root = Path.Combine(Path.GetTempPath(), "v3-matrix-gate-" + Guid.NewGuid().ToString("N"));
            public string Xml => Path.Combine(_root, "results.xml");
            public string Shots => Path.Combine(_root, "screenshots");
            public Fixture()
            {
                Directory.CreateDirectory(Shots); var root = new XElement("test-run");
                byte[] png = CreatePng(32, 24);
                foreach (string kind in new[] { "Chi", "Pon", "OpenKan", "ClosedKan", "AddedKan" }) for (int seat = 1; seat <= 3; seat++)
                {
                    root.Add(new XElement("test-case", new XAttribute("fullname", V3MotionMatrixGate.Prefix + kind + seat), new XAttribute("result", "Passed")));
                    string directory = Path.Combine(Shots, $"matrix-{seat}-{kind}-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
                    var rows = new System.Collections.Generic.List<string> { "frame,monotonic_ms,width,height,seat,kind,event_seq,ordinal,event_frame,first_mesh_frame,completed_frame,captured_tail_frame,next_seq,next_ordinal,next_frame,phases" };
                    var draws = new System.Collections.Generic.List<string> { "frame,entity,seat,group,slot,moving,seq,ordinal,x,y" };
                    var formation = new System.Collections.Generic.List<string> { "frame,slot,x,y,width,height,end_x,end_y,called_slot" };
                    for (int frame = 1; frame <= 7; frame++)
                    {
                        string phase = frame == 2 ? "planned|started|declaration-started" : frame == 3 ? "first-mesh" : frame == 5 ? "completed" : "";
                        rows.Add($"{frame},{frame * 20},32,24,{seat},{kind},10,1,2,3,5,7,11,0,8,{phase}");
                        if (frame >= 2)
                            for (int slot = 0; slot < (kind == "Chi" || kind == "Pon" ? 3 : 4); slot++)
                            {
                                bool moving = frame < 5 && (kind != "AddedKan" || slot == 3);
                                string entity = kind == "ClosedKan" ? "anonymous" : (20 + slot).ToString();
                                draws.Add($"{frame},{entity},{(4 - seat) % 4},0,{slot},{moving},{(moving ? 10 : 0)},{(moving ? 1 : 0)},{10 + frame + slot * 20},20");
                                if (kind != "AddedKan" && frame >= 3 && frame < 5 && (kind == "ClosedKan" || slot != 0))
                                    formation.Add($"{frame},{slot},{10 + frame + slot * 20},20,10,10,{17 + slot * 20},20,{(kind == "ClosedKan" ? -1 : 0)}");
                            }
                        File.WriteAllBytes(Path.Combine(directory, frame.ToString("D6") + ".png"), png);
                    }
                    File.WriteAllLines(Path.Combine(directory, "frames.csv"), rows); File.WriteAllLines(Path.Combine(directory, "public-draws.csv"), draws);
                    File.WriteAllLines(Path.Combine(directory, "formation.csv"), formation);
                }
                new XDocument(root).Save(Xml);
            }
            public void Dispose() { Directory.Delete(_root, true); }
        }
        private static byte[] CreatePng(int width, int height)
        {
            using var result = new MemoryStream();
            byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 }; result.Write(signature);
            void Big(uint value) { result.WriteByte((byte)(value >> 24)); result.WriteByte((byte)(value >> 16)); result.WriteByte((byte)(value >> 8)); result.WriteByte((byte)value); }
            void Chunk(string type, byte[] body)
            {
                byte[] name = System.Text.Encoding.ASCII.GetBytes(type); byte[] sum = name.Concat(body).ToArray();
                Big((uint)body.Length); result.Write(sum); Big(V3MotionMatrixGate.PngCrc(sum));
            }
            var header = new byte[13]; header[2] = (byte)(width >> 8); header[3] = (byte)width; header[6] = (byte)(height >> 8); header[7] = (byte)height; header[8] = 8; header[9] = 6;
            Chunk("IHDR", header);
            using var compressed = new MemoryStream();
            using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Fastest, true))
                for (int row = 0; row < height; row++) { byte[] pixels = new byte[width * 4 + 1]; for (int i = 1; i < pixels.Length; i++) pixels[i] = (byte)(row + i); zlib.Write(pixels); }
            Chunk("IDAT", compressed.ToArray()); Chunk("IEND", Array.Empty<byte>()); return result.ToArray();
        }
    }
}
