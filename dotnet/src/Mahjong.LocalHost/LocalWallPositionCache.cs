using System;
using System.Collections.Generic;
using Mahjong.Contracts;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>Only exact, already-projected owner captures; never stores tile order or unseen identities.</summary>
    internal sealed class LocalWallPositionCache
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, Queue<Entry>> _captures = new Dictionary<string, Queue<Entry>>(StringComparer.Ordinal);

        private sealed class Entry
        {
            internal Entry(TableStreamContractFrame frame)
            {
                Seat = frame.Audience.Seat;
                BindingEpoch = frame.BindingEpoch.Value;
                StateVersion = frame.StateVersion.Value;
                EventSeq = frame.EventSeq.Value;
                StreamVersion = frame.Cursor.StreamVersion.Value;
                ProjectionSeq = frame.Cursor.ProjectionSeq.Value;
                RoundId = frame.RoundId;
                Positions = frame.Player!.Private.LocalWallPositions!;
            }
            internal readonly int Seat;
            internal readonly ulong BindingEpoch, StateVersion, EventSeq, StreamVersion, ProjectionSeq;
            internal readonly string RoundId;
            internal readonly LocalWallPositionView Positions;
        }

        internal void Capture(TableStreamContractFrame frame)
        {
            if (frame.Audience.IsSpectator || frame.Player?.Private.LocalWallPositions == null) return;
            lock (_gate)
            {
                if (!_captures.TryGetValue(frame.SessionId.Value, out Queue<Entry> entries))
                {
                    if (_captures.Count >= 16) _captures.Clear();
                    entries = new Queue<Entry>();
                    _captures.Add(frame.SessionId.Value, entries);
                }
                entries.Enqueue(new Entry(frame));
                while (entries.Count > 32) entries.Dequeue();
            }
        }

        internal bool TryGet(string sessionId, string roundId, int seat, ulong bindingEpoch,
            ulong stateVersion, ulong eventSeq, ulong streamVersion, ulong projectionSeq, out LocalWallPositionView? positions)
        {
            positions = null;
            lock (_gate)
            {
                if (!_captures.TryGetValue(sessionId, out Queue<Entry> entries)) return false;
                foreach (Entry entry in entries)
                {
                    if (entry.Seat != seat || entry.BindingEpoch != bindingEpoch ||
                        entry.StateVersion != stateVersion || entry.EventSeq != eventSeq ||
                        entry.StreamVersion != streamVersion || entry.ProjectionSeq != projectionSeq ||
                        !string.Equals(entry.RoundId, roundId, StringComparison.Ordinal)) continue;
                    positions = entry.Positions;
                    return true;
                }
                return false;
            }
        }

        internal void Remove(string sessionId)
        {
            lock (_gate) _captures.Remove(sessionId);
        }
    }
}
