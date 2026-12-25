using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using Mahjong.Domain;

namespace Mahjong.Ai
{
    public enum EncoderStage { Normal, Riichi, Kan }
    public enum LayoutStatus { LayoutUnverified }

    public sealed class EncoderRowDefinition
    {
        internal EncoderRowDefinition(int row, string semanticId, string axes, string source, string transform, string bounds, string stages, string evidence)
        { Row = row; SemanticId = semanticId; Axes = axes; Source = source; Transform = transform; Bounds = bounds; Stages = stages; Evidence = evidence; }
        public int Row { get; }
        public string SemanticId { get; }
        public string Axes { get; }
        public string Source { get; }
        public string Transform { get; }
        public string Bounds { get; }
        public string Stages { get; }
        public string Evidence { get; }
        public LayoutStatus Status => LayoutStatus.LayoutUnverified;
    }

    internal sealed class LayoutBuilder
    {
        private readonly EncoderRowDefinition?[] rows = new EncoderRowDefinition?[1012];
        internal void Define(int firstRow, int count, string semanticId, string axes, string source, string transform, string bounds, string stages, string evidence)
        {
            if (firstRow < 0 || count <= 0 || firstRow > 1012 - count) throw new ArgumentOutOfRangeException(nameof(firstRow));
            if (string.IsNullOrWhiteSpace(semanticId) || string.IsNullOrWhiteSpace(axes) || string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(transform) || string.IsNullOrWhiteSpace(bounds) || string.IsNullOrWhiteSpace(stages) || string.IsNullOrWhiteSpace(evidence)) throw new ArgumentException("Every layout field is required.");
            for (int i = firstRow; i < firstRow + count; i++)
            {
                if (rows[i] != null) throw new InvalidOperationException("Duplicate layout row " + i);
                rows[i] = new EncoderRowDefinition(i, semanticId + "[" + (i - firstRow) + "]", axes, source, transform, bounds, stages, evidence);
            }
        }
        internal IReadOnlyList<EncoderRowDefinition> Finish()
        {
            var result = new EncoderRowDefinition[1012];
            for (int i = 0; i < result.Length; i++) result[i] = rows[i] ?? throw new InvalidOperationException("Missing layout row " + i);
            return Array.AsReadOnly(result);
        }
    }

    internal sealed class FeatureWriter
    {
        internal bool NativeWindow { get; set; }
        private readonly float[,] values = new float[1012, 34];
        private readonly bool[] touched = new bool[1012];
        internal FeatureWriter(CancellationToken stop) { Stop = stop; }
        internal CancellationToken Stop { get; }
        internal void Set(int row, int column, float value)
        {
            Stop.ThrowIfCancellationRequested();
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new ArgumentException("Non-finite feature.");
            values[row, column] = value; touched[row] = true;
        }
        internal void Broadcast(int row, float value) { for (int i = 0; i < 34; i++) Set(row, i, value); }
        internal void Unavailable(int row) => touched[row] = false;
        internal void MarkRow(int row) { Stop.ThrowIfCancellationRequested(); touched[row] = true; }
        internal float[] ReadRow(int row) { if (!touched[row]) throw new InvalidOperationException("Feature row is not implemented: " + row); var result = new float[34]; for (int i = 0; i < 34; i++) result[i] = values[row, i]; return result; }
        internal bool IsTouched(int row) => touched[row];
        internal void CopyTo(float[] target) => Buffer.BlockCopy(values, 0, target, 0, Buffer.ByteLength(values));
    }

    public sealed partial class EncoderDiagnostic
    {
        private readonly FeatureWriter writer;
        internal EncoderDiagnostic(FeatureWriter writer) { this.writer = writer; }
        public LayoutStatus Status => LayoutStatus.LayoutUnverified;
        public bool WasWritten(int row) => writer.IsTouched(row);
        public IReadOnlyList<float> ReadRow(int row) => Array.AsReadOnly(writer.ReadRow(row));
    }

