using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Security.Cryptography;
using Mahjong.Client;
using Mahjong.Domain.Cheat;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    public enum LocalTableErrorKind
    {
        Unknown = 0,
        Unavailable = 1,
        LeaseConflict = 2,
        CorruptState = 3,
        InvalidOptions = 4,
        ChannelClosed = 5
    }

    public class LocalTableException : Exception
    {
        public LocalTableException(LocalTableErrorKind kind, string message) : base(message) => ErrorKind = kind;

        public LocalTableException(LocalTableErrorKind kind, string message, Exception inner) : base(message, inner) =>
            ErrorKind = kind;

        public LocalTableErrorKind ErrorKind { get; }
    }

    /// <summary>
    /// Minimal local host configuration. The Unity App injects only the persistent absolute
    /// directory string; this assembly never calls a Unity API.
    /// </summary>
    public sealed class LocalTableHostOptions
    {
        public string SaveDirectory { get; set; } = string.Empty;

        public string RoomId { get; set; } = string.Empty;

        public int RulesetVersion { get; set; } = 1;

        public string OwnerInstanceId { get; set; } = Guid.NewGuid().ToString("N");

        public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(10);

        public TimeSpan AutoFlushInterval { get; set; } = TimeSpan.FromMilliseconds(500);

        /// <summary>
        /// Optional injected clock/random/id source. Unity/offline hosts must provide their own
        /// deterministic source when replaying; the default reads the OS clock and a local RNG.
        /// </summary>
        public LocalHostEnvironment? Environment { get; set; }

        public LocalTableSeatPlan SeatPlan { get; set; } = LocalTableSeatPlan.SingleHumanSeatZero;

        public string PlayerCharacterId { get; set; } = PlayerCharacterIds.Player;

        public IReadOnlyList<string>? CharacterIds { get; set; }

        public IReadOnlyList<int>? CharacterTraitsVersions { get; set; }

        public bool ConfirmSeatZeroDraw { get; set; }

        /// <summary>AI profile and seeded cheat configuration for automated seats.</summary>
        public LocalAiOptions Ai { get; set; } = new LocalAiOptions();

        /// <summary>Optional sanitized decision sink (validation/evidence only).</summary>
        public ILocalAiDecisionObserver? AiDecisionObserver { get; set; }

        /// <summary>Optional sanitized per-window latency sink (validation/evidence only).</summary>
        public ILocalAiTimingObserver? AiTimingObserver { get; set; }

        /// <summary>
        /// Optional opt-in sink receiving authorized per-window frozen tensor snapshots
        /// and authoritative receipt outcomes for offline dataset export (M2-04).
        /// </summary>
        public ILocalAiDatasetObserver? AiDatasetObserver { get; set; }

        /// <summary>
        /// Optional four-seat training authorization flags (seats 0..3). When null and
        /// <see cref="AiDatasetObserver"/> is set, all four seats are treated as authorized.
        /// </summary>
        public IReadOnlyList<bool>? AiDatasetAuthorizedSeats { get; set; }

        public int MaxSpectators { get; set; } = 4;

        public bool AllowSpectators { get; set; } = true;

        /// <summary>Optional pre-built initial round (match coordination).</summary>
        internal Mahjong.Domain.RoundStateMachine? InitialRound { get; set; }

        /// <summary>Test/controlled hosts may disable the autonomous AI ticker.</summary>
        internal bool AutoPlay { get; set; } = true;

        /// <summary>Test seam only: replaces the file primitives. Production leaves this null.</summary>
        internal ILocalFileSystem? FileSystemForTest { get; set; }

        /// <summary>Test seam only: wraps the receipt store port. Production leaves this null.</summary>
        internal Func<IReceiptStore, IReceiptStore>? WrapReceiptStoreForTest { get; set; }

        internal void Validate()
        {
            if (string.IsNullOrWhiteSpace(SaveDirectory))
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "SaveDirectory must not be empty.");
            }

            if (!IsSafeRoomId(RoomId))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "RoomId must be 1..64 characters of letters, digits, '-', '_' or '.' and must not be '.' or '..'.");
            }

            if (RulesetVersion < 1)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "RulesetVersion must be positive.");
            }

            if (string.IsNullOrWhiteSpace(OwnerInstanceId) || OwnerInstanceId.Length > 128)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "OwnerInstanceId must be 1..128 non-empty characters.");
            }

            if (LeaseDuration <= TimeSpan.Zero || LeaseDuration > TimeSpan.FromMinutes(10))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "LeaseDuration must be positive and at most ten minutes.");
            }

            if (AutoFlushInterval < TimeSpan.Zero || AutoFlushInterval > TimeSpan.FromMinutes(1))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "AutoFlushInterval must be between zero and one minute.");
            }

            if (SeatPlan == null || MaxSpectators < 0 || MaxSpectators > 64)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "SeatPlan or spectator limit is invalid.");
            }

            LocalCharacterConfig.Validate(PlayerCharacterId, CharacterIds, CharacterTraitsVersions);

            if (Ai == null)
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "AI options must not be null.");
            }

            Ai.Validate();

            if (AiDatasetAuthorizedSeats != null && AiDatasetAuthorizedSeats.Count != 4)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "AiDatasetAuthorizedSeats must contain exactly 4 seat flags when specified.");
            }

            LocalTableHostPaths.ResolveSaveDirectory(SaveDirectory);
        }

        internal string[] ResolveCharacterIds() =>
            LocalCharacterConfig.ResolveCharacterIds(PlayerCharacterId, CharacterIds);

        internal int[] ResolveCharacterTraitsVersions() =>
            LocalCharacterConfig.ResolveCharacterTraitsVersions(CharacterTraitsVersions);

        private static bool IsSafeRoomId(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length > 64 || value == "." || value == "..")
            {
                return false;
            }

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool valid = (c >= 'a' && c <= 'z') ||
                             (c >= 'A' && c <= 'Z') ||
                             (c >= '0' && c <= '9') ||
                             c == '-' || c == '_' || c == '.';
                if (!valid)
                {
                    return false;
                }
            }

            return true;
        }
    }

    internal static class LocalCharacterConfig
    {
        public static void Validate(
            string playerCharacterId,
            IReadOnlyList<string>? characterIds,
            IReadOnlyList<int>? characterTraitsVersions)
        {
            if (string.IsNullOrEmpty(playerCharacterId) || !PlayerCharacterIds.IsSupported(playerCharacterId))
            {
                throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "PlayerCharacterId is unsupported.");
            }

            if (characterIds != null)
            {
                if (characterIds.Count != 4)
                {
                    throw new LocalTableException(LocalTableErrorKind.InvalidOptions, "CharacterIds must contain exactly 4 seats.");
                }

                for (int seat = 0; seat < 4; seat++)
                {
                    string id = characterIds[seat];
                    if (string.IsNullOrEmpty(id) || !PlayerCharacterIds.IsSupported(id))
                    {
                        throw new LocalTableException(
                            LocalTableErrorKind.InvalidOptions,
                            "CharacterIds[" + seat + "] is unsupported.");
                    }
                }

                if (!string.Equals(playerCharacterId, PlayerCharacterIds.Player, StringComparison.Ordinal) &&
                    !string.Equals(playerCharacterId, characterIds[0], StringComparison.Ordinal))
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.InvalidOptions,
                        "PlayerCharacterId conflicts with CharacterIds[0].");
                }
            }

            if (characterTraitsVersions != null)
            {
                if (characterTraitsVersions.Count != 4)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.InvalidOptions,
                        "CharacterTraitsVersions must contain exactly 4 seats.");
                }

                for (int seat = 0; seat < 4; seat++)
                {
                    if (characterTraitsVersions[seat] != PlayerCharacterIds.CurrentTraitsVersion)
                    {
                        throw new LocalTableException(
                            LocalTableErrorKind.InvalidOptions,
                            "CharacterTraitsVersions[" + seat + "] is unsupported.");
                    }
                }
            }
        }

        public static string[] ResolveCharacterIds(string playerCharacterId, IReadOnlyList<string>? characterIds)
        {
            if (characterIds != null)
            {
                var resolved = new string[4];
                for (int seat = 0; seat < 4; seat++)
                {
                    resolved[seat] = characterIds[seat];
                }

                return resolved;
            }

            return new[]
            {
                playerCharacterId,
                PlayerCharacterIds.Player,
                PlayerCharacterIds.Player,
                PlayerCharacterIds.Player
            };
        }

        public static int[] ResolveCharacterTraitsVersions(IReadOnlyList<int>? characterTraitsVersions)
        {
            if (characterTraitsVersions != null)
            {
                var resolved = new int[4];
                for (int seat = 0; seat < 4; seat++)
                {
                    resolved[seat] = characterTraitsVersions[seat];
                }

                return resolved;
            }

            return new[]
            {
                PlayerCharacterIds.CurrentTraitsVersion,
                PlayerCharacterIds.CurrentTraitsVersion,
                PlayerCharacterIds.CurrentTraitsVersion,
                PlayerCharacterIds.CurrentTraitsVersion
            };
        }
    }

    /// <summary>Injected local clock/random/id source. It is never read by Domain.</summary>
    public sealed class LocalHostEnvironment
    {
        public ITableClock? Clock { get; set; }

        /// <summary>Returns a value in [0,bound); bound is always positive.</summary>
        public Func<int, int>? NextInt { get; set; }

        public Func<double>? NextDouble { get; set; }

        public Func<string>? NewId { get; set; }

        public static LocalHostEnvironment System { get; } = new LocalHostEnvironment();

        /// <summary>
        /// Creates a deterministic, thread-safe environment seeded via SplitMix64 for
        /// reproducible validation runs. Never used by default launches.
        /// </summary>
        public static LocalHostEnvironment CreateSeeded(ulong seed) =>
            CreateSeeded(seed, null);

        /// <summary>
        /// Deterministic seeded environment with custom monotonic clock for tests.
        /// Validation seeds control shuffle/RNG inputs only; opaque identities remain
        /// independent via <see cref="ResolveId"/>.
        /// </summary>
        public static LocalHostEnvironment CreateSeeded(ulong seed, ITableClock? clock)
        {
            var gate = new object();
            ulong state = seed == 0UL ? 0x9E3779B97F4A7C15UL : seed;

            ulong NextUInt64()
            {
                lock (gate)
                {
                    state += 0x9E3779B97F4A7C15UL;
                    ulong z = state;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                    z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                    return z ^ (z >> 31);
                }
            }

            return new LocalHostEnvironment
            {
                Clock = clock,
                NextInt = bound =>
                {
                    if (bound <= 0)
                    {
                        throw new ArgumentOutOfRangeException(nameof(bound));
                    }

                    ulong range = (ulong)bound;
                    ulong limit = ulong.MaxValue - (ulong.MaxValue % range);
                    ulong value;
                    do
                    {
                        value = NextUInt64();
                    }
                    while (value >= limit);

                    return (int)(value % range);
                },
                NextDouble = () => (NextUInt64() >> 11) * (1.0 / (1UL << 53)),
                NewId = null
            };
        }

        internal ITableClock ResolveClock() => Clock ?? SystemTableClock.Instance;

        internal int ResolveInt(int bound)
        {
            if (bound <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(bound));
            }

            if (NextInt != null)
            {
                int value = NextInt(bound);
                if (value < 0 || value >= bound)
                {
                    throw new InvalidOperationException("Injected NextInt returned a value outside [0,bound).");
                }

                return value;
            }

            return SystemRandom.Next(bound);
        }

        internal double ResolveDouble()
        {
            if (NextDouble != null)
            {
                double value = NextDouble();
                if (double.IsNaN(value) || double.IsInfinity(value) || value < 0.0 || value >= 1.0)
                {
                    throw new InvalidOperationException("Injected NextDouble returned a value outside [0,1).");
                }

                return value;
            }

            return SystemRandom.NextDouble();
        }

        internal string ResolveId()
        {
            string value = NewId != null ? NewId() : Guid.NewGuid().ToString("N");
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new InvalidOperationException("Injected NewId returned an empty id.");
            }

            return value;
        }

        private static class SystemRandom
        {
            private static readonly Random Shared = new Random(unchecked(Environment.TickCount * 397));
            private static readonly object Gate = new object();

            public static int Next(int bound)
            {
                lock (Gate)
                {
                    return Shared.Next(bound);
                }
            }

            public static double NextDouble()
            {
                lock (Gate)
                {
                    return Shared.NextDouble();
                }
            }
        }
    }

    internal sealed class SystemTableClock : ITableClock
    {
        public static SystemTableClock Instance { get; } = new SystemTableClock();

        private readonly Stopwatch _watch = Stopwatch.StartNew();

        public long MonotonicMillis => _watch.ElapsedMilliseconds;

        public long UtcNowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    }

    /// <summary>
    /// Static local host facade. Creating a channel allocates no file handle, lease or actor;
    /// the first OpenAsync is the only resource acquisition point.
    /// </summary>
    public static class LocalTableHost
    {
        public static ValueTask<ITableChannel> CreateChannelAsync(
            LocalTableHostOptions options,
            CancellationToken cancellationToken = default)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return new ValueTask<ITableChannel>(Task.FromCanceled<ITableChannel>(cancellationToken));
            }

            try
            {
                options.Validate();
            }
            catch (LocalTableException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "Local table options are invalid: " + exception.Message,
                    exception);
            }

            ITableChannel channel = new LocalTableChannel(options);
            return new ValueTask<ITableChannel>(channel);
        }

        /// <summary>
        /// Issues a one-process, one-use local connection ticket. It is an opaque handle, never a
        /// JWT/wallet credential, and is invalid after consumption or 30 seconds.
        /// </summary>
        public static string IssueTicket(LocalTableHostOptions options)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            options.Validate();
            return LocalTicketIssuer.Issue(options.RoomId);
        }

        /// <summary>
        /// Opt-in, read-only diagnostic capture for the already-open runtime that owns
        /// <paramref name="saveDirectory"/>. It never creates a second host, acquires a lease or
        /// writes the save; the runtime is located through the in-process registry below. The
        /// production path never calls this method.
        /// </summary>
        public static Task<LocalTableRecoveryCapture> CaptureRecoveryAsync(
            string saveDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "A recovery capture requires the exact local save directory.");
            }

            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            if (!LocalTableDiagnosticRegistry.TryGet(full, out LocalTableRuntime? runtime) || runtime == null)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "No open local runtime owns the requested save directory.");
            }

            return runtime.CaptureRecoveryAsync(cancellationToken);
        }

        public static ValueTask<LocalTableRoom> OpenRoomAsync(
            LocalTableHostOptions options,
            CancellationToken cancellationToken = default)
        {
            return LocalTableRoom.OpenAsync(options, cancellationToken);
        }

        /// <summary>
        /// Opt-in, read-only round summary for the already-open runtime that owns
        /// <paramref name="saveDirectory"/>. It never creates a second host or acquires a lease.
        /// </summary>
        public static Task<LocalRoundSummary> GetRoundSummaryAsync(
            string saveDirectory,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "A round summary requires the exact local save directory.");
            }

            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            if (!LocalTableDiagnosticRegistry.TryGet(full, out LocalTableRuntime? runtime) || runtime == null)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "No open local runtime owns the requested save directory.");
            }

            return runtime.GetRoundSummaryAsync(cancellationToken);
        }

        /// <summary>
        /// Opt-in hook used by the recovery probe immediately before the first local open.
        /// When the runtime opens, it captures the committed baseline before starting the
        /// autonomous driver, so AFTER_RECOVERY is the first recovered state rather than a
        /// later AI-advanced version. Production never calls this.
        /// </summary>
        public static void PrepareRecoveryCaptureOnNextOpen(string saveDirectory)
        {
            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            LocalTableDiagnosticRegistry.PreparePendingCapture(full);
        }

        /// <summary>Takes the baseline captured by the prepared open. Faults if none exists.</summary>
        public static Task<LocalTableRecoveryCapture> TakePreparedRecoveryCaptureAsync(
            string saveDirectory,
            CancellationToken cancellationToken = default)
        {
            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            return LocalTableDiagnosticRegistry.TakePendingCaptureAsync(full, cancellationToken);
        }
    }

    /// <summary>
    /// Process-local registry of opened local runtimes used by the opt-in recovery exporter.
    /// It is not a second authority: it returns the one runtime that already owns the file
    /// lease. Registration is removed by <see cref="LocalTableRuntime.DisposeAsync"/>.
    /// </summary>
    internal static class LocalTableDiagnosticRegistry
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, LocalTableRuntime> Runtimes =
            new Dictionary<string, LocalTableRuntime>(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, TaskCompletionSource<LocalTableRecoveryCapture>> PendingCaptures =
            new Dictionary<string, TaskCompletionSource<LocalTableRecoveryCapture>>(StringComparer.OrdinalIgnoreCase);

        public static void PreparePendingCapture(string saveDirectory)
        {
            lock (Gate)
            {
                PendingCaptures[saveDirectory] = new TaskCompletionSource<LocalTableRecoveryCapture>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }

        public static bool HasPendingCapture(string saveDirectory)
        {
            lock (Gate)
            {
                return PendingCaptures.ContainsKey(saveDirectory);
            }
        }

        public static void CompletePendingCapture(string saveDirectory, LocalTableRecoveryCapture capture)
        {
            TaskCompletionSource<LocalTableRecoveryCapture>? completion = null;
            lock (Gate)
            {
                PendingCaptures.TryGetValue(saveDirectory, out completion);
            }

            completion?.TrySetResult(capture);
        }

        public static void FailPendingCapture(string saveDirectory, Exception exception)
        {
            TaskCompletionSource<LocalTableRecoveryCapture>? completion = null;
            lock (Gate)
            {
                PendingCaptures.TryGetValue(saveDirectory, out completion);
            }

            completion?.TrySetException(exception);
        }

        public static Task<LocalTableRecoveryCapture> TakePendingCaptureAsync(
            string saveDirectory,
            CancellationToken cancellationToken)
        {
            TaskCompletionSource<LocalTableRecoveryCapture>? completion;
            lock (Gate)
            {
                if (!PendingCaptures.TryGetValue(saveDirectory, out completion))
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "No recovery capture was prepared for the requested save directory.");
                }

                PendingCaptures.Remove(saveDirectory);
            }

            cancellationToken.ThrowIfCancellationRequested();
            return completion!.Task;
        }

        public static void Register(string saveDirectory, LocalTableRuntime runtime)
        {
            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            lock (Gate)
            {
                Runtimes[full] = runtime;
            }
        }

        public static void Unregister(string saveDirectory, LocalTableRuntime runtime)
        {
            string full = LocalTableHostPaths.ResolveSaveDirectory(saveDirectory);
            lock (Gate)
            {
                if (Runtimes.TryGetValue(full, out LocalTableRuntime? existing) &&
                    ReferenceEquals(existing, runtime))
                {
                    Runtimes.Remove(full);
                }
            }
        }

        public static bool TryGet(string saveDirectory, out LocalTableRuntime? runtime)
        {
            lock (Gate)
            {
                return Runtimes.TryGetValue(saveDirectory, out runtime);
            }
        }
    }

    /// <summary>Process-local opaque ticket registry. Nothing is written or uploaded.</summary>
    internal static class LocalTicketIssuer
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Ticket> Tickets = new Dictionary<string, Ticket>(StringComparer.Ordinal);

        private sealed class Ticket
        {
            public Ticket(string roomId, long expiresAtUtcMs)
            {
                RoomId = roomId;
                ExpiresAtUtcMs = expiresAtUtcMs;
            }

            public string RoomId { get; }

            public long ExpiresAtUtcMs { get; }
        }

        public static string Issue(string roomId)
        {
            string value = "local-ticket-" + Guid.NewGuid().ToString("N");
            long expires = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 30_000L;
            lock (Gate)
            {
                Prune();
                Tickets[value] = new Ticket(roomId, expires);
            }

            return value;
        }

        public static bool TryConsume(string? value, string roomId)
        {
            if (string.IsNullOrEmpty(value))
            {
                return false;
            }

            lock (Gate)
            {
                Prune();
                if (!Tickets.TryGetValue(value!, out Ticket? ticket))
                {
                    return false;
                }

                Tickets.Remove(value!);
                return string.Equals(ticket.RoomId, roomId, StringComparison.Ordinal);
            }
        }

        private static void Prune()
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var stale = new List<string>();
            foreach (KeyValuePair<string, Ticket> pair in Tickets)
            {
                if (pair.Value.ExpiresAtUtcMs <= now)
                {
                    stale.Add(pair.Key);
                }
            }

            for (int i = 0; i < stale.Count; i++)
            {
                Tickets.Remove(stale[i]);
            }
        }
    }
}
