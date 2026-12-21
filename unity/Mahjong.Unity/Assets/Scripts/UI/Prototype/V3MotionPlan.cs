using System;
using System.Collections.Generic;

namespace Mahjong.Unity.UI.Prototype
{
    public enum V3MotionMode { Normal, Reduced, Off }
    public enum V3MotionKind { Discard, Draw, RinshanDraw, Chi, Pon, Kan, Riichi, Ron, Tsumo, HandReorder, BeamIn, BeamOut, SleeveDraw, SleeveRinshan }

    public static class V3ConfirmedQueueAdmission
    {
        public static bool MustWait(bool active, bool doraActive, int pendingCount) => active || doraActive || pendingCount > 0;
        public static int Compare(ulong leftSeq, uint leftOrdinal, ulong rightSeq, uint rightOrdinal)
        {
            int sequence = leftSeq.CompareTo(rightSeq);
            return sequence != 0 ? sequence : leftOrdinal.CompareTo(rightOrdinal);
        }
    }
    public static class V3ConfirmedDoraVisibility
    {
        public static bool IsVisible(int index, int flipIndex, long flipElapsed, int firstPending)
            => (firstPending < 0 || index < firstPending) &&
               (flipIndex < 0 || index < flipIndex || (index == flipIndex && flipElapsed >= 80));
    }
    public readonly struct V3ConfirmedClaim
    {
        public V3ConfirmedClaim(uint tileId, ulong sequence, uint ordinal)
        { TileId = tileId; Sequence = sequence; Ordinal = ordinal; }
        public uint TileId { get; }
        public ulong Sequence { get; }
        public uint Ordinal { get; }
    }
    public static class V3ConfirmedClaims
    {
        public static HashSet<(ulong sequence, uint ordinal)> Rejected(IReadOnlyList<V3ConfirmedClaim> claims)
        {
            if (claims == null) throw new ArgumentNullException(nameof(claims));
            var seen = new HashSet<uint>(); var duplicates = new HashSet<uint>();
            foreach (var claim in claims) if (!seen.Add(claim.TileId)) duplicates.Add(claim.TileId);
            var result = new HashSet<(ulong, uint)>();
            foreach (var claim in claims) if (duplicates.Contains(claim.TileId)) result.Add((claim.Sequence, claim.Ordinal));
            return result;
        }
        public static bool IsConsequence(ulong causeSequence, uint causeOrdinal, ulong causeCommand,
            ulong sequence, uint ordinal, ulong command) => causeCommand != 0 && causeCommand == command &&
            V3ConfirmedQueueAdmission.Compare(causeSequence, causeOrdinal, sequence, ordinal) < 0;
    }

    public enum V3ConfirmedActionKind { PublicCall, ClosedKan, OpponentAddedKan, OwnCall, OwnAddedKan, Dora, OwnDraw, OpponentDiscard, OwnDiscard }
    public readonly struct V3ConfirmedAction
    {
        public V3ConfirmedAction(V3ConfirmedActionKind kind, ulong sequence, uint ordinal, int seat, int target, int index)
        { Kind = kind; Sequence = sequence; Ordinal = ordinal; Seat = seat; Target = target; Index = index; }
        public V3ConfirmedActionKind Kind { get; }
        public ulong Sequence { get; }
        public uint Ordinal { get; }
        public int Seat { get; }
        public int Target { get; }
        public int Index { get; }
    }
    public static class V3ConfirmedTimeline
    {
        public static IReadOnlyList<V3ConfirmedAction> Order(IReadOnlyList<V3ConfirmedAction> input)
        {
            if (input == null) throw new ArgumentNullException(nameof(input));
            var conflicts = new HashSet<(V3ConfirmedActionKind kind, int seat, int target)>();
            var targets = new HashSet<(V3ConfirmedActionKind kind, int seat, int target)>();
            var coordinates = new HashSet<(ulong sequence, uint ordinal)>();
            var repeatedCoordinates = new HashSet<(ulong sequence, uint ordinal)>();
            foreach (var item in input)
            {
                if (!coordinates.Add((item.Sequence, item.Ordinal))) repeatedCoordinates.Add((item.Sequence, item.Ordinal));
                if (item.Kind == V3ConfirmedActionKind.OpponentAddedKan || item.Kind == V3ConfirmedActionKind.OwnAddedKan)
                    if (!targets.Add((item.Kind, item.Seat, item.Target))) conflicts.Add((item.Kind, item.Seat, item.Target));
            }
            var result = new List<V3ConfirmedAction>();
            foreach (var item in input)
                if (item.Sequence != 0 && !repeatedCoordinates.Contains((item.Sequence, item.Ordinal)) && !conflicts.Contains((item.Kind, item.Seat, item.Target))) result.Add(item);
            result.Sort((a, b) => V3ConfirmedQueueAdmission.Compare(a.Sequence, a.Ordinal, b.Sequence, b.Ordinal));
            return result;
        }
    }