    public static partial class Local1300V4Encoder
    {
        public const int RowCount = 1012;
        public const int TileCount = 34;
        public const int ActionCount = 46;
        public static LayoutStatus Status => LayoutStatus.LayoutUnverified;
        public static IReadOnlyList<EncoderRowDefinition> Layout { get; } = BuildLayout();
        private static IReadOnlyList<EncoderRowDefinition> BuildLayout()
        {
            var b = new LayoutBuilder();
            b.Define(0, 4, "hand.count", "count layer, model tile", "own hand", "cumulative count >= layer+1", "0 or 1", "all", "synthetic hand perturbation; provisional");
            b.Define(4, 3, "hand.red", "suit, broadcast", "own hand", "red-five present", "0 or 1", "all", "synthetic red perturbation; provisional");
            b.Define(7, 8, "score", "relative seat, transform, broadcast", "public scores", "score/100000 and min(score/30000,1)", "provisional", "all", "synthetic score perturbation; provisional");
            b.Define(15, 4, "rank", "rank, broadcast", "public scores", "own rank one hot, ties by absolute seat", "0 or 1", "all", "synthetic distinct and tied scores; provisional");
            b.Define(19, 4, "round", "round number, broadcast", "round number", "one hot", "0 or 1", "all", "synthetic round perturbation; provisional");
            b.Define(23, 2, "sticks", "honba or riichi, broadcast", "public counters", "min(counter/10,1)", "provisional", "all", "synthetic counter perturbation; provisional");
            b.Define(25, 2, "winds", "round or seat wind, model tile", "round and seat", "one hot", "0 or 1", "all", "synthetic wind perturbation; provisional");
            b.Define(27, 1, "roundProgress", "broadcast", "round wind and number", "(min(wind-1,1)*4+round)/7", "provisional", "all", "synthetic wind and round perturbation; provisional");
            b.Define(28, 4, "dora.count", "count layer, model tile", "public dora indicators", "cumulative count >= layer+1", "0 or 1", "all", "synthetic indicator perturbation; provisional");
            b.Define(32, 3, "dora.red", "suit, broadcast", "public dora indicators", "red-five present", "0 or 1", "all", "provisional");
            DescribeHistory(b); return b.Finish();
        }
        static partial void DescribeHistory(LayoutBuilder layout);
        static partial void WriteHistory(SeatFrame frame, EncoderStage stage, FeatureWriter writer);
        public static EncoderDiagnostic Diagnose(SeatFrame frame, EncoderStage stage, CancellationToken cancellationToken = default)
        {
            return DiagnoseCore(frame, stage, cancellationToken, false);
        }

        private static EncoderDiagnostic DiagnoseCore(SeatFrame frame, EncoderStage stage,
            CancellationToken cancellationToken, bool nativeWindow)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (!Enum.IsDefined(typeof(EncoderStage), stage)) throw new ArgumentOutOfRangeException(nameof(stage));
            cancellationToken.ThrowIfCancellationRequested();
            if (stage != EncoderStage.Normal) MapCandidates(frame.Observation, stage);
            var writer = new FeatureWriter(cancellationToken) { NativeWindow = nativeWindow };
            WriteFront(frame, writer);
            WriteHistory(frame, stage, writer);
            return new EncoderDiagnostic(writer);
        }
        public static void Encode(SeatFrame frame, EncoderStage stage) => throw new InvalidOperationException("LayoutUnverified: inference tensor is unavailable.");
        private static void WriteFront(SeatFrame frame, FeatureWriter writer)
        {
            var o = frame.Observation; var counts = new int[34]; var red = new bool[3];
            foreach (TileId tile in o.MyHandTileIds) { int t = ModelTileMapping.FromTile(tile); counts[t]++; if (tile.IsRedFive) red[t / 9] = true; }
            for (int t = 0; t < 34; t++) for (int layer = 0; layer < 4; layer++) writer.Set(layer, t, counts[t] > layer ? 1 : 0);
            for (int suit = 0; suit < 3; suit++) writer.Broadcast(4 + suit, red[suit] ? 1 : 0);
            for (int relative = 0; relative < 4; relative++)
            {
                float score = o.Scores[(o.Seat + relative) % 4]; writer.Broadcast(7 + relative * 2, Math.Max(0, Math.Min(score / 100000f, 1))); writer.Broadcast(8 + relative * 2, Math.Max(0, Math.Min(score / 30000f, 1)));
            }
            int rank = 0;
            for (int seat = 0; seat < 4; seat++) if (o.Scores[seat] > o.Scores[o.Seat] || (o.Scores[seat] == o.Scores[o.Seat] && seat < o.Seat)) rank++;
            for (int i = 0; i < 4; i++) { writer.Broadcast(15 + i, rank == i ? 1 : 0); writer.Broadcast(19 + i, o.RoundNumber == i ? 1 : 0); }
            writer.Broadcast(23, Math.Min(o.HonbaSticks / 10f, 1)); writer.Broadcast(24, Math.Min(o.RiichiSticks / 10f, 1));
            writer.MarkRow(25); writer.MarkRow(26); writer.Set(25, 26 + o.RoundWind, 1); writer.Set(26, 27 + ModelTileMapping.RelativeSeat(o.DealerSeat, o.Seat), 1);
            writer.Broadcast(27, (Math.Min(o.RoundWind - 1, 1) * 4 + o.RoundNumber) / 7f);
            var indicators = new int[34]; var redIndicators = new bool[3];
            foreach (TileId tile in o.VisibleDoraIndicators) { int t = ModelTileMapping.FromTile(tile); indicators[t]++; if (tile.IsRedFive) redIndicators[t / 9] = true; }
            for (int t = 0; t < 34; t++) for (int layer = 0; layer < 4; layer++) writer.Set(28 + layer, t, indicators[t] > layer ? 1 : 0);
            for (int suit = 0; suit < 3; suit++) writer.Broadcast(32 + suit, redIndicators[suit] ? 1 : 0);
        }
    }
}
