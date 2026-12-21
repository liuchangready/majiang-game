#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace Mahjong.Unity.Tests.PlayMode
{
    // Test-only audit of actual emitted tile panels; no hidden hand information is accepted.
    internal readonly struct V3ClaimDraw
    {
        public V3ClaimDraw(uint? entity, int seat, int group, bool moving, ulong sequence, uint ordinal, float x, float y, int slot = -1)
        { Entity = entity; Seat = seat; Group = group; Moving = moving; Sequence = sequence; Ordinal = ordinal; X = x; Y = y; Slot = slot; }
        public uint? Entity { get; }
        public int Seat { get; }
        public int Group { get; }
        public bool Moving { get; }
        public ulong Sequence { get; }
        public uint Ordinal { get; }
        public float X { get; }
        public float Y { get; }
        public int Slot { get; }
    }
    internal sealed class V3ClaimFrame
    {
        public V3ClaimFrame(int number, IReadOnlyList<V3ClaimDraw> draws) { Number = number; Draws = draws; }
        public int Number { get; }
        public IReadOnlyList<V3ClaimDraw> Draws { get; }
    }
    internal readonly struct V3AnonymousMotionSample
    {
        public V3AnonymousMotionSample(int frame, int slot, float x, float y)
        { Frame = frame; Slot = slot; X = x; Y = y; }
        public int Frame { get; }
        public int Slot { get; }
        public float X { get; }
        public float Y { get; }
    }
    internal static class V3ClaimFrameAudit
    {
        public static bool FindAnonymousMovement(IReadOnlyList<V3AnonymousMotionSample> samples, float threshold,
            out int first, out int second)
        {
            first = second = -1;
            float best = threshold * threshold;
            for (int i = 0; i < samples.Count; i++)
                for (int j = i + 1; j < samples.Count; j++)
                {
                    var a = samples[i]; var b = samples[j];
                    if (a.Slot < 0 || a.Slot >= 4 || a.Slot != b.Slot || a.Frame >= b.Frame) continue;
                    float dx = a.X - b.X, dy = a.Y - b.Y;
                    float distance = dx * dx + dy * dy;
                    if (distance > best) { best = distance; first = i; second = j; }
                }
            return first >= 0;
        }
        public static string? Check(IReadOnlyList<V3ClaimFrame> frames, uint entity, int source, int caller,
            int group, ulong sequence, uint ordinal, int first, int last, float minimumMovement, float maximumHandoff)
        {
            V3ClaimDraw? previous = null, firstMoving = null;
            float maximumMovement = 0;
            bool seen = false, transferred = false, landed = false;
            for (int i = 0; i < frames.Count; i++)
            {
                V3ClaimFrame frame = frames[i];
                if (i > 0 && frame.Number != frames[i - 1].Number + 1) return "frame-gap";
                var copies = frame.Draws.Where(d => d.Entity == entity).ToArray();
                if (frame.Number < first)
                {
                    if (copies.Length > 1) return "duplicate-before";
                    if (copies.Length == 0) { if (seen) return "missing-before"; continue; }
                    V3ClaimDraw before = copies[0];
                    if (before.Seat != source || before.Group >= 0) return "target-before-confirmation";
                    seen = true;
                    previous = before;
                    continue;
                }
                if (copies.Length != 1) return copies.Length == 0 ? "missing" : "duplicate";
                V3ClaimDraw draw = copies[0];
                bool sourceDraw = draw.Seat == source && draw.Group < 0;
                bool targetDraw = draw.Seat == caller && draw.Group == group;
                if (!sourceDraw && !targetDraw) return "wrong-owner";
                if (targetDraw && draw.Moving && (draw.Sequence != sequence || draw.Ordinal != ordinal)) return "wrong-event";
                if (sourceDraw && transferred) return "returned-to-source";
                if (targetDraw && draw.Moving && landed) return "resumed-after-landing";
                if (targetDraw) transferred = true;
                if (targetDraw && !draw.Moving && frame.Number < last - 1) return "target-too-early";
                if (targetDraw && !draw.Moving) landed = true;
                if (frame.Number >= last && (!targetDraw || draw.Moving)) return "not-landed";
                if (previous.HasValue && (previous.Value.Seat != draw.Seat || previous.Value.Group != draw.Group || previous.Value.Moving != draw.Moving))
                {
                    float dx = previous.Value.X - draw.X, dy = previous.Value.Y - draw.Y;
                    if (dx * dx + dy * dy > maximumHandoff * maximumHandoff) return "handoff-jump";
                }
                if (targetDraw && draw.Moving)
                {
                    if (!firstMoving.HasValue) firstMoving = draw;
                    float dx = firstMoving.Value.X - draw.X, dy = firstMoving.Value.Y - draw.Y;
                    maximumMovement = Math.Max(maximumMovement, (float)Math.Sqrt(dx * dx + dy * dy));
                }
                previous = draw;
            }
            if (frames.Count == 0 || frames[0].Number > first || frames[frames.Count - 1].Number < last) return "uncovered";
            return maximumMovement >= minimumMovement ? null : "called-tile-not-moving";
        }
    }
}