    /// <summary>
    /// Stateless timing for an already authorized opening. It contains no tiles,
    /// game commands or authorization; the caller must supply a verified dealer and
    /// discard the presentation as soon as a decision takes priority.
    /// </summary>
    public static class V3OpeningTiming
    {
        public const long DurationMilliseconds = 700;

        public static int VisibleCount(int screenSeat, int dealerScreenSeat, long elapsedMilliseconds)
        {
            if (screenSeat < 0 || screenSeat > 3) throw new ArgumentOutOfRangeException(nameof(screenSeat));
            if (dealerScreenSeat < 0 || dealerScreenSeat > 3) throw new ArgumentOutOfRangeException(nameof(dealerScreenSeat));
            int count = elapsedMilliseconds < 160 ? 0 : elapsedMilliseconds < 240 ? 4 :
                elapsedMilliseconds < 320 ? 8 : elapsedMilliseconds < 400 ? 12 : 13;
            return count == 13 && screenSeat == dealerScreenSeat && elapsedMilliseconds >= 480 ? 14 : count;
        }

        public static float DealOffset(int slot, long elapsedMilliseconds)
        {
            if (slot < 0 || slot > 13) throw new ArgumentOutOfRangeException(nameof(slot));
            long start = slot < 4 ? 160 : slot < 8 ? 240 : slot < 12 ? 320 : slot == 12 ? 400 : 480;
            long duration = slot == 13 ? 85 : 75;
            if (elapsedMilliseconds <= start) return 32f;
            if (elapsedMilliseconds >= start + duration) return 0f;
            float t = (float)(elapsedMilliseconds - start) / duration;
            t = t * t * (3f - 2f * t);
            return 32f * (1f - t);
        }

        public static bool IndicatorFaceVisible(long elapsedMilliseconds) => elapsedMilliseconds >= 560;
        public static bool IsComplete(long elapsedMilliseconds) => elapsedMilliseconds >= DurationMilliseconds;
    }

    /// <summary>A public anonymous tile back; deliberately contains no hidden entity or face.</summary>
    /// <summary>Four anonymous backs for a confirmed public concealed-kan placeholder.</summary>
    public sealed class V3AnonymousKanMotion
    {
        public V3AnonymousKanMotion(int screenSeat, int group, ulong sequence, uint ordinal,
            V3MotionPose[] starts, V3MotionPose[] ends, long startedMilliseconds, long durationMilliseconds)
        {
            if (starts == null) throw new ArgumentNullException(nameof(starts));
            if (ends == null) throw new ArgumentNullException(nameof(ends));
            if (screenSeat < 1 || screenSeat > 3 || group < 0 || sequence == 0 || starts.Length != 4 || ends.Length != 4 ||
                startedMilliseconds < 0 || durationMilliseconds <= 0)
                throw new ArgumentOutOfRangeException();
            ScreenSeat = screenSeat; Group = group; Sequence = sequence; Ordinal = ordinal;
            Starts = (V3MotionPose[])starts.Clone(); Ends = (V3MotionPose[])ends.Clone();
            StartedMilliseconds = startedMilliseconds; DurationMilliseconds = durationMilliseconds;
        }
        public int ScreenSeat { get; }
        public int Group { get; }
        public ulong Sequence { get; }
        public uint Ordinal { get; }
        private V3MotionPose[] Starts { get; }
        private V3MotionPose[] Ends { get; }
        public long StartedMilliseconds { get; }
        public long DurationMilliseconds { get; }
        public bool Active(long now) => now < StartedMilliseconds || now - StartedMilliseconds < DurationMilliseconds;
        public V3MotionPose Sample(int index, long now)
        {
            float t = now <= StartedMilliseconds ? 0f : now - StartedMilliseconds >= DurationMilliseconds ? 1f :
                (float)(now - StartedMilliseconds) / DurationMilliseconds;
            return V3MotionPose.Lerp(Starts[index], Ends[index], t * t * (3f - 2f * t));
        }
    }

    public sealed class V3PublicDrawMotion
    {
        public V3PublicDrawMotion(int screenSeat, V3MotionPose start, V3MotionPose end, long startedMilliseconds, long durationMilliseconds)
        {
            if (screenSeat < 1 || screenSeat > 3 || startedMilliseconds < 0 || durationMilliseconds <= 0)
                throw new ArgumentOutOfRangeException();
            ScreenSeat = screenSeat; Start = start; End = end;
            StartedMilliseconds = startedMilliseconds; DurationMilliseconds = durationMilliseconds;
        }
        public int ScreenSeat { get; }
        public V3MotionPose Start { get; }
        public V3MotionPose End { get; }
        public long StartedMilliseconds { get; }
        public long DurationMilliseconds { get; }
        public bool Active(long now) => now < StartedMilliseconds || now - StartedMilliseconds < DurationMilliseconds;
        public V3MotionPose Sample(long now)
        {
            float t = now <= StartedMilliseconds ? 0f : now - StartedMilliseconds >= DurationMilliseconds ? 1f :
                (float)(now - StartedMilliseconds) / DurationMilliseconds;
            return V3MotionPose.Lerp(Start, End, t * t * (3f - 2f * t));
        }
    }

