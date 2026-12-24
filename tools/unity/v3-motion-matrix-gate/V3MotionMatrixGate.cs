#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Xml.Linq;

namespace Mahjong.Validation
{
    public static class V3MotionMatrixGate
    {
        public const string Prefix = "Mahjong.Unity.Tests.PlayMode.C04PlayerCheatScenarioTests.Matrix";
        private static readonly string[] Kinds = { "Chi", "Pon", "OpenKan", "ClosedKan", "AddedKan" };
        private static readonly uint[] CrcTable = BuildCrcTable();
        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++) { uint c = i; for (int b = 0; b < 8; b++) c = (c >> 1) ^ ((c & 1) != 0 ? 0xedb88320U : 0U); table[i] = c; }
            return table;
        }
        public static string Validate(string xml, string screenshots)
        {
            if (!File.Exists(xml) || !Directory.Exists(screenshots)) return "missing-xml-or-screenshots";
            var cases = XDocument.Load(xml).Descendants("test-case").Where(e => ((string?)e.Attribute("fullname") ?? "").StartsWith(Prefix, StringComparison.Ordinal)).ToArray();
            var expected = (from kind in Kinds from seat in Enumerable.Range(1, 3) select Prefix + kind + seat).ToArray();
            if (cases.Length != expected.Length) return "matrix-case-count";
            foreach (string name in expected)
            {
                var matches = cases.Where(e => (string?)e.Attribute("fullname") == name).ToArray();
                if (matches.Length != 1 || (string?)matches[0].Attribute("result") != "Passed") return "case-not-unique-passed:" + name;
            }
            foreach (string kind in Kinds) for (int seat = 1; seat <= 3; seat++)
            {
                string prefix = "matrix-" + seat + "-" + kind + "-";
                var dirs = Directory.GetDirectories(screenshots, prefix + "*", SearchOption.TopDirectoryOnly);
                if (dirs.Length != 1 || !Guid.TryParseExact(Path.GetFileName(dirs[0]).Substring(prefix.Length), "N", out _)) return "capture-not-unique:" + prefix;
                string failure = CheckCapture(dirs[0], seat, kind);
                if (failure.Length != 0) return prefix + failure;
            }
            return "";
        }
        private static string CheckCapture(string directory, int seat, string kind)
        {
            string csv = Path.Combine(directory, "frames.csv"), draws = Path.Combine(directory, "public-draws.csv");
            if (!File.Exists(csv) || !File.Exists(draws)) return "missing-csv";
            string[] lines = File.ReadAllLines(csv), emitted = File.ReadAllLines(draws);
            if (lines.Length < 4 || emitted.Length < 2) return "empty-csv";
            string[] names = lines[0].TrimStart('\uFEFF').Split(',');
            int Col(string n) => Array.IndexOf(names, n);
            string[] required = { "frame", "monotonic_ms", "width", "height", "seat", "kind", "event_seq", "ordinal", "event_frame", "first_mesh_frame", "completed_frame", "captured_tail_frame", "next_seq", "next_ordinal", "next_frame", "phases" };
            if (required.Any(n => Col(n) < 0)) return "bad-frame-header";
            long Parse(string[] row, string n) => long.Parse(row[Col(n)], NumberStyles.None, CultureInfo.InvariantCulture);
            var frameSet = new HashSet<long>(); long previous = -1, previousTime = -1, eventFrame = -1, first = -1, done = -1, tail = -1, seq = -1, ordinal = -1, next = -1, nextOrdinal = -1, nextFrame = -1;
            var phaseCounts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string line in lines.Skip(1))
            {
                string[] row = line.Split(','); if (row.Length != names.Length) return "bad-frame-row";
                long frame = Parse(row, "frame"), time = Parse(row, "monotonic_ms");
                if (previous >= 0 && (frame != previous + 1 || time < previousTime)) return "frame-gap-or-time";
                if (Parse(row, "seat") != seat || row[Col("kind")] != kind) return "capture-identity";
                long e = Parse(row, "event_frame"), f = Parse(row, "first_mesh_frame"), d = Parse(row, "completed_frame"), t = Parse(row, "captured_tail_frame"), s = Parse(row, "event_seq"), o = Parse(row, "ordinal"), n = Parse(row, "next_seq"), no = Parse(row, "next_ordinal"), nf = Parse(row, "next_frame");
                if (previous >= 0 && (e != eventFrame || f != first || d != done || t != tail || s != seq || o != ordinal || n != next || no != nextOrdinal || nf != nextFrame)) return "inconsistent-event";
                eventFrame = e; first = f; done = d; tail = t; seq = s; ordinal = o; next = n; nextOrdinal = no; nextFrame = nf;
                string png = Path.Combine(directory, frame.ToString("D6", CultureInfo.InvariantCulture) + ".png");
                long width = Parse(row, "width"), height = Parse(row, "height");
                if (!File.Exists(png) || !IsDecodablePng(png, width, height)) return "missing-or-invalid-png:" + frame;
                frameSet.Add(frame); previous = frame; previousTime = time;
                foreach (string phase in row[Col("phases")].Split('|')) if (phase.Length > 0)
                {
                    if ((phase == "first-mesh" && frame != first) || (phase == "completed" && frame != done)) return "phase-frame-mismatch:" + phase;
                    phaseCounts[phase] = phaseCounts.TryGetValue(phase, out int count) ? count + 1 : 1;
                }
            }
            if (seq <= 0 || next <= seq || nextFrame <= eventFrame || first < eventFrame || done <= first || tail < done + 2 || previous != tail || !frameSet.Contains(eventFrame - 1) || !frameSet.Contains(first) || !frameSet.Contains(done)) return "incomplete-timing";
            foreach (string phase in new[] { "planned", "started", "first-mesh", "completed", "declaration-started" })
                if (!phaseCounts.TryGetValue(phase, out int count) || count != 1) return "missing-or-duplicate-phase:" + phase;
            if (phaseCounts.ContainsKey("interrupted")) return "interrupted";
            var drawFrames = new HashSet<long>(); string[] drawNames = emitted[0].TrimStart('\uFEFF').Split(','); int drawFrame = Array.IndexOf(drawNames, "frame");
            int dcSeat = Array.IndexOf(drawNames, "seat"), dcGroup = Array.IndexOf(drawNames, "group"), dcSeq = Array.IndexOf(drawNames, "seq"), dcOrdinal = Array.IndexOf(drawNames, "ordinal"), dcEntity = Array.IndexOf(drawNames, "entity"), dcSlot = Array.IndexOf(drawNames, "slot"), dcMoving = Array.IndexOf(drawNames, "moving"), dcX = Array.IndexOf(drawNames, "x"), dcY = Array.IndexOf(drawNames, "y");
            if (drawFrame < 0 || dcEntity < 0 || dcSeat < 0 || dcGroup < 0 || dcSeq < 0 || dcOrdinal < 0 || dcSlot < 0 || dcMoving < 0 || dcX < 0 || dcY < 0) return "bad-draw-header";
            var drawRows = new List<(long frame, int seat, int group, int slot, bool moving, long seq, long ordinal, string entity, double x, double y)>();
            foreach (string line in emitted.Skip(1))
            {
                string[] row = line.Split(','); if (row.Length != drawNames.Length || !long.TryParse(row[drawFrame], out long n) || !frameSet.Contains(n)) return "bad-draw-row";
                if (!int.TryParse(row[dcSeat], out int ds) || !int.TryParse(row[dcGroup], out int dg) || !int.TryParse(row[dcSlot], out int slot) ||
                    !bool.TryParse(row[dcMoving], out bool moving) || !long.TryParse(row[dcSeq], out long es) || !long.TryParse(row[dcOrdinal], out long eo) ||
                    !double.TryParse(row[dcX], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) || !double.TryParse(row[dcY], NumberStyles.Float, CultureInfo.InvariantCulture, out double y)) return "bad-draw-values";
                drawFrames.Add(n); drawRows.Add((n, ds, dg, slot, moving, es, eo, row[dcEntity], x, y));
            }
            int screen = (4 - seat) % 4;
            int[] groups = drawRows.Where(r => r.frame == first && r.seat == screen && r.group >= 0 && r.moving && r.seq == seq && r.ordinal == ordinal).Select(r => r.group).Distinct().ToArray();
            if (groups.Length != 1) return "first-mesh-event-mismatch";
            int targetGroup = groups[0], slots = kind == "Chi" || kind == "Pon" ? 3 : 4;
            var entities = new Dictionary<int, string>();
            for (long n = eventFrame; n <= tail; n++) if (!drawFrames.Contains(n)) return "missing-draw-frame:" + n;
            for (long n = eventFrame; n <= tail; n++)
            {
                var target = drawRows.Where(r => r.frame == n && r.seat == screen && r.group == targetGroup).ToArray();
                if (target.Any(r => r.slot < 0 || r.slot >= slots)) return "invalid-target-slot:" + n;
                if (kind == "ClosedKan" && target.Any(r => r.entity != "anonymous")) return "closed-kan-exposed:" + n;
                if (kind != "ClosedKan" && target.Any(r => !uint.TryParse(r.entity, out uint id) || id > 135)) return "invalid-public-entity:" + n;
                if (kind != "ClosedKan")
                {
                    foreach (var item in target)
                    {
                        if (entities.TryGetValue(item.slot, out string? known) && known != item.entity) return "target-entity-changed:" + n;
                        entities[item.slot] = item.entity;
                    }
                    if (target.Select(r => r.entity).Distinct().Count() != target.Length) return "target-entity-duplicate:" + n;
                }
                if (target.Any(r => r.moving && (r.seq != seq || r.ordinal != ordinal))) return "target-event-mismatch:" + n;
                if (n >= first)
                {
                    for (int slot = 0; slot < slots; slot++)
                        if (target.Count(r => r.slot == slot) != 1) return "target-slot-count:" + n + ":" + slot;
                }
                else
                {
                    if (target.GroupBy(r => r.slot).Any(g => g.Count() != 1)) return "queued-duplicate-slot:" + n;
                }
                if (kind == "AddedKan" && n < first)
                    for (int slot = 0; slot < 3; slot++)
                        if (target.Count(r => r.slot == slot && !r.moving) != 1) return "queued-pon-missing:" + n + ":" + slot;
                if (n < done && kind == "AddedKan" && target.Any(r => r.slot < 3 && r.moving)) return "added-kan-pon-moved:" + n;
                if (n < done && target.Any(r => !r.moving && (kind != "AddedKan" || r.slot == 3))) return "target-static-before-completion:" + n;
                if (n > done && target.Any(r => r.moving)) return "target-not-landed:" + n;
            }
            if (kind != "AddedKan")
            {
                string formationFile = Path.Combine(directory, "formation.csv");
                if (!File.Exists(formationFile)) return "missing-formation";
                string[] formation = File.ReadAllLines(formationFile);
                if (formation.Length < 2 || formation[0].TrimStart('\uFEFF') != "frame,slot,x,y,width,height,end_x,end_y,called_slot") return "bad-formation-header";
                var points = new List<(long frame, int slot, double x, double y, double w, double h, double ex, double ey, int called)>();
                foreach (string line in formation.Skip(1))
                {
                    string[] row = line.Split(',');
                    if (row.Length != 9 || !long.TryParse(row[0], out long f) || !int.TryParse(row[1], out int slot) ||
                        !double.TryParse(row[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double x) ||
                        !double.TryParse(row[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double y) ||
                        !double.TryParse(row[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double w) ||
                        !double.TryParse(row[5], NumberStyles.Float, CultureInfo.InvariantCulture, out double h) ||
                        !double.TryParse(row[6], NumberStyles.Float, CultureInfo.InvariantCulture, out double ex) ||
                        !double.TryParse(row[7], NumberStyles.Float, CultureInfo.InvariantCulture, out double ey) ||
                        !int.TryParse(row[8], out int called) || !frameSet.Contains(f) || slot < 0 || slot >= slots ||
                        double.IsNaN(x + y + w + h + ex + ey) || double.IsInfinity(x + y + w + h + ex + ey) || w <= 0 || h <= 0 ||
                        (kind == "ClosedKan" ? called != -1 : called < 0 || called >= slots) || slot == called) return "bad-formation-row";
                    points.Add((f, slot, x, y, w, h, ex, ey, called));
                    var actual = drawRows.Where(r => r.frame == f && r.seat == screen && r.group == targetGroup && r.slot == slot && r.moving).ToArray();
                    var landing = drawRows.Where(r => r.frame == tail && r.seat == screen && r.group == targetGroup && r.slot == slot && !r.moving).ToArray();
                    if (actual.Length != 1 || landing.Length != 1 || Math.Abs(actual[0].x - x) > .01 || Math.Abs(actual[0].y - y) > .01 ||
                        Math.Abs(landing[0].x - ex) > .05 || Math.Abs(landing[0].y - ey) > .05) return "formation-draw-mismatch:" + f + ":" + slot;
                }
                for (long n = first; n < done; n++)
                {
                    var group = points.Where(p => p.frame == n).ToArray();
                    if (group.Length != (kind == "ClosedKan" ? slots : slots - 1) || group.Select(p => p.slot).Distinct().Count() != group.Length ||
                        group.Select(p => p.called).Distinct().Count() != 1) return "formation-slot-count:" + n;
                    for (int i = 0; i < group.Length; i++) for (int j = i + 1; j < group.Length; j++)
                    {
                        var a = group[i]; var b = group[j];
                        double distance = Math.Sqrt((a.x - b.x) * (a.x - b.x) + (a.y - b.y) * (a.y - b.y));
                        double landing = Math.Sqrt((a.ex - b.ex) * (a.ex - b.ex) + (a.ey - b.ey) * (a.ey - b.ey));
                        double face = Math.Min(Math.Min(a.w, a.h), Math.Min(b.w, b.h));
                        if (distance < .4 * Math.Min(face, landing)) return "formation-overlap:" + n + ":" + a.slot + ":" + b.slot;
                    }
                }
            }
            return "";
        }
        public static uint PngCrc(byte[] bytes)
        {
            uint crc = 0xffffffff;
            foreach (byte value in bytes) crc = (crc >> 8) ^ CrcTable[(crc ^ value) & 255];
            return ~crc;
        }
        private static bool IsDecodablePng(string path, long expectedWidth, long expectedHeight)
        {
            try
            {
                byte[] signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
                using var stream = File.OpenRead(path);
                using var reader = new BinaryReader(stream);
                foreach (byte value in signature) if (reader.ReadByte() != value) return false;
                using var compressed = new MemoryStream();
                bool header = false, data = false, ended = false, idatEnded = false;
                int width = 0, height = 0, channels = 0;
                uint ReadBig() { byte[] b = reader.ReadBytes(4); if (b.Length != 4) throw new EndOfStreamException(); return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3]; }
                while (stream.Position + 12 <= stream.Length)
                {
                    uint length = ReadBig();
                    if (length > 128 * 1024 * 1024 || length + 8L > stream.Length - stream.Position) return false;
                    byte[] chunk = reader.ReadBytes(checked((int)length + 4));
                    if (chunk.Length != length + 4 || PngCrc(chunk) != ReadBig()) return false;
                    string type = System.Text.Encoding.ASCII.GetString(chunk, 0, 4);
                    if (!header && (type != "IHDR" || length != 13)) return false;
                    if (type == "IHDR")
                    {
                        if (header || chunk[12] != 8 || chunk[14] != 0 || chunk[15] != 0 || chunk[16] != 0) return false;
                        width = checked((int)(((uint)chunk[4] << 24) | ((uint)chunk[5] << 16) | ((uint)chunk[6] << 8) | chunk[7]));
                        height = checked((int)(((uint)chunk[8] << 24) | ((uint)chunk[9] << 16) | ((uint)chunk[10] << 8) | chunk[11]));
                        channels = chunk[13] == 0 ? 1 : chunk[13] == 2 ? 3 : chunk[13] == 4 ? 2 : chunk[13] == 6 ? 4 : 0;
                        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || width != expectedWidth || height != expectedHeight || channels == 0) return false;
                        header = true;
                    }
                    else if (type == "IDAT")
                    {
                        if (idatEnded || compressed.Length + length > 256 * 1024 * 1024) return false;
                        compressed.Write(chunk, 4, (int)length); data = true;
                    }
                    else if (type == "IEND")
                    {
                        if (length != 0 || !data || stream.Position != stream.Length) return false;
                        ended = true; break;
                    }
                    else
                    {
                        if (char.IsUpper(type[0]) && type != "PLTE") return false;
                        if (data) idatEnded = true;
                    }
                }
                if (!ended) return false;
                if (compressed.Length < 6) return false;
                byte[] zbytes = compressed.GetBuffer(); int zlength = checked((int)compressed.Length);
                if ((zbytes[0] & 15) != 8 || (zbytes[0] >> 4) > 7 || ((zbytes[0] << 8) + zbytes[1]) % 31 != 0 || (zbytes[1] & 32) != 0) return false;
                uint expectedAdler = ((uint)zbytes[zlength - 4] << 24) | ((uint)zbytes[zlength - 3] << 16) | ((uint)zbytes[zlength - 2] << 8) | zbytes[zlength - 1];
                compressed.Position = 0;
                using var zlib = new ZLibStream(compressed, CompressionMode.Decompress);
                var row = new byte[checked(width * channels + 1)]; var previousRow = new byte[row.Length - 1];
                uint adlerA = 1, adlerB = 0;
                for (int y = 0; y < height; y++)
                {
                    int filled = 0; while (filled < row.Length) { int read = zlib.Read(row, filled, row.Length - filled); if (read == 0) return false; filled += read; }
                    for (int k = 0; k < row.Length; k++)
                    {
                        adlerA += row[k]; adlerB += adlerA;
                        if ((k & 4095) == 4095) { adlerA %= 65521; adlerB %= 65521; }
                    }
                    adlerA %= 65521; adlerB %= 65521;
                    if (row[0] > 4) return false;
                    for (int x = 1; x < row.Length; x++)
                    {
                        int left = x > channels ? row[x - channels] : 0, up = previousRow[x - 1], upLeft = x > channels ? previousRow[x - channels - 1] : 0;
                        int predictor = row[0] == 0 ? 0 : row[0] == 1 ? left : row[0] == 2 ? up : row[0] == 3 ? (left + up) / 2 : Paeth(left, up, upLeft);
                        row[x] = unchecked((byte)(row[x] + predictor));
                    }
                    Buffer.BlockCopy(row, 1, previousRow, 0, previousRow.Length);
                }
                return zlib.ReadByte() == -1 && ((adlerB << 16) | adlerA) == expectedAdler;
            }
            catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is OverflowException || ex is ArgumentException) { return false; }
        }
        private static int Paeth(int left, int up, int upperLeft)
        {
            int p = left + up - upperLeft, a = Math.Abs(p - left), b = Math.Abs(p - up), c = Math.Abs(p - upperLeft);
            return a <= b && a <= c ? left : b <= c ? up : upperLeft;
        }
    }
}
