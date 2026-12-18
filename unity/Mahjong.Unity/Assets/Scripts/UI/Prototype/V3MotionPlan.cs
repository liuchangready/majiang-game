using System;
using System.Collections.Generic;

namespace Mahjong.Unity.UI.Prototype
{
    public enum V3MotionMode { Normal, Reduced, Off }
    public enum V3MotionKind { Discard, Draw, RinshanDraw, Chi, Pon, Kan, Riichi, Ron, Tsumo }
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
            bool? endMarked = null, bool startDisabled = false)
        {
            if (tileId > 135) throw new ArgumentOutOfRangeException(nameof(tileId));
            if (screenSeat < 0 || screenSeat > 3) throw new ArgumentOutOfRangeException(nameof(screenSeat));
            if (eventSeq == 0) throw new ArgumentOutOfRangeException(nameof(eventSeq));
            if (durationMilliseconds <= 0) throw new ArgumentOutOfRangeException(nameof(durationMilliseconds));
            if (riverIndex < 0) throw new ArgumentOutOfRangeException(nameof(riverIndex));
            if (face < 0 || face > 36) throw new ArgumentOutOfRangeException(nameof(face));
            if (kind < V3MotionKind.Discard || kind > V3MotionKind.Tsumo) throw new ArgumentOutOfRangeException(nameof(kind));
            TileId = tileId; ScreenSeat = screenSeat; EventSeq = eventSeq; EventOrdinal = eventOrdinal;
            Start = start; End = end; DurationMilliseconds = durationMilliseconds;
            RiverIndex = riverIndex; Face = face; Marked = marked; EndMarked = endMarked ?? marked;
            Kind = kind;
            StartDisabled = startDisabled;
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

        public float StartMarkOpacity(float progress) => Marked && EndMarked ? 1f - Math.Max(0f, Math.Min(1f, progress)) : 0f;
        public float EndMarkOpacity(float progress) => EndMarked ? Math.Max(0f, Math.Min(1f, progress)) : 0f;

        /// <summary>At or beyond the endpoint the static layer owns the tile again.</summary>
        public V3MotionSample Sample(long elapsedMilliseconds)
        {
            if (elapsedMilliseconds <= 0) return new V3MotionSample(Start, 0f, true);
            if (elapsedMilliseconds >= DurationMilliseconds) return new V3MotionSample(End, 1f, false);
            float t = (float)((double)elapsedMilliseconds / DurationMilliseconds);
            float eased = t * t * (3f - 2f * t);
            return new V3MotionSample(V3MotionPose.Lerp(Start, End, eased), t, true);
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
        public bool TryAdd(V3MotionPlan plan, long startedMilliseconds)
        {
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (startedMilliseconds < 0) throw new ArgumentOutOfRangeException(nameof(startedMilliseconds));
            Advance(startedMilliseconds);
            if (_tracks.Count >= _capacity || (_hasCoordinate &&
                (plan.EventSeq < _lastSequence || (plan.EventSeq == _lastSequence && plan.EventOrdinal <= _lastOrdinal)))) return false;
            foreach (V3MotionTrack track in _tracks)
                if (track.Plan.TileId == plan.TileId ||
                    (track.Plan.ScreenSeat == plan.ScreenSeat && track.Plan.RiverIndex == plan.RiverIndex)) return false;
            _tracks.Add(new V3MotionTrack(plan, startedMilliseconds));
            _lastSequence = plan.EventSeq; _lastOrdinal = plan.EventOrdinal; _hasCoordinate = true;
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
        public void Cancel() { _tracks.Clear(); }
        public void Clear() { Cancel(); _hasCoordinate = false; _lastSequence = 0; _lastOrdinal = 0; }
    }

    public sealed class V3MotionTrack
    {
        internal V3MotionTrack(V3MotionPlan plan, long startedMilliseconds)
        { Plan = plan; StartedMilliseconds = startedMilliseconds; }
        public V3MotionPlan Plan { get; }
        public long StartedMilliseconds { get; }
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