    public static class V3PublicCallFormation
    {
        public static V3MotionPose[] Starts(IReadOnlyList<V3MotionPose> ends, int excluded, int screenSeat, V3MotionPoint anchor, float width, float height)
        {
            if (ends == null) throw new ArgumentNullException(nameof(ends));
            if (screenSeat < 1 || screenSeat > 3 || width <= 0 || height <= 0 || excluded < -1 || excluded >= ends.Count)
                throw new ArgumentOutOfRangeException();
            float minX = float.PositiveInfinity, minY = float.PositiveInfinity, maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
            for (int i = 0; i < ends.Count; i++)
            {
                if (i == excluded) continue;
                var p = ends[i];
                foreach (var point in new[] { p.A, p.B, p.C, p.D, p.TopA, p.TopB, p.BottomC, p.BottomD, p.DepthA, p.DepthB })
                { minX = Math.Min(minX, point.X); maxX = Math.Max(maxX, point.X); minY = Math.Min(minY, point.Y); maxY = Math.Max(maxY, point.Y); }
            }
            var result = new V3MotionPose[ends.Count];
            if (float.IsPositiveInfinity(minX)) return result;
            // A single translation preserves the actual target arrangement and its
            // perspective. Clamp the union, never individual tiles, at the table edge.
            float dx = Math.Max(-minX, Math.Min(width - maxX, anchor.X - (minX + maxX) * .5f));
            float dy = Math.Max(-minY, Math.Min(height - maxY, anchor.Y - (minY + maxY) * .5f));
            for (int i = 0; i < ends.Count; i++)
            {
                var p = ends[i];
                if (i == excluded) { result[i] = p; continue; }
                V3MotionPoint Move(V3MotionPoint v) => new V3MotionPoint(v.X + dx, v.Y + dy);
                result[i] = new V3MotionPose(Move(p.A), Move(p.B), Move(p.C), Move(p.D), Move(p.TopA), Move(p.TopB), Move(p.BottomC), Move(p.BottomD), Move(p.DepthA), Move(p.DepthB));
            }
            return result;
        }
    }

    /// <summary>Retargetable local selection offsets in design units; no game state is stored.</summary>
    public sealed class V3SelectionMotion
    {
        private readonly float[] _from = new float[14];
        private readonly float[] _to = new float[14];
        private long _start;
        private long _duration;
        public bool Active(long now) => _duration > 0 && now >= _start && now - _start < _duration;
        public float Lift(int slot, long now)
        {
            if (slot < 0 || slot >= _to.Length) return 0f;
            if (_duration <= 0 || now >= _start + _duration) return _to[slot];
            if (now <= _start) return _from[slot];
            float t = (float)(now - _start) / _duration;
            t = t * t * (3f - 2f * t);
            return _from[slot] + (_to[slot] - _from[slot]) * t;
        }
        public void Retarget(int selected, float height, long now, long duration)
        {
            if (height < 0 || duration < 0) throw new ArgumentOutOfRangeException();
            for (int i = 0; i < _to.Length; i++) _from[i] = Lift(i, now);
            for (int i = 0; i < _to.Length; i++) _to[i] = i == selected ? height : 0f;
            _start = now; _duration = duration;
        }
        public void Clear()
        {
            Array.Clear(_from, 0, _from.Length); Array.Clear(_to, 0, _to.Length);
            _start = 0; _duration = 0;
        }
    }

    /// <summary>
    /// Pairs the visible physical entities on either side of an already confirmed
    /// own discard. Slot lists are in display order and include the drawn tile,
    /// if present. This does not establish authorization or confirm an event.
    /// </summary>
    public static class V3HandTransition
    {
        /// <summary>
        /// Pairs an already authorized, confirmed exchange using physical IDs.
        /// This only checks conservation and display slots; callers must verify
        /// the receipt, offer, candidate, binding and both actual wall slots.
        /// </summary>
        public static bool TryPairExchange(IReadOnlyList<uint> before, IReadOnlyList<uint> after,
            uint outgoing, uint incoming, out int outgoingSlot, out int incomingSlot, out int[] remainingSources)
        {
            outgoingSlot = -1; incomingSlot = -1; remainingSources = Array.Empty<int>();
            if (before == null || after == null || before.Count != after.Count ||
                outgoing > 135 || incoming > 135 || outgoing == incoming) return false;
            var slots = new Dictionary<uint, int>();
            for (int i = 0; i < before.Count; i++)
            {
                uint id = before[i];
                if (id > 135 || id == incoming || slots.ContainsKey(id)) return false;
                slots.Add(id, i);
            }
            if (!slots.TryGetValue(outgoing, out int removed)) return false;
            slots.Remove(outgoing);
            int added = -1;
            var remaining = new int[after.Count];
            for (int i = 0; i < after.Count; i++)
            {
                uint id = after[i];
                if (id == incoming)
                {
                    if (added >= 0) return false;
                    added = i; remaining[i] = -1;
                }
                else
                {
                    if (!slots.TryGetValue(id, out int source)) return false;
                    remaining[i] = source; slots.Remove(id);
                }
            }
            if (added < 0 || slots.Count != 0) return false;
            outgoingSlot = removed; incomingSlot = added; remainingSources = remaining;
            return true;
        }

