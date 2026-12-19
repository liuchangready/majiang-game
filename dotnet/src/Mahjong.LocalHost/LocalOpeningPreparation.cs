using System;
using System.Collections.Generic;
using Mahjong.Domain.Stacking;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    public enum LocalOpeningSubmitResult
    {
        Accepted,
        Expired,
        InvalidTarget,
        AlreadySubmitted,
        Frozen
    }
    /// <summary>
    /// One local round's authority-owned, ten-second opening choice window.
    /// Computer seats commit automatically; the UI may submit only seat zero through
    /// its navigation facade. No wall or other seat's choice is projected to the UI.
    /// </summary>
    public sealed class LocalOpeningPreparation
    {
        public const long DurationMilliseconds = 10_000L;
        private readonly object _gate = new object();
        private readonly ITableClock _clock;
        private readonly long _deadline;
        private readonly ShuffleSelection?[] _selections = new ShuffleSelection?[4];
        private readonly bool[] _submitted = new bool[4];
        private bool _frozen;

        public LocalOpeningPreparation(ITableClock clock, int computerSeed)
        {
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _deadline = checked(clock.MonotonicMillis + DurationMilliseconds);
            var random = new Random(computerSeed);
            for (int seat = 1; seat < 4; seat++)
            {
                int roll = random.Next(100);
                ShuffleTarget? target = roll >= 45 && roll < 80
                    ? (ShuffleTarget?)random.Next(0, 6) : null;
                bool seeThrough = roll >= 80 && roll < 95;
                // A computer may also combine the two legal opening choices.
                if (roll >= 95)
                {
                    target = (ShuffleTarget)random.Next(0, 6);
                    seeThrough = true;
                }
                _selections[seat] = new ShuffleSelection(target, seeThrough);
                _submitted[seat] = true;
            }
        }

        public static LocalOpeningPreparation Begin() =>
            new LocalOpeningPreparation(SystemTableClock.Instance, Guid.NewGuid().GetHashCode());

        public long RemainingMilliseconds
        {
            get { lock (_gate) return Math.Max(0L, _deadline - _clock.MonotonicMillis); }
        }

        public int ReadyCount
        {
            get { lock (_gate) return CountReady(); }
        }

        public bool CanFinalize
        {
            get { lock (_gate) return CountReady() == 4 || _clock.MonotonicMillis >= _deadline; }
        }

        public bool TrySubmitHuman(ShuffleTarget? target, bool seeThrough) =>
            SubmitHuman(target, seeThrough) == LocalOpeningSubmitResult.Accepted;

        public LocalOpeningSubmitResult SubmitHuman(ShuffleTarget? target, bool seeThrough)
        {
            lock (_gate)
            {
                if (_frozen) return LocalOpeningSubmitResult.Frozen;
                if (_submitted[0]) return LocalOpeningSubmitResult.AlreadySubmitted;
                if (_clock.MonotonicMillis >= _deadline) return LocalOpeningSubmitResult.Expired;
                if (target.HasValue && !ShuffleTargetRules.IsDefined(target.Value)) return LocalOpeningSubmitResult.InvalidTarget;
                _selections[0] = new ShuffleSelection(target, seeThrough);
                _submitted[0] = true;
                return LocalOpeningSubmitResult.Accepted;
            }
        }

        public IReadOnlyList<ShuffleSelection?> FinalizeSelections()
        {
            lock (_gate)
            {
                if (CountReady() != 4 && _clock.MonotonicMillis < _deadline)
                    throw new InvalidOperationException("The opening choice window is still active.");
                _frozen = true;
                var copy = new ShuffleSelection?[4];
                Array.Copy(_selections, copy, 4);
                return Array.AsReadOnly(copy);
            }
        }

        private int CountReady()
        {
            int ready = 0;
            for (int seat = 0; seat < 4; seat++) if (_submitted[seat]) ready++;
            return ready;
        }
    }
}