        public static bool TryPairClosedKan(IReadOnlyList<uint> before, IReadOnlyList<uint> after,
            IReadOnlyList<uint> group, out int[] groupSources, out int[] remainingSources)
        {
            groupSources = Array.Empty<int>(); remainingSources = Array.Empty<int>();
            if (before == null || after == null || group == null || group.Count != 4 || before.Count != after.Count + 4) return false;
            var slots = new Dictionary<uint, int>();
            for (int i = 0; i < before.Count; i++)
            {
                uint id = before[i];
                if (id > 135 || slots.ContainsKey(id)) return false;
                slots.Add(id, i);
            }
            var sources = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (!slots.TryGetValue(group[i], out int slot)) return false;
                sources[i] = slot; slots.Remove(group[i]);
            }
            var remaining = new int[after.Count];
            for (int i = 0; i < after.Count; i++)
            {
                if (!slots.TryGetValue(after[i], out int slot)) return false;
                remaining[i] = slot; slots.Remove(after[i]);
            }
            if (slots.Count != 0) return false;
            groupSources = sources; remainingSources = remaining; return true;
        }

        /// <summary>
        /// Pairs a confirmed open call by physical identity. Group order is the
        /// already resolved display order; -1 denotes the called river tile.
        /// This does not authorize a call or infer an opponent's concealed slots.
        /// </summary>
        public static bool TryPairOpenCall(IReadOnlyList<uint> before, IReadOnlyList<uint> after,
            IReadOnlyList<uint> group, uint called, out int[] groupSources, out int[] remainingSources)
        {
            groupSources = Array.Empty<int>();
            remainingSources = Array.Empty<int>();
            if (before == null || after == null || group == null || called > 135 ||
                (group.Count != 3 && group.Count != 4) || before.Count != after.Count + group.Count - 1)
                return false;

            var slots = new Dictionary<uint, int>();
            for (int i = 0; i < before.Count; i++)
            {
                uint id = before[i];
                if (id > 135 || id == called || slots.ContainsKey(id)) return false;
                slots.Add(id, i);
            }
            var sources = new int[group.Count];
            bool foundCalled = false;
            for (int i = 0; i < group.Count; i++)
            {
                uint id = group[i];
                if (id == called)
                {
                    if (foundCalled) return false;
                    foundCalled = true;
                    sources[i] = -1;
                }
                else
                {
                    if (!slots.TryGetValue(id, out int slot)) return false;
                    sources[i] = slot;
                    slots.Remove(id);
                }
            }
            if (!foundCalled) return false;
            var remaining = new int[after.Count];
            for (int i = 0; i < after.Count; i++)
            {
                if (!slots.TryGetValue(after[i], out int slot)) return false;
                remaining[i] = slot;
                slots.Remove(after[i]);
            }
            if (slots.Count != 0) return false;
            groupSources = sources;
            remainingSources = remaining;
            return true;
        }

        public static bool TryPair(IReadOnlyList<uint> before, IReadOnlyList<uint> after,
            uint discarded, out int discardedSlot, out int[] previousSlots)
        {
            discardedSlot = -1;
            previousSlots = Array.Empty<int>();
            if (before == null || after == null || discarded > 135 || before.Count != after.Count + 1)
                return false;

            var slots = new Dictionary<uint, int>();
            for (int i = 0; i < before.Count; i++)
            {
                uint tile = before[i];
                if (tile > 135 || slots.ContainsKey(tile)) return false;
                slots.Add(tile, i);
            }
            if (!slots.TryGetValue(discarded, out int removed)) return false;
            slots.Remove(discarded);

            var paired = new int[after.Count];
            for (int i = 0; i < after.Count; i++)
            {
                uint tile = after[i];
                if (!slots.TryGetValue(tile, out int source)) return false;
                paired[i] = source;
                slots.Remove(tile);
            }
            if (slots.Count != 0) return false;
            discardedSlot = removed;
            previousSlots = paired;
            return true;
        }
    }
    public static class V3MotionContour
    {
        public static bool Visible(V3MotionPoint a, V3MotionPoint b, V3MotionPoint depthA, bool exposed)
        {
            return exposed && (b.X - a.X) * (depthA.Y - a.Y) - (b.Y - a.Y) * (depthA.X - a.X) < 0f;
        }
        public static bool ExposedRiverEdge(int edge, int index, int count)
        {
            if (edge < 0 || edge > 3 || index < 0 || index >= count) return false;
            if (edge == 1) return index % 6 == 5 || index == count - 1;
            if (edge == 3) return index % 6 == 0;
            return true;
        }
    }
    /// <summary>A point in the renderer's design space, supplied by its existing slot geometry.</summary>
    public readonly struct V3MotionPoint
    {
        public V3MotionPoint(float x, float y) { X = x; Y = y; }
        public float X { get; }
        public float Y { get; }
        internal static V3MotionPoint Lerp(V3MotionPoint a, V3MotionPoint b, float t) =>
            new V3MotionPoint(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
    }

    /// <summary>Four corresponding face corners. The renderer owns projection and thickness.</summary>
    public readonly struct V3MotionPose
    {
        public V3MotionPose(V3MotionPoint a, V3MotionPoint b, V3MotionPoint c, V3MotionPoint d)
            : this(a, b, c, d, a, b, c, d) { }
        public V3MotionPose(V3MotionPoint a, V3MotionPoint b, V3MotionPoint c, V3MotionPoint d,
            V3MotionPoint topA, V3MotionPoint topB, V3MotionPoint bottomC, V3MotionPoint bottomD)
            : this(a, b, c, d, topA, topB, bottomC, bottomD, a, b) { }
        public V3MotionPose(V3MotionPoint a, V3MotionPoint b, V3MotionPoint c, V3MotionPoint d,
            V3MotionPoint topA, V3MotionPoint topB, V3MotionPoint bottomC, V3MotionPoint bottomD,
            V3MotionPoint depthA, V3MotionPoint depthB)
        { A = a; B = b; C = c; D = d; TopA = topA; TopB = topB; BottomC = bottomC; BottomD = bottomD; DepthA = depthA; DepthB = depthB; }
        public V3MotionPoint A { get; }
        public V3MotionPoint B { get; }
        public V3MotionPoint C { get; }
        public V3MotionPoint D { get; }
        public V3MotionPoint TopA { get; }
        public V3MotionPoint TopB { get; }
        public V3MotionPoint BottomC { get; }
        public V3MotionPoint BottomD { get; }
        public V3MotionPoint DepthA { get; }
        public V3MotionPoint DepthB { get; }
        internal static V3MotionPose Lerp(V3MotionPose a, V3MotionPose b, float t) =>
            new V3MotionPose(V3MotionPoint.Lerp(a.A, b.A, t), V3MotionPoint.Lerp(a.B, b.B, t),
                V3MotionPoint.Lerp(a.C, b.C, t), V3MotionPoint.Lerp(a.D, b.D, t),
                V3MotionPoint.Lerp(a.TopA, b.TopA, t), V3MotionPoint.Lerp(a.TopB, b.TopB, t),
                V3MotionPoint.Lerp(a.BottomC, b.BottomC, t), V3MotionPoint.Lerp(a.BottomD, b.BottomD, t),
                V3MotionPoint.Lerp(a.DepthA, b.DepthA, t), V3MotionPoint.Lerp(a.DepthB, b.DepthB, t));

        // Interpolate in a common rotating frame. Direct corner interpolation can
        // collapse a face when the source and target have opposite orientations.
        internal static V3MotionPose LerpRotating(V3MotionPose a, V3MotionPose b, float t)
        {
            float ax = (a.A.X + a.B.X + a.C.X + a.D.X) * .25f, ay = (a.A.Y + a.B.Y + a.C.Y + a.D.Y) * .25f;
            float bx = (b.A.X + b.B.X + b.C.X + b.D.X) * .25f, by = (b.A.Y + b.B.Y + b.C.Y + b.D.Y) * .25f;
            double startAngle = Math.Atan2(a.B.Y - a.A.Y, a.B.X - a.A.X);
            double endAngle = Math.Atan2(b.B.Y - b.A.Y, b.B.X - b.A.X);
            double angle = endAngle - startAngle;
            while (angle > Math.PI) angle -= 2 * Math.PI;
            while (angle < -Math.PI) angle += 2 * Math.PI;
            float c1 = (float)Math.Cos(angle * t), s1 = (float)Math.Sin(angle * t);
            float c2 = (float)Math.Cos(angle * (t - 1)), s2 = (float)Math.Sin(angle * (t - 1));
            float cx = ax + (bx - ax) * t, cy = ay + (by - ay) * t;
            V3MotionPoint Point(V3MotionPoint x, V3MotionPoint y)
            {
                float x1 = x.X - ax, y1 = x.Y - ay, x2 = y.X - bx, y2 = y.Y - by;
                return new V3MotionPoint(cx + (x1 * c1 - y1 * s1) * (1 - t) + (x2 * c2 - y2 * s2) * t,
                    cy + (x1 * s1 + y1 * c1) * (1 - t) + (x2 * s2 + y2 * c2) * t);
            }
            return new V3MotionPose(Point(a.A, b.A), Point(a.B, b.B), Point(a.C, b.C), Point(a.D, b.D),
                Point(a.TopA, b.TopA), Point(a.TopB, b.TopB), Point(a.BottomC, b.BottomC), Point(a.BottomD, b.BottomD),
                Point(a.DepthA, b.DepthA), Point(a.DepthB, b.DepthB));
        }
    }

    /// <summary>
    /// Immutable sampled movement, constructed only after the caller has accepted and
    /// authorized the corresponding event and resolved both actual display slots.
    /// It contains no game state, clock, queue or face lookup.
    /// </summary>
    public sealed class V3MotionPlan
    {
        public V3MotionPlan(uint tileId, int screenSeat, ulong eventSeq, uint eventOrdinal,
            V3MotionPose start, V3MotionPose end, long durationMilliseconds = 180,
            int riverIndex = 0, int face = 0, bool marked = false, V3MotionKind kind = V3MotionKind.Discard,
            bool? endMarked = null, bool startDisabled = false, int meldGroup = -1, int meldSlot = -1, bool endSideways = false,
            int? endFace = null)
        {
            if (tileId > 135) throw new ArgumentOutOfRangeException(nameof(tileId));
            if (screenSeat < 0 || screenSeat > 3) throw new ArgumentOutOfRangeException(nameof(screenSeat));
            if (eventSeq == 0) throw new ArgumentOutOfRangeException(nameof(eventSeq));
            if (durationMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
            if (riverIndex < 0) throw new ArgumentOutOfRangeException(nameof(riverIndex));
            if (face < (kind == V3MotionKind.BeamIn ? -1 : 0) || face > 36) throw new ArgumentOutOfRangeException(nameof(face));
            if (endFace.HasValue && (endFace.Value < -1 || endFace.Value > 36)) throw new ArgumentOutOfRangeException(nameof(endFace));
            if (kind < V3MotionKind.Discard || kind > V3MotionKind.SleeveRinshan) throw new ArgumentOutOfRangeException(nameof(kind));
            TileId = tileId; ScreenSeat = screenSeat; EventSeq = eventSeq; EventOrdinal = eventOrdinal;
            Start = start; End = end; DurationMilliseconds = durationMilliseconds;
            RiverIndex = riverIndex; Face = face; Marked = marked; EndMarked = endMarked ?? marked;
            Kind = kind;
            StartDisabled = startDisabled;
            MeldGroup = meldGroup; MeldSlot = meldSlot;
            EndSideways = endSideways;
            EndFace = endFace ?? face;
        }

        public uint TileId { get; }
        public int ScreenSeat { get; }
        public ulong EventSeq { get; }
        public uint EventOrdinal { get; }
        public V3MotionPose Start { get; }
        public V3MotionPose End { get; }
        public long DurationMilliseconds { get; }
        public int RiverIndex { get; }
        public int Face { get; }
        public bool Marked { get; }
        public bool EndMarked { get; }
        public V3MotionKind Kind { get; }
        public bool StartDisabled { get; }
        public int MeldGroup { get; }
        public int MeldSlot { get; }
        public bool EndSideways { get; }
        public int EndFace { get; }
        public float GlyphTurn(float progress)
        {
            float t = Math.Max(0f, Math.Min(1f, (progress - .35f) / .65f));
            return t * t * (3f - 2f * t);
        }

        public float StartMarkOpacity(float progress) => Marked && EndMarked ? 1f - Math.Max(0f, Math.Min(1f, progress)) : 0f;
        public float EndMarkOpacity(float progress) => EndMarked ? Math.Max(0f, Math.Min(1f, progress)) : 0f;

        /// <summary>At or beyond the endpoint the static layer owns the tile again.</summary>
        public V3MotionSample Sample(long elapsedMilliseconds)
        {
            if (elapsedMilliseconds <= 0) return new V3MotionSample(Start, 0f, true);
            if (elapsedMilliseconds >= DurationMilliseconds) return new V3MotionSample(End, 1f, false);
            long delay = Kind == V3MotionKind.HandReorder && DurationMilliseconds > 80 ? 80 : 0;
            float t = elapsedMilliseconds <= delay ? 0f : (float)((double)(elapsedMilliseconds - delay) / (DurationMilliseconds - delay));
            float eased = t * t * (3f - 2f * t);
            bool publicCall = ScreenSeat > 0 && MeldGroup >= 0 && (Kind == V3MotionKind.Chi || Kind == V3MotionKind.Pon || Kind == V3MotionKind.Kan);
            V3MotionPose pose = publicCall ? V3MotionPose.LerpRotating(Start, End, eased) : V3MotionPose.Lerp(Start, End, eased);
            if (publicCall)
            {
                // A small inward arc keeps edge-adjacent calls legible without
                // assuming a concealed hand slot or moving outside the table.
                var points = new[] { pose.A, pose.B, pose.C, pose.D, pose.TopA, pose.TopB, pose.BottomC, pose.BottomD, pose.DepthA, pose.DepthB };
                float minX = float.PositiveInfinity, maxX = float.NegativeInfinity, minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
                foreach (var p in points) { minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X); minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y); }
                float vx = 540f - (minX + maxX) * .5f, vy = 300f - (minY + maxY) * .5f;
                float length = (float)Math.Sqrt(vx * vx + vy * vy);
                float amplitude = (float)Math.Sin(Math.PI * t) * 12f;
                float dx = length > 1f ? vx / length * amplitude : 0f, dy = length > 1f ? vy / length * amplitude : 0f;
                if (minX >= 0f && maxX <= 1080f && minY >= 0f && maxY <= 600f)
                {
                    dx = Math.Max(-minX, Math.Min(1080f - maxX, dx));
                    dy = Math.Max(-minY, Math.Min(600f - maxY, dy));
                    V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X + dx, p.Y + dy);
                    pose = new V3MotionPose(Shift(pose.A), Shift(pose.B), Shift(pose.C), Shift(pose.D),
                        Shift(pose.TopA), Shift(pose.TopB), Shift(pose.BottomC), Shift(pose.BottomD), Shift(pose.DepthA), Shift(pose.DepthB));
                }
            }
            else if (Kind == V3MotionKind.BeamIn || Kind == V3MotionKind.BeamOut)
            {
                float arc = (float)Math.Sin(Math.PI * t) * (Kind == V3MotionKind.BeamIn ? -18f : 18f);
                V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X, p.Y + arc);
                pose = new V3MotionPose(Shift(pose.A), Shift(pose.B), Shift(pose.C), Shift(pose.D),
                    Shift(pose.TopA), Shift(pose.TopB), Shift(pose.BottomC), Shift(pose.BottomD), Shift(pose.DepthA), Shift(pose.DepthB));
            }
            else if (Kind == V3MotionKind.SleeveDraw || Kind == V3MotionKind.SleeveRinshan)
            {
                float lift = -(float)Math.Sin(Math.PI * t) * 18f;
                V3MotionPoint Shift(V3MotionPoint p) => new V3MotionPoint(p.X, p.Y + lift);
                pose = new V3MotionPose(Shift(pose.A), Shift(pose.B), Shift(pose.C), Shift(pose.D),
                    Shift(pose.TopA), Shift(pose.TopB), Shift(pose.BottomC), Shift(pose.BottomD), Shift(pose.DepthA), Shift(pose.DepthB));
            }
            return new V3MotionSample(pose, t, true);
        }
    }

    /// <summary>Bounded owner of concurrent visual tracks; it never owns game state.</summary>
    public sealed class V3MotionScheduler
    {
        private readonly List<V3MotionTrack> _tracks = new List<V3MotionTrack>();
        private readonly int _capacity;
        private ulong _lastSequence;
        private uint _lastOrdinal;
        private bool _hasCoordinate;
        public V3MotionScheduler(int capacity = 8)
        {
            if (capacity < 1 || capacity > 136) throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity = capacity;
        }
        public IReadOnlyList<V3MotionTrack> Tracks => _tracks;
        public bool TrySchedule(V3MotionPlan plan, long nowMilliseconds, long startsMilliseconds)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (nowMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(nowMilliseconds));
            if (startsMilliseconds < nowMilliseconds) throw new ArgumentOutOfRangeException(nameof(startsMilliseconds));
            Advance(nowMilliseconds);
            if (_tracks.Count >= _capacity || (_hasCoordinate &&
                (plan.EventSeq < _lastSequence || (plan.EventSeq == _lastSequence && plan.EventOrdinal <= _lastOrdinal)))) return false;
            foreach (V3MotionTrack track in _tracks)
                if (track.Plan.TileId == plan.TileId ||
                    (IsHandDestination(track.Plan.Kind) == IsHandDestination(plan.Kind) &&
                     track.Plan.ScreenSeat == plan.ScreenSeat && track.Plan.RiverIndex == plan.RiverIndex)) return false;
            _tracks.Add(new V3MotionTrack(plan, startsMilliseconds));
            _lastSequence = plan.EventSeq; _lastOrdinal = plan.EventOrdinal; _hasCoordinate = true;
            return true;
        }
        public bool TryAdd(V3MotionPlan plan, long startedMilliseconds) => TrySchedule(plan, startedMilliseconds, startedMilliseconds);
        /// <summary>Adds another entity belonging to the most recently accepted discard.</summary>
        public bool TryAddCompanion(V3MotionPlan plan, long startedMilliseconds)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (startedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(startedMilliseconds));
            if ((plan.Kind != V3MotionKind.HandReorder && plan.Kind != V3MotionKind.Chi &&
                 plan.Kind != V3MotionKind.Pon && plan.Kind != V3MotionKind.Kan && plan.Kind != V3MotionKind.BeamOut) || !_hasCoordinate ||
                plan.EventSeq != _lastSequence || plan.EventOrdinal != _lastOrdinal || _tracks.Count >= _capacity) return false;
            bool hasParent = false;
            foreach (V3MotionTrack track in _tracks)
            {
                if ((track.Plan.Kind == V3MotionKind.Discard || track.Plan.Kind == V3MotionKind.Chi ||
                     track.Plan.Kind == V3MotionKind.Pon || track.Plan.Kind == V3MotionKind.Kan || track.Plan.Kind == V3MotionKind.BeamIn) && track.Plan.EventSeq == plan.EventSeq &&
                    track.Plan.EventOrdinal == plan.EventOrdinal && track.StartedMilliseconds == startedMilliseconds) hasParent = true;
                if (plan.Kind == V3MotionKind.HandReorder && track.Plan.Kind == V3MotionKind.HandReorder &&
                    track.Plan.EventSeq == plan.EventSeq && track.Plan.EventOrdinal == plan.EventOrdinal && track.StartedMilliseconds == startedMilliseconds) hasParent = true;
                if (track.Plan.TileId == plan.TileId ||
                    (plan.Kind == V3MotionKind.HandReorder && track.Plan.Kind == V3MotionKind.HandReorder && track.Plan.RiverIndex == plan.RiverIndex) ||
                    (plan.MeldGroup >= 0 && track.Plan.MeldGroup == plan.MeldGroup && track.Plan.MeldSlot == plan.MeldSlot && track.Plan.ScreenSeat == plan.ScreenSeat)) return false;
            }
            if (!hasParent) return false;
            _tracks.Add(new V3MotionTrack(plan, startedMilliseconds));
            return true;
        }
        public bool Advance(long nowMilliseconds)
        {
            bool removed = false;
            for (int i = _tracks.Count - 1; i >= 0; i--)
                if (nowMilliseconds >= _tracks[i].StartedMilliseconds &&
                    nowMilliseconds - _tracks[i].StartedMilliseconds >= _tracks[i].Plan.DurationMilliseconds)
                { _tracks.RemoveAt(i); removed = true; }
            return removed;
        }
        public bool TryTakeDiscard(uint tileId, int seat, ulong sequence, uint ordinal)
        {
            int match = -1;
            for (int i = 0; i < _tracks.Count; i++)
            {
                var plan = _tracks[i].Plan;
                if (plan.Kind != V3MotionKind.Discard || plan.TileId != tileId || plan.ScreenSeat != seat ||
                    V3ConfirmedQueueAdmission.Compare(plan.EventSeq, plan.EventOrdinal, sequence, ordinal) >= 0) continue;
                if (match >= 0) return false;
                match = i;
            }
            if (match < 0) return false;
            _tracks.RemoveAt(match);
            return true;
        }
        public void Cancel() { _tracks.Clear(); }
        public void Clear() { Cancel(); _hasCoordinate = false; _lastSequence = 0; _lastOrdinal = 0; }
        private static bool IsHandDestination(V3MotionKind kind) =>
            kind == V3MotionKind.HandReorder || kind == V3MotionKind.Draw || kind == V3MotionKind.RinshanDraw || kind == V3MotionKind.BeamIn ||
            kind == V3MotionKind.SleeveDraw || kind == V3MotionKind.SleeveRinshan;
    }

    public sealed class V3MotionTrack
    {
        internal V3MotionTrack(V3MotionPlan plan, long startedMilliseconds)
        { Plan = plan; StartedMilliseconds = startedMilliseconds; }
        public V3MotionPlan Plan { get; }
        public long StartedMilliseconds { get; }
        public bool HasStarted(long nowMilliseconds) => nowMilliseconds >= StartedMilliseconds;
        public V3MotionSample Sample(long nowMilliseconds) =>
            Plan.Sample(nowMilliseconds <= StartedMilliseconds ? 0 : nowMilliseconds - StartedMilliseconds);
    }

    public readonly struct V3MotionSample
    {
        internal V3MotionSample(V3MotionPose pose, float progress, bool dynamicOwnsTile)
        { Pose = pose; Progress = progress; DynamicOwnsTile = dynamicOwnsTile; }
        public V3MotionPose Pose { get; }
        public float Progress { get; }
        public bool DynamicOwnsTile { get; }
    }
}
