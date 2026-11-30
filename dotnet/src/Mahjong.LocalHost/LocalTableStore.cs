using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Mahjong.Ai;
using Mahjong.Contracts;
using Mahjong.Domain;
using Mahjong.TableRuntime;

namespace Mahjong.LocalHost
{
    /// <summary>
    /// File-backed local table store. It composes the accepted in-memory durable contract
    /// implementation (so every fence/receipt/checkpoint rule is the accepted one) and adds a
    /// single-file Checkpoint+Tail envelope written through an atomic replace. The file lock is
    /// the local lease ownership proof; a second process cannot open the same room.
    /// </summary>
    internal sealed class LocalTableStore : ITableStore, IReceiptStore, ITableLease, ISettlementOutbox, IDisposable
    {
        private const int UnableToRemoveReplacedHResult = unchecked((int)0x80070497);
        private const int MaxBackupRotationRetries = 4;
        private const string SaveSuffix = ".save";
        private const string BackupSuffix = ".save.prev";
        private const string TempSuffix = ".save.tmp.";
        private const string LockSuffix = ".lock";
        private const string AiPendingSuffix = ".ai-pending";
        private const string AiPendingBackupSuffix = ".ai-pending.prev";
        private const uint AiPendingMagic = 0x4D4A4150;
        private const int AiPendingFormatVersion = 2;

        private readonly object _gate = new object();
        private readonly LocalTableHostOptions _options;
        private readonly ITableClock _clock;
        private readonly ReplayClockProxy _replayClock;
        private readonly string _saveDirectory;
        private readonly string _primaryPath;
        private readonly string _backupPath;
        private readonly string _lockPath;
        private readonly string _aiPendingPath;
        private readonly string _aiPendingBackupPath;
        private readonly ILocalFileSystem _files;
        private readonly Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding> _aiPendingBindings =
            new Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding>();
        private ulong _aiPendingGeneration;
        private bool _aiPendingLoaded;

        private InMemoryTableStore? _inner;
        private InMemoryRequestScopeAuthority? _scopes;
        private LocalSave? _save;
        private (string AccountId, RequestScopeId ScopeId, RequestId RequestId, string Digest)? _pendingReceiptDigest;
        private readonly Dictionary<string, PendingControlResult> _pendingControlResults =
            new Dictionary<string, PendingControlResult>(StringComparer.Ordinal);
        private Stream? _lockStream;
        private bool _leaseAcquired;
        private string _leaseOwner = string.Empty;
        private OwnerEpoch _leaseEpoch;
        private ulong _leaseExpiresUtcMs;
        private bool _backupNeedsRepair;
        private bool _faulted;
        private bool _disposed;

        private LocalTableStore(
            LocalTableHostOptions options,
            ITableClock clock,
            ILocalFileSystem files,
            string saveDirectory)
        {
            _options = options;
            _clock = clock;
            _replayClock = new ReplayClockProxy(clock);
            _files = files;
            _saveDirectory = saveDirectory;
            _primaryPath = Path.Combine(saveDirectory, options.RoomId + SaveSuffix);
            _backupPath = Path.Combine(saveDirectory, options.RoomId + BackupSuffix);
            _lockPath = Path.Combine(saveDirectory, options.RoomId + LockSuffix);
            _aiPendingPath = Path.Combine(saveDirectory, options.RoomId + AiPendingSuffix);
            _aiPendingBackupPath = Path.Combine(saveDirectory, options.RoomId + AiPendingBackupSuffix);
        }

        public bool Exists => _save != null;

        public bool BackupNeedsRepair
        {
            get
            {
                lock (_gate)
                {
                    return _backupNeedsRepair;
                }
            }
        }

        public OwnerEpoch LeaseEpoch
        {
            get
            {
                lock (_gate)
                {
                    return _leaseEpoch;
                }
            }
        }

        public string SaveDirectory => _saveDirectory;

        /// <summary>The same authority the accepted store validates during a commit.</summary>
        internal InMemoryRequestScopeAuthority Scopes =>
            _scopes ?? throw new InvalidOperationException("The local store is not initialized.");

        internal TableScopeRecord IssueScope(
            string accountId,
            TableScopeRole role,
            string roomId,
            ulong issuedAtUtcMs,
            ulong expiresAtUtcMs,
            string scopeId)
        {
            lock (_gate)
            {
                EnsureInner();
                return _scopes!.Issue(accountId, role, roomId, issuedAtUtcMs, expiresAtUtcMs, scopeId);
            }
        }

        internal IReadOnlyList<AiWindowBinding> LoadAiPendingBindings()
        {
            lock (_gate)
            {
                EnsureAiPendingLoadedLocked();
                if (_aiPendingBindings.Count == 0)
                {
                    return Array.Empty<AiWindowBinding>();
                }

                var result = new List<AiWindowBinding>(_aiPendingBindings.Count);
                foreach (AiWindowBinding binding in _aiPendingBindings.Values)
                {
                    result.Add(binding);
                }

                return result;
            }
        }

        internal void SaveAiPendingBinding(AiWindowBinding binding)
        {
            if (binding == null)
            {
                throw new ArgumentNullException(nameof(binding));
            }

            if (!string.Equals(binding.SessionId, _options.RoomId, StringComparison.Ordinal))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "Cannot persist AI pending binding for a different room session.");
            }

            lock (_gate)
            {
                EnsureAiPendingWritableLocked();
                EnsureAiPendingLoadedLocked();
                var nextBindings = new Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding>(_aiPendingBindings);
                nextBindings[(binding.Seat, binding.WindowKind)] = binding;
                ulong nextGen = checked(_aiPendingGeneration + 1UL);
                PersistAiPendingLocked(nextBindings, nextGen);
            }
        }

        internal void RemoveAiPendingBinding(int seat, AiEncodingWindowKind kind)
        {
            lock (_gate)
            {
                EnsureAiPendingWritableLocked();
                EnsureAiPendingLoadedLocked();
                if (!_aiPendingBindings.ContainsKey((seat, kind)))
                {
                    return;
                }

                var nextBindings = new Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding>(_aiPendingBindings);
                nextBindings.Remove((seat, kind));
                ulong nextGen = checked(_aiPendingGeneration + 1UL);
                PersistAiPendingLocked(nextBindings, nextGen);
            }
        }

        private void EnsureAiPendingWritableLocked()
        {
            if (_disposed || _faulted)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The local table store is faulted or disposed.");
            }

            if (!_leaseAcquired)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "Cannot mutate persisted AI pending bindings without an active local lease.");
            }
        }

        private void EnsureAiPendingLoadedLocked()
        {
            if (_aiPendingLoaded)
            {
                return;
            }

            _aiPendingBindings.Clear();
            _aiPendingGeneration = 0UL;
            bool primaryExists = _files.FileExists(_aiPendingPath);
            bool backupExists = _files.FileExists(_aiPendingBackupPath);
            if (!primaryExists && !backupExists)
            {
                _aiPendingLoaded = true;
                return;
            }

            if (!primaryExists)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "The primary AI pending sidecar is missing while a previous backup exists.");
            }

            if (!TryLoadAiPendingFile(_aiPendingPath, out ulong primaryGen, out List<AiWindowBinding>? entries) ||
                !ValidateAiPendingEntries(entries!))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "The latest AI pending sidecar is corrupt or unreadable; older backup cannot prove completeness.");
            }

            if (backupExists &&
                TryLoadAiPendingFile(_aiPendingBackupPath, out ulong backupGen, out _) &&
                backupGen > primaryGen)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "The primary AI pending sidecar generation predates its backup.");
            }

            AddLoadedAiPendingEntriesLocked(entries!);
            _aiPendingGeneration = primaryGen;
            _aiPendingLoaded = true;
        }

        private bool ValidateAiPendingEntries(List<AiWindowBinding> entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                AiWindowBinding b = entries[i];
                if (!string.Equals(b.SessionId, _options.RoomId, StringComparison.Ordinal) ||
                    b.Seat < 0 ||
                    b.Seat >= 4 ||
                    !Enum.IsDefined(typeof(AiEncodingWindowKind), b.WindowKind) ||
                    !Enum.IsDefined(typeof(RoundPhase), b.Phase))
                {
                    return false;
                }
            }

            return true;
        }

        private void AddLoadedAiPendingEntriesLocked(List<AiWindowBinding> entries)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                AiWindowBinding binding = entries[i];
                _aiPendingBindings[(binding.Seat, binding.WindowKind)] = binding;
            }
        }

        private bool TryLoadAiPendingFile(string path, out ulong generation, out List<AiWindowBinding>? entries)
        {
            generation = 0UL;
            entries = null;
            try
            {
                byte[] raw = _files.ReadAllBytes(path);
                return TryDecodeAiPending(raw, out generation, out entries);
            }
            catch
            {
                return false;
            }
        }

        private void PersistAiPendingLocked(
            Dictionary<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding> nextBindings,
            ulong nextGen)
        {
            _files.CreateDirectory(_saveDirectory);
            byte[] encoded = EncodeAiPending(nextGen, nextBindings.Values);
            string tmp = NewTempPath();
            bool installAttempted = false;
            try
            {
                WriteTemporary(tmp, encoded);
                installAttempted = true;
                if (!_files.FileExists(_aiPendingPath))
                {
                    _files.Move(tmp, _aiPendingPath);
                }
                else
                {
                    int retries = 0;
                    while (true)
                    {
                        try
                        {
                            _files.Replace(tmp, _aiPendingPath, _aiPendingBackupPath);
                            break;
                        }
                        catch (Exception exception) when (
                            exception.HResult == UnableToRemoveReplacedHResult &&
                            retries < MaxBackupRotationRetries)
                        {
                            Thread.Sleep(25 << retries);
                            retries++;
                        }
                    }
                }

                _aiPendingBindings.Clear();
                foreach (KeyValuePair<(int Seat, AiEncodingWindowKind Kind), AiWindowBinding> pair in nextBindings)
                {
                    _aiPendingBindings[pair.Key] = pair.Value;
                }

                _aiPendingGeneration = nextGen;
                _aiPendingLoaded = true;
            }
            catch (Exception exception)
            {
                TryDelete(tmp);
                if (!installAttempted)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "AI pending sidecar write failed before durable install.",
                        exception);
                }

                _aiPendingLoaded = false;
                _aiPendingBindings.Clear();
                _aiPendingGeneration = 0UL;

                bool diskPrimaryExists = _files.FileExists(_aiPendingPath);
                if (diskPrimaryExists &&
                    TryLoadAiPendingFile(_aiPendingPath, out ulong diskGen, out List<AiWindowBinding>? diskEntries) &&
                    ValidateAiPendingEntries(diskEntries!))
                {
                    AddLoadedAiPendingEntriesLocked(diskEntries!);
                    _aiPendingGeneration = diskGen;
                    _aiPendingLoaded = true;
                    if (diskGen == nextGen)
                    {
                        throw new LocalTableException(
                            LocalTableErrorKind.Unavailable,
                            "AI pending sidecar install succeeded on disk but reported a post-install failure (outcome ambiguous).",
                            exception);
                    }

                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "AI pending sidecar install failed before replacing primary.",
                        exception);
                }

                if (!diskPrimaryExists && !_files.FileExists(_aiPendingBackupPath))
                {
                    _aiPendingLoaded = true;
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "AI pending sidecar first install failed before writing primary.",
                        exception);
                }

                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "AI pending sidecar state on disk is corrupt or unreadable after install failure.",
                    exception);
            }
        }

        private static byte[] EncodeAiPending(ulong generation, IEnumerable<AiWindowBinding> bindings)
        {
            var list = new List<AiWindowBinding>();
            foreach (AiWindowBinding item in bindings)
            {
                list.Add(item);
            }

            byte[] payload;
            using (var payloadStream = new MemoryStream())
            using (var pw = new BinaryWriter(payloadStream))
            {
                pw.Write(generation);
                pw.Write(list.Count);
                for (int i = 0; i < list.Count; i++)
                {
                    AiWindowBinding b = list[i];
                    pw.Write(b.SessionId);
                    pw.Write(b.RoundId);
                    pw.Write(b.Seat);
                    pw.Write((byte)b.WindowKind);
                    pw.Write((byte)b.Phase);
                    pw.Write(b.StateVersion.Value);
                    pw.Write(b.ControlEpoch);
                    pw.Write(b.OwnerEpoch.Value);
                    pw.Write(b.RecoveryGeneration);
                    WriteNullableString(pw, b.DecisionId);
                    WriteNullableString(pw, b.OfferId);
                    WriteNullableString(pw, b.WindowId);
                    WriteNullableInt64(pw, b.DecisionDeadlineMillis);
                    WriteNullableInt64(pw, b.OfferDeadlineMillis);
                    pw.Write(b.AllowTakeoverPaidCheats);
                    WriteNullableString(pw, b.ScopeId.HasValue ? b.ScopeId.Value.Value : null);
                    WriteNullableString(pw, b.RequestId.HasValue ? b.RequestId.Value.Value : null);
                    WriteNullableString(pw, b.Api);
                    bool hasDigest = b.PayloadSha256.HasValue && !b.PayloadSha256.Value.IsEmpty;
                    pw.Write(hasDigest);
                    if (hasDigest)
                    {
                        byte[] digestBytes = b.PayloadSha256!.Value.ToArray();
                        pw.Write(digestBytes.Length);
                        pw.Write(digestBytes);
                    }
                }

                pw.Flush();
                payload = payloadStream.ToArray();
            }

            byte[] sha = TablePayloadSha256.Compute(payload).ToArray();
            using var outer = new MemoryStream();
            using (var ow = new BinaryWriter(outer))
            {
                ow.Write(AiPendingMagic);
                ow.Write(AiPendingFormatVersion);
                ow.Write(payload.Length);
                ow.Write(sha.Length);
                ow.Write(sha);
                ow.Write(payload);
                ow.Flush();
            }

            return outer.ToArray();
        }

        private static bool TryDecodeAiPending(byte[] raw, out ulong generation, out List<AiWindowBinding>? entries)
        {
            generation = 0UL;
            entries = null;
            if (raw == null || raw.Length < 16)
            {
                return false;
            }

            try
            {
                using var ms = new MemoryStream(raw, writable: false);
                using var br = new BinaryReader(ms);
                uint magic = br.ReadUInt32();
                int version = br.ReadInt32();
                int payloadLen = br.ReadInt32();
                int shaLen = br.ReadInt32();
                if (magic != AiPendingMagic || version != AiPendingFormatVersion || payloadLen < 0 || shaLen != TablePayloadSha256.SizeBytes)
                {
                    return false;
                }

                byte[] expectedSha = br.ReadBytes(shaLen);
                byte[] payload = br.ReadBytes(payloadLen);
                if (expectedSha.Length != shaLen || payload.Length != payloadLen || ms.Position != ms.Length)
                {
                    return false;
                }

                byte[] actualSha = TablePayloadSha256.Compute(payload).ToArray();
                if (!actualSha.AsSpan().SequenceEqual(expectedSha))
                {
                    return false;
                }

                using var pms = new MemoryStream(payload, writable: false);
                using var pr = new BinaryReader(pms);
                generation = pr.ReadUInt64();
                if (generation == 0UL)
                {
                    return false;
                }

                int count = pr.ReadInt32();
                if (count < 0 || count > 64)
                {
                    return false;
                }

                var list = new List<AiWindowBinding>(count);
                for (int i = 0; i < count; i++)
                {
                    string sessionId = pr.ReadString();
                    string roundId = pr.ReadString();
                    int seat = pr.ReadInt32();
                    var kind = (AiEncodingWindowKind)pr.ReadByte();
                    var phase = (RoundPhase)pr.ReadByte();
                    var stateVersion = new StateVersion(pr.ReadUInt64());
                    long controlEpoch = pr.ReadInt64();
                    var ownerEpoch = new OwnerEpoch(pr.ReadUInt64());
                    long recoveryGen = pr.ReadInt64();
                    string? decisionId = ReadNullableString(pr);
                    string? offerId = ReadNullableString(pr);
                    string? windowId = ReadNullableString(pr);
                    long? decisionDeadline = ReadNullableInt64(pr);
                    long? offerDeadline = ReadNullableInt64(pr);
                    bool allowTakeoverPaidCheats = pr.ReadBoolean();
                    string? scopeStr = ReadNullableString(pr);
                    string? reqStr = ReadNullableString(pr);
                    string? api = ReadNullableString(pr);
                    bool hasDigest = pr.ReadBoolean();
                    TablePayloadSha256? digest = null;
                    if (hasDigest)
                    {
                        int digestLen = pr.ReadInt32();
                        if (digestLen != TablePayloadSha256.SizeBytes)
                        {
                            return false;
                        }

                        byte[] digestBytes = pr.ReadBytes(digestLen);
                        if (digestBytes.Length != digestLen)
                        {
                            return false;
                        }

                        digest = new TablePayloadSha256(digestBytes);
                    }

                    list.Add(new AiWindowBinding(
                        sessionId,
                        roundId,
                        seat,
                        kind,
                        phase,
                        stateVersion,
                        controlEpoch,
                        ownerEpoch,
                        recoveryGen,
                        decisionId,
                        offerId,
                        windowId,
                        decisionDeadline,
                        offerDeadline,
                        allowTakeoverPaidCheats,
                        string.IsNullOrEmpty(scopeStr) ? null : new RequestScopeId(scopeStr!),
                        string.IsNullOrEmpty(reqStr) ? null : new RequestId(reqStr!),
                        api,
                        digest));
                }

                if (pms.Position != pms.Length)
                {
                    return false;
                }

                entries = list;
                return true;
            }
            catch
            {
                entries = null;
                return false;
            }
        }

        private static void WriteNullableString(BinaryWriter writer, string? value)
        {
            if (value == null)
            {
                writer.Write(false);
            }
            else
            {
                writer.Write(true);
                writer.Write(value);
            }
        }

        private static string? ReadNullableString(BinaryReader reader) =>
            reader.ReadBoolean() ? reader.ReadString() : null;

        private static void WriteNullableInt64(BinaryWriter writer, long? value)
        {
            if (value.HasValue)
            {
                writer.Write(true);
                writer.Write(value.Value);
            }
            else
            {
                writer.Write(false);
            }
        }

        private static long? ReadNullableInt64(BinaryReader reader) =>
            reader.ReadBoolean() ? reader.ReadInt64() : (long?)null;

        public static async ValueTask<LocalTableStore> OpenAsync(
            LocalTableHostOptions options,
            ITableClock clock,
            ILocalFileSystem? files,
            CancellationToken cancellationToken)
        {
            if (options == null)
            {
                throw new ArgumentNullException(nameof(options));
            }

            string directory = LocalTableHostPaths.ResolveSaveDirectory(options.SaveDirectory);
            ILocalFileSystem actualFiles = files ?? new SystemLocalFileSystem();
            var store = new LocalTableStore(options, clock, actualFiles, directory);
            await store.OpenCoreAsync(cancellationToken).ConfigureAwait(false);
            return store;
        }

        private async ValueTask OpenCoreAsync(CancellationToken cancellationToken)
        {
            _files.CreateDirectory(_saveDirectory);

            try
            {
                _lockStream = _files.OpenExclusive(_lockPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "The local table is already open by another host: " + exception.Message,
                    exception);
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                LocalSave? loaded = LoadEnvelopeWithRecovery();
                if (loaded == null)
                {
                    return;
                }

                if (loaded.RulesetVersion != _options.RulesetVersion)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.CorruptState,
                        "The local save ruleset " + loaded.RulesetVersion.ToString(CultureInfo.InvariantCulture) +
                        " does not match the requested ruleset " + _options.RulesetVersion.ToString(CultureInfo.InvariantCulture) + ".");
                }

                if (!string.Equals(loaded.RoomId, _options.RoomId, StringComparison.Ordinal))
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.CorruptState,
                        "The local save room id does not match the requested room.");
                }

                _save = loaded;
                await HydrateInnerStoreAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                ReleaseLock();
                throw;
            }
        }

        private LocalSave? LoadEnvelopeWithRecovery()
        {
            // "TryLoad returned null without an error" means only that the file did not exist
            // at read time. It must never be conflated with "there is no durable state": a
            // valid previous copy next to a missing primary is exactly the recoverable case.
            bool primaryPresent = _files.FileExists(_primaryPath);
            bool backupPresent = _files.FileExists(_backupPath);
            if (!primaryPresent && !backupPresent)
            {
                // No durable copy exists: this is a legitimate first launch of the room.
                return null;
            }

            LocalSave? primary = null;
            string? primaryError = null;
            if (primaryPresent)
            {
                primary = TryLoad(_primaryPath, out primaryError);
                if (primary != null)
                {
                    return primary;
                }
            }

            LocalSave? backup = null;
            string? backupError = null;
            if (backupPresent)
            {
                backup = TryLoad(_backupPath, out backupError);
            }

            if (backup == null)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "The local save has no usable copy. primaryPresent=" + primaryPresent +
                    " primary=" + (primaryError ?? "none") +
                    " backupPresent=" + backupPresent +
                    " backup=" + (backupError ?? "none"));
            }

            // The primary is missing/corrupt but the previous copy is valid: publish it through
            // same-volume renames, never an in-place partial copy.
            byte[] bytes = LocalSaveCodec.EncodeEnvelope(backup);
            string tmp = NewTempPath();
            WriteTemporary(tmp, bytes);
            string corrupt = _primaryPath + ".corrupt." + Guid.NewGuid().ToString("N");
            bool quarantined = false;
            try
            {
                if (_files.FileExists(_primaryPath))
                {
                    _files.Move(_primaryPath, corrupt);
                    quarantined = true;
                }

                _files.Move(tmp, _primaryPath);
                if (quarantined)
                {
                    _files.Delete(corrupt);
                }
            }
            catch (Exception exception)
            {
                TryDelete(tmp);
                if (quarantined && !_files.FileExists(_primaryPath))
                {
                    try
                    {
                        _files.Move(corrupt, _primaryPath);
                    }
                    catch
                    {
                        // The verified backup is still present; a later open can retry.
                    }
                }

                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The previous local save is valid but could not be published as primary: " + exception.Message,
                    exception);
            }

            return backup;
        }

        private LocalSave? TryLoad(string path, out string? error)
        {
            error = null;
            if (!_files.FileExists(path))
            {
                return null;
            }

            LocalSave save;
            try
            {
                byte[] bytes = _files.ReadAllBytes(path);
                save = LocalSaveCodec.DecodeEnvelope(bytes);
            }
            catch (InvalidDataException exception) when (
                exception.Message.IndexOf("not supported", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // A readable but newer envelope is not corruption. Falling back to an older
                // previous copy would silently roll the authoritative state backwards.
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "The local save format/version is not supported by this host: " + exception.Message,
                    exception);
            }
            catch (IOException exception)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The local save is temporarily unreadable; it is not treated as corruption: " + exception.Message,
                    exception);
            }
            catch (UnauthorizedAccessException exception)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The local save cannot be read due to a transient permission failure: " + exception.Message,
                    exception);
            }
            catch (Exception exception) when (
                exception is InvalidDataException ||
                exception is ArgumentException)
            {
                error = exception.GetType().Name + ": " + exception.Message;
                return null;
            }

            if (!TryVerifyBaseCheckpoint(save, out error))
            {
                return null;
            }

            return save;
        }

        private static bool TryVerifyBaseCheckpoint(LocalSave save, out string? error)
        {
            error = null;
            TableCheckpoint checkpoint;
            try
            {
                checkpoint = LocalSaveCodec.DecodeCheckpoint(save.BaseCheckpointBlob);
            }
            catch (Exception exception) when (
                exception is InvalidDataException ||
                exception is ArgumentException ||
                exception is InvalidOperationException)
            {
                error = exception.GetType().Name + ": " + exception.Message;
                return false;
            }

            if (checkpoint.StatePayloadSha256 != TablePayloadSha256.Compute(checkpoint.StatePayload) ||
                checkpoint.ControlPayloadSha256 != TablePayloadSha256.Compute(checkpoint.ControlPayload) ||
                checkpoint.TimingPayloadSha256 != TablePayloadSha256.Compute(checkpoint.TimingPayload) ||
                (checkpoint.CheatPayload != null &&
                 (!checkpoint.CheatPayloadSha256.HasValue ||
                  checkpoint.CheatPayloadSha256.Value != TablePayloadSha256.Compute(checkpoint.CheatPayload))) ||
                (checkpoint.CommittedFactsPayload != null &&
                 (!checkpoint.CommittedFactsPayloadSha256.HasValue ||
                  checkpoint.CommittedFactsPayloadSha256.Value != TablePayloadSha256.Compute(checkpoint.CommittedFactsPayload))))
            {
                error = "InvalidDataException: Checkpoint payload SHA-256 verification failed.";
                return false;
            }

            if (!TableCheckpointValidator.TryValidate(checkpoint, out string reasonCode, out string detail))
            {
                error = "InvalidDataException: " + reasonCode + ": " + detail;
                return false;
            }

            return true;
        }

        private async ValueTask HydrateInnerStoreAsync(CancellationToken cancellationToken)
        {
            LocalSave save = _save ?? throw new InvalidOperationException("No save is loaded.");
            TableCheckpoint checkpoint = LocalSaveCodec.DecodeCheckpoint(save.BaseCheckpointBlob);
            _scopes = new InMemoryRequestScopeAuthority();
            _inner = new InMemoryTableStore(_replayClock, _scopes);
            await _inner.CreateRoomAsync(checkpoint, cancellationToken).ConfigureAwait(false);
            if (save.CurrentState.CheatBound)
            {
                _inner.SetCheatBindingForTest(save.RoomId, save.CurrentState.CheatVersion, save.CurrentState.CheatFingerprint);
            }

            TableLeaseAcquireResult acquired = await _inner.AcquireAsync(
                save.RoomId,
                _options.OwnerInstanceId,
                TimeSpan.FromDays(36500),
                cancellationToken).ConfigureAwait(false);
            if (!acquired.Acquired || acquired.Lease == null)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "The local lease could not be acquired during hydration: " + acquired.Detail);
            }

            _leaseAcquired = true;
            _leaseOwner = _options.OwnerInstanceId;
            _leaseEpoch = acquired.Lease.OwnerEpoch;
            _leaseExpiresUtcMs = acquired.Lease.ExpiresAtUtcMs;

            var replayedScopes = new List<RequestScopeId>();
            if (_scopes != null)
            {
                foreach (TableDurableReceipt receipt in save.Receipts.Values)
                {
                    if (_scopes.ReadScopeForCommit(receipt.ScopeId) == null)
                    {
                        _scopes.Issue(
                            receipt.AccountId,
                            TableScopeRole.Player,
                            save.RoomId,
                            receipt.CreatedAtUtcMs,
                            receipt.ExpiresAtUtcMs,
                            receipt.ScopeId.Value);
                        replayedScopes.Add(receipt.ScopeId);
                    }
                }
            }

            for (int i = 0; i < save.Operations.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (save.Operations[i].ExpectedStateVersion < checkpoint.StateVersion.Value)
                {
                    continue;
                }
                TableDurableCommitResult result = await ReplayOperationAsync(save.Operations[i], replayedScopes, cancellationToken)
                    .ConfigureAwait(false);
                if (!result.IsCommitted && !result.IsReplayed)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.CorruptState,
                        "Replay operation " + i.ToString(CultureInfo.InvariantCulture) + " (" +
                        save.Operations[i].Kind + ") was rejected: " + result.ReasonCode + " " + result.Detail);
                }
            }

            TableStateRow? innerState = await _inner.LoadStateAsync(save.RoomId, cancellationToken).ConfigureAwait(false);
            if (innerState == null ||
                innerState.StateVersion != save.CurrentState.StateVersion ||
                innerState.LastEventSeq != save.CurrentState.LastEventSeq ||
                innerState.ControlVersion != save.CurrentState.ControlVersion ||
                innerState.TimingVersion != save.CurrentState.TimingVersion)
            {
                var operationParts = new List<string>(save.Operations.Count);
                for (int i = 0; i < save.Operations.Count; i++)
                {
                    LocalDurableOperation operation = save.Operations[i];
                    operationParts.Add(
                        operation.Kind + "@" +
                        operation.ExpectedStateVersion.ToString(CultureInfo.InvariantCulture) +
                        "/t" + operation.ExpectedTimingVersion.ToString(CultureInfo.InvariantCulture));
                }

                string operations = string.Join(",", operationParts);
                throw new LocalTableException(
                    LocalTableErrorKind.CorruptState,
                    "Replayed store state does not match the persisted state row. " +
                    "inner=" + DescribeState(innerState) +
                    " saved=" + DescribeState(save.CurrentState) +
                    " checkpoint(v=" + checkpoint.StateVersion.Value.ToString(CultureInfo.InvariantCulture) +
                    ",seq=" + checkpoint.LastEventSeq.Value.ToString(CultureInfo.InvariantCulture) +
                    ",ctrl=" + checkpoint.ControlVersion.ToString(CultureInfo.InvariantCulture) +
                    ",timing=" + checkpoint.TimingVersion.ToString(CultureInfo.InvariantCulture) + ")" +
                    " ops=" + save.Operations.Count.ToString(CultureInfo.InvariantCulture) +
                    "[" + operations + "]");
            }
            _replayClock.SetOverrideUtc(null);
            ulong finishNow = (ulong)Math.Max(0L, _clock.UtcNowMs);
            if (_scopes != null)
            {
                foreach (RequestScopeId replayedScopeId in replayedScopes)
                {
                    TableScopeRecord? rec = _scopes.ReadScopeForCommit(replayedScopeId);
                    ulong revokeAt = rec != null && rec.IssuedAtUtcMs > finishNow ? rec.IssuedAtUtcMs : finishNow;
                    _scopes.Revoke(replayedScopeId, revokeAt);
                }
            }
            TableLeaseRenewResult renewed = await _inner.RenewAsync(
                save.RoomId,
                _options.OwnerInstanceId,
                _leaseEpoch,
                _options.LeaseDuration,
                cancellationToken).ConfigureAwait(false);
            if (renewed.Renewed && renewed.Lease != null)
            {
                _leaseExpiresUtcMs = renewed.Lease.ExpiresAtUtcMs;
            }
        }

        private static string DescribeState(TableStateRow? state)
        {
            return state == null
                ? "<null>"
                : "(v=" + state.StateVersion.Value.ToString(CultureInfo.InvariantCulture) +
                  ",seq=" + state.LastEventSeq.Value.ToString(CultureInfo.InvariantCulture) +
                  ",ctrl=" + state.ControlVersion.ToString(CultureInfo.InvariantCulture) +
                  ",timing=" + state.TimingVersion.ToString(CultureInfo.InvariantCulture) + ")";
        }

        private static string DescribeState(LocalSaveState state)
        {
            return "(v=" + state.StateVersion.Value.ToString(CultureInfo.InvariantCulture) +
                   ",seq=" + state.LastEventSeq.Value.ToString(CultureInfo.InvariantCulture) +
                   ",ctrl=" + state.ControlVersion.ToString(CultureInfo.InvariantCulture) +
                   ",timing=" + state.TimingVersion.ToString(CultureInfo.InvariantCulture) + ")";
        }

        private async ValueTask<TableDurableCommitResult> ReplayOperationAsync(
            LocalDurableOperation operation,
            List<RequestScopeId> replayedScopes,
            CancellationToken cancellationToken)
        {
            InMemoryTableStore inner = _inner!;
            string room = _options.RoomId;
            string owner = _options.OwnerInstanceId;
            OwnerEpoch epoch = _leaseEpoch;
            switch (operation.Kind)
            {
                case LocalOperationKind.Commit:
                {
                    if (!operation.InternalCommand && operation.Receipt != null && _scopes != null)
                    {
                        if (_scopes.ReadScopeForCommit(operation.Receipt.ScopeId) == null)
                        {
                            _scopes.Issue(
                                operation.Receipt.AccountId,
                                TableScopeRole.Player,
                                room,
                                operation.Receipt.CreatedAtUtcMs,
                                operation.Receipt.ExpiresAtUtcMs,
                                operation.Receipt.ScopeId.Value);
                            replayedScopes.Add(operation.Receipt.ScopeId);
                        }
                    }

                    TableCheckpoint? checkpoint = operation.CheckpointBlob == null
                        ? null
                        : LocalSaveCodec.DecodeCheckpoint(operation.CheckpointBlob);
                    TableTimingCheckpoint? timing = operation.TimingPayload == null
                        ? null
                        : TableTimingCheckpointCodec.Decode(operation.TimingPayload);
                    var request = new TableDurableCommitRequest(
                        room,
                        owner,
                        epoch,
                        new StateVersion(operation.ExpectedStateVersion),
                        operation.Receipt,
                        operation.InternalCommand,
                        operation.Events,
                        operation.Journal,
                        operation.Outbox,
                        checkpoint,
                        operation.NextStatePayload,
                        operation.NextStateFingerprint,
                        operation.Terminal,
                        timing,
                        operation.TimingVersion,
                        operation.CommittedFactsPayload,
                        operation.CommittedFactsPayloadSha256,
                        operation.NextCheatVersion,
                        operation.NextCheatFingerprint);

                    if (operation.Receipt != null && operation.Receipt.CreatedAtUtcMs > 0)
                    {
                        _replayClock.SetOverrideUtc((long)operation.Receipt.CreatedAtUtcMs);
                    }

                    try
                    {
                        return await inner.CommitAsync(request, cancellationToken).ConfigureAwait(false);
                    }
                    finally
                    {
                        _replayClock.SetOverrideUtc(null);
                    }
                }

                case LocalOperationKind.SaveCheckpoint:
                {
                    TableCheckpoint checkpoint = LocalSaveCodec.DecodeCheckpoint(operation.CheckpointBlob!);
                    var fence = new TableCheckpointFence(
                        room,
                        owner,
                        epoch,
                        new StateVersion(operation.ExpectedStateVersion),
                        operation.ExpectedControlVersion,
                        operation.ExpectedTimingVersion);
                    return await inner.SaveCheckpointAsync(checkpoint, fence, cancellationToken).ConfigureAwait(false);
                }

                case LocalOperationKind.CommitControl:
                {
                    TableCheckpoint checkpoint = LocalSaveCodec.DecodeCheckpoint(operation.CheckpointBlob!);
                    var request = new TableControlCommitRequest(
                        room,
                        epoch,
                        operation.ExpectedControlVersion,
                        operation.ExpectedControlVersion + 1,
                        new StateVersion(operation.ExpectedStateVersion),
                        operation.RoundId ?? string.Empty,
                        operation.ControlChange!,
                        owner);
                    return await inner.CommitControlAsync(request, checkpoint, cancellationToken).ConfigureAwait(false);
                }

                case LocalOperationKind.AppendTiming:
                {
                    TableTimingCheckpoint timing = TableTimingCheckpointCodec.Decode(operation.TimingPayload!);
                    var request = new TableTimingAppendRequest(
                        room,
                        owner,
                        epoch,
                        new StateVersion(operation.ExpectedStateVersion),
                        operation.ExpectedControlVersion,
                        operation.ExpectedTimingVersion,
                        timing);
                    return await inner.AppendTimingAsync(request, cancellationToken).ConfigureAwait(false);
                }

                case LocalOperationKind.AppendAudit:
                    return TableDurableCommitResult.Committed(null);

                default:
                    return TableDurableCommitResult.Failed("LOCAL_BAD_OP", "Unknown local operation.");
            }
        }

        public ValueTask CreateRoomAsync(TableCheckpoint initialCheckpoint, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (_save != null)
                {
                    throw new LocalTableException(LocalTableErrorKind.CorruptState, "The local room already exists.");
                }

                if (initialCheckpoint == null)
                {
                    throw new ArgumentNullException(nameof(initialCheckpoint));
                }

                EnsureInner();
                _inner!.CreateRoomAsync(initialCheckpoint, cancellationToken).AsTask().GetAwaiter().GetResult();
                EnsureLeaseAcquired();

                var save = new LocalSave
                {
                    FileFormatVersion = 1,
                    RoomId = _options.RoomId,
                    Origin = LocalSaveOrigin.Local,
                    RulesetVersion = _options.RulesetVersion
                };
                ApplyCheckpointToSave(save, initialCheckpoint, initialCheckpoint.TimingVersion);
                save.CurrentState.ControlEpoch = _leaseEpoch.Value;
                save.CurrentState.StateVersion = initialCheckpoint.StateVersion;
                save.CurrentState.LastEventSeq = initialCheckpoint.LastEventSeq;
                save.CurrentState.StateFingerprint = initialCheckpoint.StateFingerprint;
                save.CurrentState.StateHash = initialCheckpoint.StatePayloadSha256;
                save.CurrentState.CheatVersion = 0L;
                save.CurrentState.CheatFingerprint = 0UL;
                save.CurrentState.CheatBound = false;
                PersistOrThrow(save, cancellationToken);
                _save = save;
                return default;
            }
        }

        public ValueTask<TableStateRow?> LoadStateAsync(string roomId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                if (_save == null)
                {
                    return new ValueTask<TableStateRow?>((TableStateRow?)null);
                }

                ulong now = NowUtc();
                return new ValueTask<TableStateRow?>(
                    _save.CurrentState.ToStateRow(_save.RoomId, _save.RulesetVersion, now));
            }
        }

        public ValueTask<TableCheckpoint?> LoadCheckpointAsync(string roomId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                if (_save == null)
                {
                    return new ValueTask<TableCheckpoint?>((TableCheckpoint?)null);
                }

                return new ValueTask<TableCheckpoint?>(LocalSaveCodec.DecodeCheckpoint(_save.BaseCheckpointBlob));
            }
        }

        public ValueTask<TableTimingJournalRecord?> LoadTimingAsync(string roomId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                if (_save == null)
                {
                    return new ValueTask<TableTimingJournalRecord?>((TableTimingJournalRecord?)null);
                }

                TableTimingCheckpoint timing = TableTimingCheckpointCodec.Decode(_save.LatestTimingPayload);
                var record = new TableTimingJournalRecord(
                    _save.RoomId,
                    _save.CurrentState.TimingVersion,
                    _save.CurrentState.StateVersion,
                    _save.CurrentState.ControlVersion,
                    timing.BootId,
                    timing.CapturedAtUtcMs,
                    timing.CapturedMonotonicMillis,
                    timing);
                return new ValueTask<TableTimingJournalRecord?>(record);
            }
        }

        public ValueTask<TableCommittedFactsSnapshot?> LoadCommittedFactsAsync(
            string roomId,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                if (_save?.LatestCommittedFactsPayload == null)
                {
                    return new ValueTask<TableCommittedFactsSnapshot?>((TableCommittedFactsSnapshot?)null);
                }

                return new ValueTask<TableCommittedFactsSnapshot?>(
                    new TableCommittedFactsSnapshot(
                        _save.LatestCommittedFactsPayload,
                        _save.LatestCommittedFactsPayloadSha256!.Value));
            }
        }

        public ValueTask<TableDurableCommitResult> AppendTimingAsync(
            TableTimingAppendRequest request,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (request == null)
                {
                    throw new ArgumentNullException(nameof(request));
                }

                EnsureRoom(request.RoomId);
                TableDurableCommitResult result = _inner!
                    .AppendTimingAsync(request, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (!result.IsCommitted)
                {
                    return new ValueTask<TableDurableCommitResult>(result);
                }

                LocalSave candidate = _save!.DeepCloneForCandidate();
                byte[] timingBytes = TableTimingCheckpointCodec.Encode(request.Timing);
                candidate.LatestTimingPayload = timingBytes;
                candidate.LatestTimingPayloadSha256 = TablePayloadSha256.Compute(timingBytes);
                candidate.CurrentState.TimingVersion = checked(_save.CurrentState.TimingVersion + 1L);
                var operation = new LocalDurableOperation
                {
                    Kind = LocalOperationKind.AppendTiming,
                    OwnerInstance = request.OwnerInstance,
                    ExpectedOwnerEpoch = request.ExpectedOwnerEpoch.Value,
                    ExpectedStateVersion = request.ExpectedStateVersion.Value,
                    ExpectedControlVersion = request.ExpectedControlVersion,
                    ExpectedTimingVersion = request.ExpectedTimingVersion,
                    TimingPayload = timingBytes
                };
                candidate.Operations.Add(operation);
                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _pendingReceiptDigest = null;
                }

                return CompleteWrite(write, candidate, result);
            }
        }

        public ValueTask<TableDurableCommitResult> SaveCheckpointAsync(
            TableCheckpoint checkpoint,
            TableCheckpointFence fence,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (checkpoint == null)
                {
                    throw new ArgumentNullException(nameof(checkpoint));
                }

                if (fence == null)
                {
                    throw new ArgumentNullException(nameof(fence));
                }

                EnsureRoom(checkpoint.RoomId);
                TableDurableCommitResult result = _inner!
                    .SaveCheckpointAsync(checkpoint, fence, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (!result.IsCommitted)
                {
                    return new ValueTask<TableDurableCommitResult>(result);
                }

                LocalSave candidate = _save!.DeepCloneForCandidate();
                ApplyCheckpointToSave(candidate, checkpoint, checkpoint.TimingVersion);
                candidate.Operations.Clear();
                candidate.CommandJournals.Clear();
                candidate.EventJournals.Clear();
                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _pendingReceiptDigest = null;
                }

                return CompleteWrite(write, candidate, result);
            }
        }

        public ValueTask<TableDurableCommitResult> CommitControlAsync(
            TableControlCommitRequest request,
            TableCheckpoint checkpoint,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (request == null)
                {
                    throw new ArgumentNullException(nameof(request));
                }

                if (checkpoint == null)
                {
                    throw new ArgumentNullException(nameof(checkpoint));
                }

                EnsureRoom(request.RoomId);
                TableDurableCommitResult result = _inner!
                    .CommitControlAsync(request, checkpoint, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (!result.IsCommitted)
                {
                    return new ValueTask<TableDurableCommitResult>(result);
                }

                LocalSave candidate = _save!.DeepCloneForCandidate();
                ApplyCheckpointToSave(candidate, checkpoint, checkpoint.TimingVersion);
                candidate.CurrentState.ControlVersion = checkpoint.ControlVersion;
                candidate.Operations.Clear();
                candidate.CommandJournals.Clear();
                candidate.EventJournals.Clear();
                string? pendingControlKey = null;
                PendingControlResult? pendingControl = null;
                TableControlEvent change = request.Change;
                foreach (KeyValuePair<string, PendingControlResult> pair in _pendingControlResults)
                {
                    PendingControlResult candidateControl = pair.Value;
                    if (candidateControl.Seat == change.Seat &&
                        candidateControl.ChangeKind == change.Kind &&
                        change.PreviousEpoch.HasValue &&
                        candidateControl.ExpectedEpoch == change.PreviousEpoch.Value)
                    {
                        pendingControlKey = pair.Key;
                        pendingControl = candidateControl;
                        break;
                    }
                }

                if (pendingControl != null)
                {
                    candidate.ControlResults[pendingControlKey!] = new LocalControlRecord(
                        candidate.CurrentState.StateVersion.Value,
                        pendingControl.Digest,
                        pendingControl.Kind);
                }

                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _pendingReceiptDigest = null;
                    if (pendingControlKey != null)
                    {
                        _pendingControlResults.Remove(pendingControlKey);
                    }
                }

                return CompleteWrite(write, candidate, result);
            }
        }

        public ValueTask<IReadOnlyList<TableEventRecord>> LoadEventsAfterAsync(
            string roomId,
            EventSeq afterSeq,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                var copy = new List<TableEventRecord>();
                if (_save != null)
                {
                    TableCheckpoint cp = LocalSaveCodec.DecodeCheckpoint(_save.BaseCheckpointBlob);
                    if (cp.CommittedHistoryPayload != null)
                    {
                        IReadOnlyList<TableEventRecord> history = TableCommittedHistoryCodec.Decode(cp.CommittedHistoryPayload);
                        for (int i = 0; i < history.Count; i++)
                        {
                            if (history[i].Seq.Value > afterSeq.Value)
                            {
                                copy.Add(history[i]);
                            }
                        }
                    }

                    for (int i = 0; i < _save.EventJournals.Count; i++)
                    {
                        if (_save.EventJournals[i].Seq.Value > afterSeq.Value &&
                            (cp.CommittedHistoryPayload == null || _save.EventJournals[i].Seq.Value > cp.LastEventSeq.Value))
                        {
                            copy.Add(_save.EventJournals[i]);
                        }
                    }
                }

                return new ValueTask<IReadOnlyList<TableEventRecord>>(copy);
            }
        }

        public ValueTask<IReadOnlyList<TableCommandJournalRecord>> LoadCommandsAfterAsync(
            string roomId,
            StateVersion afterVersion,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                var copy = new List<TableCommandJournalRecord>();
                if (_save != null)
                {
                    for (int i = 0; i < _save.CommandJournals.Count; i++)
                    {
                        if (_save.CommandJournals[i].CommandVersion.CompareTo(afterVersion) > 0)
                        {
                            copy.Add(_save.CommandJournals[i]);
                        }
                    }
                }

                return new ValueTask<IReadOnlyList<TableCommandJournalRecord>>(copy);
            }
        }

        public ValueTask<TableDurableCommitResult> CommitAsync(
            TableDurableCommitRequest request,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (request == null)
                {
                    throw new ArgumentNullException(nameof(request));
                }

                EnsureRoom(request.RoomId);

                if (request.Receipt != null && _save != null)
                {
                    string receiptKey = ReceiptKey(request.Receipt.AccountId, request.Receipt.ScopeId, request.Receipt.RequestId);
                    if (_save.Receipts.TryGetValue(receiptKey, out TableDurableReceipt? existingReceipt))
                    {
                        if (existingReceipt.Matches(request.Receipt.Api, request.Receipt.PayloadSha256))
                        {
                            return new ValueTask<TableDurableCommitResult>(
                                TableDurableCommitResult.Replayed(existingReceipt));
                        }

                        return new ValueTask<TableDurableCommitResult>(
                            TableDurableCommitResult.Conflict("The same request id was used with a different API/payload."));
                    }
                }

                TableDurableCommitResult result = _inner!
                    .CommitAsync(request, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (result.IsReplayed || !result.IsCommitted)
                {
                    return new ValueTask<TableDurableCommitResult>(result);
                }

                LocalSave candidate = _save!.DeepCloneForCandidate();
                ApplyCommitToSave(candidate, request);
                ApplyCommittedFuritenToSave(candidate, request);
                if (request.Checkpoint != null)
                {
                    candidate.Operations.Clear();
                }

                (string AccountId, RequestScopeId ScopeId, RequestId RequestId, string Digest)? pendingDigest =
                    _pendingReceiptDigest;
                if (pendingDigest.HasValue)
                {
                    candidate.ReceiptDigests[ReceiptKey(
                        pendingDigest.Value.AccountId,
                        pendingDigest.Value.ScopeId,
                        pendingDigest.Value.RequestId)] = pendingDigest.Value.Digest;
                }
                var operation = new LocalDurableOperation
                {
                    Kind = LocalOperationKind.Commit,
                    OwnerInstance = request.OwnerInstance,
                    ExpectedOwnerEpoch = request.ExpectedOwnerEpoch.Value,
                    ExpectedStateVersion = request.ExpectedStateVersion.Value,
                    Receipt = request.Receipt,
                    InternalCommand = request.InternalCommand,
                    Events = new List<TableEventRecord>(request.Events),
                    Journal = request.CommandJournal,
                    Outbox = new List<TableSettlementOutboxRecord>(request.Outbox),
                    CheckpointBlob = request.Checkpoint == null ? null : LocalSaveCodec.EncodeCheckpoint(request.Checkpoint),
                    NextStatePayload = request.NextStatePayload,
                    NextStateFingerprint = request.NextStateFingerprint,
                    Terminal = request.Terminal,
                    TimingPayload = request.Timing == null ? null : TableTimingCheckpointCodec.Encode(request.Timing),
                    TimingVersion = request.TimingVersion,
                    CommittedFactsPayload = request.CommittedFactsPayload,
                    CommittedFactsPayloadSha256 = request.CommittedFactsPayloadSha256,
                    NextCheatVersion = request.NextCheatVersion,
                    NextCheatFingerprint = request.NextCheatFingerprint
                };
                if (request.Checkpoint == null)
                {
                    candidate.Operations.Add(operation);
                }

                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _pendingReceiptDigest = null;
                }

                return CompleteWrite(write, candidate, result);
            }
        }

        public ValueTask AppendRecoveryAuditAsync(TableRecoveryAuditRecord audit, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                if (audit == null)
                {
                    throw new ArgumentNullException(nameof(audit));
                }

                EnsureRoom(audit.RoomId);
                _inner!.AppendRecoveryAuditAsync(audit, cancellationToken).AsTask().GetAwaiter().GetResult();
                LocalSave candidate = _save!.DeepCloneForCandidate();
                candidate.RecoveryAudits.Add(audit);
                candidate.Operations.Add(new LocalDurableOperation
                {
                    Kind = LocalOperationKind.AppendAudit,
                    OwnerInstance = _options.OwnerInstanceId,
                    ExpectedOwnerEpoch = _leaseEpoch.Value,
                    ExpectedStateVersion = _save.CurrentState.StateVersion.Value,
                    ExpectedControlVersion = _save.CurrentState.ControlVersion,
                    ExpectedTimingVersion = _save.CurrentState.TimingVersion,
                    Audit = audit
                });
                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _save = candidate;
                }
                else if (write.Verdict == LocalWriteVerdict.OutcomeUnknown)
                {
                    _faulted = true;
                    throw new LocalTableException(LocalTableErrorKind.Unavailable, write.Detail);
                }
                else
                {
                    throw new LocalTableException(LocalTableErrorKind.Unavailable, write.Detail);
                }

                return default;
            }
        }

        public ValueTask<IReadOnlyList<TableRecoveryAuditRecord>> LoadRecoveryAuditsAsync(
            string roomId,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                EnsureRoom(roomId);
                cancellationToken.ThrowIfCancellationRequested();
                return new ValueTask<IReadOnlyList<TableRecoveryAuditRecord>>(
                    _save == null ? Array.Empty<TableRecoveryAuditRecord>() : new List<TableRecoveryAuditRecord>(_save.RecoveryAudits));
            }
        }

        public ValueTask<TableDurableReceipt?> TryGetAsync(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string key = ReceiptKey(accountId, scopeId, requestId);
                if (!_faulted && _save != null)
                {
                    if (_save.Receipts.TryGetValue(key, out TableDurableReceipt? receipt))
                    {
                        return new ValueTask<TableDurableReceipt?>((TableDurableReceipt?)receipt);
                    }

                    return new ValueTask<TableDurableReceipt?>((TableDurableReceipt?)null);
                }

                if (_faulted)
                {
                    // Never answer an unknown commit from the stale in-memory envelope. Read the
                    // physically committed primary (or, only when it is genuinely corrupt, the
                    // previous copy) and report an unknown result when that evidence is missing.
                    LocalSave? disk = null;
                    if (_files.FileExists(_primaryPath))
                    {
                        disk = TryLoad(_primaryPath, out string? primaryError);
                        if (disk == null)
                        {
                            disk = _files.FileExists(_backupPath)
                                ? TryLoad(_backupPath, out _)
                                : null;
                            if (disk == null)
                            {
                                throw new LocalTableException(
                                    LocalTableErrorKind.Unavailable,
                                    "The committed primary is unreadable and the previous copy cannot prove the receipt: " +
                                    primaryError);
                            }
                        }
                    }
                    else if (_files.FileExists(_backupPath))
                    {
                        disk = TryLoad(_backupPath, out _);
                        if (disk == null)
                        {
                            throw new LocalTableException(
                                LocalTableErrorKind.Unavailable,
                                "The committed primary is missing and the previous copy is unreadable.");
                        }
                    }

                    if (disk == null)
                    {
                        return new ValueTask<TableDurableReceipt?>((TableDurableReceipt?)null);
                    }

                    if (disk.Receipts.TryGetValue(key, out TableDurableReceipt? diskReceipt))
                    {
                        return new ValueTask<TableDurableReceipt?>((TableDurableReceipt?)diskReceipt);
                    }

                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "The disk evidence does not contain the queried receipt; the outcome remains unknown.");
                }

                return new ValueTask<TableDurableReceipt?>((TableDurableReceipt?)null);
            }
        }

        internal void PrepareReceiptDigest(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId,
            string digest)
        {
            lock (_gate)
            {
                _pendingReceiptDigest = string.IsNullOrEmpty(digest)
                    ? null
                    : (accountId, scopeId, requestId, digest);
            }
        }

        internal bool[] LoadTemporaryFuriten()
        {
            lock (_gate)
            {
                return _save == null ? new bool[4] : (bool[])_save.TemporaryFuriten.Clone();
            }
        }

        internal bool[] LoadRiichiFuriten()
        {
            lock (_gate)
            {
                return _save == null ? new bool[4] : (bool[])_save.RiichiFuriten.Clone();
            }
        }

        internal long ControlVersionForTest
        {
            get
            {
                lock (_gate)
                {
                    return _save == null ? 0L : _save.CurrentState.ControlVersion;
                }
            }
        }

        internal LocalControlRecord? GetControlResult(string accountId, RequestScopeId scopeId, RequestId requestId)
        {
            lock (_gate)
            {
                string key = ReceiptKey(accountId, scopeId, requestId);
                return _save != null && _save.ControlResults.TryGetValue(key, out LocalControlRecord? record)
                    ? record
                    : null;
            }
        }

        internal void PrepareControlResult(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId,
            string digest,
            string kind,
            int seat,
            long expectedEpoch,
            TableControlChangeKind changeKind)
        {
            lock (_gate)
            {
                string key = ReceiptKey(accountId, scopeId, requestId);
                if (string.IsNullOrEmpty(digest))
                {
                    _pendingControlResults.Remove(key);
                    return;
                }

                _pendingControlResults[key] = new PendingControlResult(
                    seat,
                    expectedEpoch,
                    changeKind,
                    digest,
                    kind);
            }
        }

        internal void CommitPreparedControlResultOnly(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId)
        {
            lock (_gate)
            {
                string key = ReceiptKey(accountId, scopeId, requestId);
                if (_save == null || !_pendingControlResults.TryGetValue(key, out PendingControlResult? pending))
                {
                    return;
                }

                LocalSave candidate = _save.DeepCloneForCandidate();
                candidate.ControlResults[key] =
                    new LocalControlRecord(
                        candidate.CurrentState.StateVersion.Value,
                        pending.Digest,
                        pending.Kind);
                LocalWriteResult write = Persist(candidate, CancellationToken.None);
                if (write.Verdict != LocalWriteVerdict.Committed)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "The unchanged control result could not be committed.");
                }

                _save = candidate;
                _pendingControlResults.Remove(key);
            }
        }

        internal void ClearPreparedControlResult(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId)
        {
            lock (_gate)
            {
                _pendingControlResults.Remove(ReceiptKey(accountId, scopeId, requestId));
            }
        }

        internal void RecordControlResult(
            string accountId,
            RequestScopeId scopeId,
            RequestId requestId,
            ulong evaluatedStateVersion,
            string digest,
            string kind)
        {
            lock (_gate)
            {
                if (_save == null)
                {
                    return;
                }

                string key = ReceiptKey(accountId, scopeId, requestId);
                LocalSave candidate = _save.DeepCloneForCandidate();
                candidate.ControlResults[key] = new LocalControlRecord(evaluatedStateVersion, digest, kind);
                LocalWriteResult write = Persist(candidate, CancellationToken.None);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _save = candidate;
                }
            }
        }

        internal string? GetReceiptDigest(string accountId, RequestScopeId scopeId, RequestId requestId)
        {
            lock (_gate)
            {
                string key = ReceiptKey(accountId, scopeId, requestId);
                return _save != null && _save.ReceiptDigests.TryGetValue(key, out string? digest)
                    ? digest
                    : null;
            }
        }

        internal void RecordReceiptDigest(string accountId, RequestScopeId scopeId, RequestId requestId, string digest)
        {
            lock (_gate)
            {
                if (_save == null || string.IsNullOrEmpty(digest))
                {
                    return;
                }

                string key = ReceiptKey(accountId, scopeId, requestId);
                if (_save.ReceiptDigests.TryGetValue(key, out string? existing) &&
                    string.Equals(existing, digest, StringComparison.Ordinal))
                {
                    return;
                }

                LocalSave candidate = _save.DeepCloneForCandidate();
                candidate.ReceiptDigests[key] = digest;
                try
                {
                    LocalWriteResult write = Persist(candidate, CancellationToken.None);
                    if (write.Verdict == LocalWriteVerdict.Committed)
                    {
                        _save = candidate;
                    }
                }
                catch
                {
                    // The receipt itself is already durable; digest metadata is best effort.
                }
            }
        }

        /// <summary>
        /// Persists an early-exit rejection receipt with its canonical digest in one
        /// atomic write. The candidate touches only <see cref="LocalSave.Receipts"/>
        /// and <see cref="LocalSave.ReceiptDigests"/> — no state, event or control
        /// change travels with it. Returns the existing durable receipt when the key
        /// already carries one (the caller must replay or conflict; it must never
        /// overwrite a committed outcome); returns null once the given rejection is
        /// durably committed. A failed write throws, so the caller can refuse to
        /// claim durability.
        /// </summary>
        internal TableDurableReceipt? TryCommitRejectedReceipt(TableDurableReceipt receipt, string canonicalDigestHex)
        {
            if (string.IsNullOrEmpty(canonicalDigestHex))
            {
                throw new ArgumentException("A persisted rejection requires its canonical payload digest.", nameof(canonicalDigestHex));
            }

            lock (_gate)
            {
                ThrowIfUnavailable();
                if (_save == null)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "The local table store has no committed save.");
                }

                string key = ReceiptKey(receipt.AccountId, receipt.ScopeId, receipt.RequestId);
                if (_save.Receipts.TryGetValue(key, out TableDurableReceipt? existing))
                {
                    return existing;
                }

                LocalSave candidate = _save.DeepCloneForCandidate();
                candidate.Receipts[key] = receipt;
                candidate.ReceiptDigests[key] = canonicalDigestHex;
                LocalWriteResult write = Persist(candidate, CancellationToken.None);
                if (write.Verdict != LocalWriteVerdict.Committed)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.Unavailable,
                        "The rejected receipt could not be durably committed.");
                }

                _save = candidate;
                return null;
            }
        }

        public ValueTask<TableLeaseAcquireResult> AcquireAsync(
            string roomId,
            string ownerInstance,
            TimeSpan ttl,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                EnsureRoom(roomId);
                if (_leaseAcquired)
                {
                    if (!string.Equals(_leaseOwner, ownerInstance, StringComparison.Ordinal))
                    {
                        return new ValueTask<TableLeaseAcquireResult>(
                            TableLeaseAcquireResult.Held(LeaseSnapshot(), "The local file lease is owned by " + _leaseOwner + "."));
                    }

                    if (NowUtc() >= _leaseExpiresUtcMs)
                    {
                        return new ValueTask<TableLeaseAcquireResult>(
                            TableLeaseAcquireResult.Failed("The local lease expired."));
                    }

                    return new ValueTask<TableLeaseAcquireResult>(TableLeaseAcquireResult.Success(LeaseSnapshot()));
                }

                EnsureInner();
                TableLeaseAcquireResult acquired = _inner!
                    .AcquireAsync(roomId, ownerInstance, ttl, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (acquired.Acquired && acquired.Lease != null)
                {
                    _leaseAcquired = true;
                    _leaseOwner = ownerInstance;
                    _leaseEpoch = acquired.Lease.OwnerEpoch;
                    _leaseExpiresUtcMs = acquired.Lease.ExpiresAtUtcMs;
                }

                return new ValueTask<TableLeaseAcquireResult>(acquired);
            }
        }

        public ValueTask<TableLeaseRenewResult> RenewAsync(
            string roomId,
            string ownerInstance,
            OwnerEpoch expectedEpoch,
            TimeSpan ttl,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                EnsureRoom(roomId);
                if (!_leaseAcquired ||
                    !string.Equals(_leaseOwner, ownerInstance, StringComparison.Ordinal) ||
                    _leaseEpoch != expectedEpoch)
                {
                    return new ValueTask<TableLeaseRenewResult>(
                        TableLeaseRenewResult.Stale("The local lease owner/epoch is stale."));
                }

                TableLeaseRenewResult renewed = _inner!
                    .RenewAsync(roomId, ownerInstance, expectedEpoch, ttl, cancellationToken)
                    .AsTask().GetAwaiter().GetResult();
                if (renewed.Renewed && renewed.Lease != null)
                {
                    _leaseExpiresUtcMs = renewed.Lease.ExpiresAtUtcMs;
                }

                return new ValueTask<TableLeaseRenewResult>(renewed);
            }
        }

        public ValueTask<TableLeaseSnapshot?> GetAsync(string roomId, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureRoom(roomId);
                return new ValueTask<TableLeaseSnapshot?>(
                    _leaseAcquired ? LeaseSnapshot() : (TableLeaseSnapshot?)null);
            }
        }

        public ValueTask<TableSettlementOutboxRecord?> TryGetAsync(
            string matchId,
            int resultVersion,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_save != null)
                {
                    _save.Outbox.TryGetValue(OutboxKey(matchId, resultVersion), out TableSettlementOutboxRecord? record);
                    return new ValueTask<TableSettlementOutboxRecord?>((TableSettlementOutboxRecord?)record);
                }

                return new ValueTask<TableSettlementOutboxRecord?>((TableSettlementOutboxRecord?)null);
            }
        }

        public ValueTask<IReadOnlyList<TableSettlementOutboxRecord>> ListUnpublishedAsync(
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var list = new List<TableSettlementOutboxRecord>();
                if (_save != null)
                {
                    foreach (TableSettlementOutboxRecord record in _save.Outbox.Values)
                    {
                        if (!record.PublishedAtUtcMs.HasValue)
                        {
                            list.Add(record);
                        }
                    }
                }

                return new ValueTask<IReadOnlyList<TableSettlementOutboxRecord>>(list);
            }
        }

        public ValueTask<bool> MarkPublishedAsync(
            string matchId,
            int resultVersion,
            ulong publishedAtUtcMs,
            CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                ThrowIfUnavailable();
                cancellationToken.ThrowIfCancellationRequested();
                string key = OutboxKey(matchId, resultVersion);
                if (_save == null || !_save.Outbox.TryGetValue(key, out TableSettlementOutboxRecord? existing))
                {
                    return new ValueTask<bool>(false);
                }

                LocalSave candidate = _save.DeepCloneForCandidate();
                candidate.Outbox[key] = existing.MarkPublished(publishedAtUtcMs);
                LocalWriteResult write = Persist(candidate, cancellationToken);
                if (write.Verdict == LocalWriteVerdict.Committed)
                {
                    _save = candidate;
                    return new ValueTask<bool>(true);
                }

                if (write.Verdict == LocalWriteVerdict.OutcomeUnknown)
                {
                    _faulted = true;
                }

                throw new LocalTableException(LocalTableErrorKind.Unavailable, write.Detail);
            }
        }

        private void ApplyCommitToSave(LocalSave save, TableDurableCommitRequest request)
        {
            // A rejected receipt commit has no events and no next state. Its CommandVersion is
            // still defined as expected+1 by the contract, but it must not advance the persisted
            // state row; doing so made cold hydration compare a rejected receipt against an
            // advanced save row.
            if (request.Events.Count > 0)
            {
                save.CurrentState.StateVersion = request.CommandVersion;
                save.CurrentState.LastEventSeq = request.Events[request.Events.Count - 1].Seq;
                save.CurrentState.StateFingerprint = request.NextStateFingerprint;
                save.CurrentState.StateHash = TablePayloadSha256.Compute(request.NextStatePayload!);
                save.EventJournals.AddRange(request.Events);
            }

            // A rejected receipt commit carries no timing snapshot and timingVersion 0. It must
            // not regress the store's timing version, because AppendTiming operations committed
            // after it are replayed independently during hydration.
            if (request.Timing != null)
            {
                if (request.TimingVersion < 1)
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.CorruptState,
                        "A commit with a timing snapshot must carry a positive timing version.");
                }

                save.CurrentState.TimingVersion = request.TimingVersion;
                byte[] timing = TableTimingCheckpointCodec.Encode(request.Timing);
                save.LatestTimingPayload = timing;
                save.LatestTimingPayloadSha256 = TablePayloadSha256.Compute(timing);
            }

            if (request.CommittedFactsPayload != null)
            {
                save.LatestCommittedFactsPayload = request.CommittedFactsPayload;
                save.LatestCommittedFactsPayloadSha256 = request.CommittedFactsPayloadSha256;
            }

            if (request.NextCheatVersion != 0L)
            {
                save.CurrentState.CheatVersion = request.NextCheatVersion;
                save.CurrentState.CheatFingerprint = request.NextCheatFingerprint;
                save.CurrentState.CheatBound = true;
            }

            if (request.CommandJournal != null)
            {
                save.CommandJournals.Add(request.CommandJournal);
            }

            if (request.Receipt != null)
            {
                save.Receipts[ReceiptKey(request.Receipt.AccountId, request.Receipt.ScopeId, request.Receipt.RequestId)] =
                    request.Receipt;
            }

            for (int i = 0; i < request.Outbox.Count; i++)
            {
                TableSettlementOutboxRecord record = request.Outbox[i];
                save.Outbox[OutboxKey(record.MatchId, record.ResultVersion)] = record;
                save.TerminalResultId = record.MatchId;
                save.TerminalResultVersion = record.ResultVersion;
            }

            if (request.Checkpoint != null)
            {
                ApplyCheckpointToSave(save, request.Checkpoint, request.TimingVersion);
                save.Operations.Clear();
                save.CommandJournals.Clear();
                save.EventJournals.Clear();
            }

            if (request.Terminal)
            {
                save.TerminalState = LocalSaveTerminalState.RoundFinished;
            }
        }

        /// <summary>
        /// Mirrors the actor-derived furiten bits into the local save from the same committed
        /// projection-facts payload that carries the post-command private facts. The write is part
        /// of the same candidate save as state/timing/receipt, so a failed commit cannot leave a
        /// furiten side effect behind and a cold open sees exactly the committed bits.
        /// </summary>
        private static void ApplyCommittedFuritenToSave(LocalSave save, TableDurableCommitRequest request)
        {
            if (request.CommittedFactsPayload == null || request.CommandJournal == null)
            {
                return;
            }

            TableProjectionFactsCodec.TableProjectionFactsIdentity identity =
                TableProjectionFactsCodec.ReadIdentity(request.CommittedFactsPayload);
            if (identity.StateVersion != request.CommandJournal.CommandVersion)
            {
                // A synthetic/legacy commit may carry the previous checkpoint's facts payload.
                // They are not this command's facts and must never be applied to it.
                return;
            }

            TableProjectionContextData facts = TableProjectionFactsCodec.Decode(
                request.CommittedFactsPayload,
                identity.RoundId,
                identity.StateVersion);
            for (int i = 0; i < facts.PrivateFacts.Count; i++)
            {
                TableSeatPrivateFacts fact = facts.PrivateFacts[i];
                if (fact.Seat < 0 || fact.Seat > 3)
                {
                    continue;
                }

                save.TemporaryFuriten[fact.Seat] = fact.TemporaryFuriten;
                save.RiichiFuriten[fact.Seat] = fact.RiichiFuriten;
            }
        }

        private static void ApplyCheckpointToSave(LocalSave save, TableCheckpoint checkpoint, long timingVersion)
        {
            byte[] blob = LocalSaveCodec.EncodeCheckpoint(checkpoint);
            save.BaseCheckpointBlob = blob;
            save.CheckpointSha256 = TablePayloadSha256.Compute(blob);
            save.CurrentState.StateVersion = checkpoint.StateVersion;
            save.CurrentState.LastEventSeq = checkpoint.LastEventSeq;
            save.CurrentState.StateFingerprint = checkpoint.StateFingerprint;
            save.CurrentState.StateHash = checkpoint.StatePayloadSha256;
            save.CurrentState.ControlVersion = checkpoint.ControlVersion;
            save.CurrentState.TimingVersion = timingVersion;
            save.CurrentControlSnapshotPayload = checkpoint.ControlPayload;
            save.CurrentControlSnapshotSha256 = checkpoint.ControlPayloadSha256;
            save.LatestTimingPayload = checkpoint.TimingPayload;
            save.LatestTimingPayloadSha256 = checkpoint.TimingPayloadSha256;
            if (checkpoint.CommittedFactsPayload != null)
            {
                save.LatestCommittedFactsPayload = checkpoint.CommittedFactsPayload;
                save.LatestCommittedFactsPayloadSha256 = checkpoint.CommittedFactsPayloadSha256;
            }
            if (checkpoint.CheatPayload != null)
            {
                TableCheatLedgerCheckpoint cpCheat = TableCheatLedgerCheckpointCodec.Decode(checkpoint.CheatPayload);
                var restoredCheat = cpCheat.RestoreCheatState();
                save.CurrentState.CheatVersion = restoredCheat.Version;
                save.CurrentState.CheatFingerprint = restoredCheat.Fingerprint;
                save.CurrentState.CheatBound = true;
            }
        }

        private void EnsureInner()
        {
            if (_inner != null)
            {
                return;
            }

            _scopes = new InMemoryRequestScopeAuthority();
            _inner = new InMemoryTableStore(_replayClock, _scopes);
        }

        private void EnsureLeaseAcquired()
        {
            if (_leaseAcquired)
            {
                return;
            }

            TableLeaseAcquireResult acquired = _inner!
                .AcquireAsync(_options.RoomId, _options.OwnerInstanceId, _options.LeaseDuration, CancellationToken.None)
                .AsTask().GetAwaiter().GetResult();
            if (!acquired.Acquired || acquired.Lease == null)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.LeaseConflict,
                    "The local lease could not be acquired: " + acquired.Detail);
            }

            _leaseAcquired = true;
            _leaseOwner = _options.OwnerInstanceId;
            _leaseEpoch = acquired.Lease.OwnerEpoch;
            _leaseExpiresUtcMs = acquired.Lease.ExpiresAtUtcMs;
        }

        private LocalWriteResult Persist(LocalSave candidate, CancellationToken cancellationToken)
        {
            byte[] bytes;
            try
            {
                bytes = LocalSaveCodec.EncodeEnvelope(candidate);
            }
            catch (Exception exception)
            {
                return LocalWriteResult.Aborted("Local save serialization failed: " + exception.Message);
            }

            string tmp = NewTempPath();
            try
            {
                WriteTemporary(tmp, bytes);
            }
            catch (Exception exception)
            {
                TryDelete(tmp);
                return LocalWriteResult.Aborted("Local temporary write failed: " + exception.Message);
            }

            // Cancellation is honoured up to the linearization point only. After the atomic
            // move/replace succeeds the facts are committed and installation must continue.
            if (cancellationToken.IsCancellationRequested)
            {
                TryDelete(tmp);
                return LocalWriteResult.Aborted("Local save was cancelled before its commit point.");
            }

            bool primaryExists = _files.FileExists(_primaryPath);
            if (!primaryExists)
            {
                try
                {
                    _files.Move(tmp, _primaryPath);
                }
                catch (Exception exception)
                {
                    bool committed = ProbeCandidateBytes(bytes);
                    if (committed)
                    {
                        return LocalWriteResult.Committed(false, "Initial move reported an error but the committed file is present.");
                    }

                    TryDelete(tmp);
                    if (_files.FileExists(_primaryPath))
                    {
                        _faulted = true;
                        return LocalWriteResult.Unknown("Initial create failure left an unreadable primary: " + exception.Message);
                    }

                    return LocalWriteResult.Aborted("Initial move failed before commit: " + exception.Message);
                }

                bool repair = false;
                try
                {
                    _files.Copy(_primaryPath, _backupPath, true);
                }
                catch (Exception)
                {
                    repair = true;
                }

                return LocalWriteResult.Committed(repair, repair
                    ? "Primary committed; initial backup copy failed and needs repair."
                    : string.Empty);
            }

            int backupRotationRetries = 0;
            while (true)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    TryDelete(tmp);
                    return LocalWriteResult.Aborted("Local save was cancelled before its commit point.");
                }

                try
                {
                    _files.Replace(tmp, _primaryPath, _backupPath);
                    return LocalWriteResult.Committed(false, string.Empty);
                }
                catch (Exception exception)
                {
                    if (ProbeCandidateBytes(bytes))
                    {
                        return LocalWriteResult.Committed(false, "Replace reported an error but the committed file is present.");
                    }

                    // Windows ReplaceFile reports ERROR_UNABLE_TO_REMOVE_REPLACED (1175)
                    // when a short-lived reader still holds the previous backup. Retry only
                    // this pre-commit error, only while the old primary is readable and the
                    // flushed candidate is unchanged. The commit remains a single atomic replace.
                    if (exception.HResult == UnableToRemoveReplacedHResult &&
                        backupRotationRetries < MaxBackupRotationRetries &&
                        ProbeAnyReadable() &&
                        TemporaryMatches(tmp, bytes))
                    {
                        Thread.Sleep(25 << backupRotationRetries);
                        backupRotationRetries++;
                        continue;
                    }

                    string detail = exception.GetType().Name + " (HRESULT 0x" + exception.HResult.ToString("X8", CultureInfo.InvariantCulture) + "): " + exception.Message;
                    TryDelete(tmp);
                    if (ProbeAnyReadable())
                    {
                        return LocalWriteResult.Aborted("Atomic replace failed before commit: " + detail);
                    }

                    _faulted = true;
                    return LocalWriteResult.Unknown("Atomic replace left the primary unreadable: " + detail);
                }
            }
        }

        private bool TemporaryMatches(string path, byte[] expected)
        {
            try
            {
                if (!_files.FileExists(path))
                {
                    return false;
                }

                byte[] actual = _files.ReadAllBytes(path);
                if (actual.Length != expected.Length)
                {
                    return false;
                }

                for (int index = 0; index < actual.Length; index++)
                {
                    if (actual[index] != expected[index])
                    {
                        return false;
                    }
                }

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void PersistOrThrow(LocalSave candidate, CancellationToken cancellationToken)
        {
            LocalWriteResult write = Persist(candidate, cancellationToken);
            if (write.Verdict == LocalWriteVerdict.Committed)
            {
                _backupNeedsRepair |= write.BackupNeedsRepair;
                _save = candidate;
                return;
            }

            if (write.Verdict == LocalWriteVerdict.OutcomeUnknown)
            {
                _faulted = true;
                throw new LocalTableException(LocalTableErrorKind.Unavailable, write.Detail);
            }

            throw new LocalTableException(LocalTableErrorKind.Unavailable, write.Detail);
        }

        private ValueTask<TableDurableCommitResult> CompleteWrite(
            LocalWriteResult write,
            LocalSave candidate,
            TableDurableCommitResult innerResult)
        {
            switch (write.Verdict)
            {
                case LocalWriteVerdict.Committed:
                    _backupNeedsRepair |= write.BackupNeedsRepair;
                    _save = candidate;
                    return new ValueTask<TableDurableCommitResult>(innerResult);
                default:
                    // The accepted in-memory store already advanced before the file commit was
                    // attempted. A failed file commit therefore cannot be reported as a clean
                    // ABORTED result: the actor is fenced and the outcome is reconciled by a
                    // cold restart from the last physically committed envelope.
                    _faulted = true;
                    return new ValueTask<TableDurableCommitResult>(
                        TableDurableCommitResult.OutcomeUnknown(write.Detail));
            }
        }

        private bool ProbeCandidateBytes(byte[] bytes)
        {
            try
            {
                if (!_files.FileExists(_primaryPath))
                {
                    return false;
                }

                byte[] primary = _files.ReadAllBytes(_primaryPath);
                if (primary.Length != bytes.Length)
                {
                    return false;
                }

                for (int i = 0; i < bytes.Length; i++)
                {
                    if (primary[i] != bytes[i])
                    {
                        return false;
                    }
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool ProbeAnyReadable()
        {
            try
            {
                return TryLoad(_primaryPath, out _) != null;
            }
            catch (LocalTableException)
            {
                return false;
            }
        }

        private void WriteTemporary(string path, byte[] bytes)
        {
            using (Stream stream = _files.CreateNew(path))
            {
                stream.Write(bytes, 0, bytes.Length);
                _files.FlushToDisk(stream);
            }

            byte[] verify = _files.ReadAllBytes(path);
            if (verify.Length != bytes.Length)
            {
                throw new IOException("Temporary local save length changed after flush.");
            }

            if (TablePayloadSha256.Compute(verify).ToArray().AsSpan().SequenceEqual(
                    TablePayloadSha256.Compute(bytes).ToArray()) == false)
            {
                throw new IOException("Temporary local save digest changed after flush.");
            }
        }

        private string NewTempPath() =>
            Path.Combine(
                _saveDirectory,
                _options.RoomId + TempSuffix + Guid.NewGuid().ToString("N"));

        private void TryDelete(string path)
        {
            try
            {
                _files.Delete(path);
            }
            catch
            {
                // A leftover temp file is never authority and is ignored/overwritten by name.
            }
        }

        private TableLeaseSnapshot LeaseSnapshot()
        {
            return new TableLeaseSnapshot(
                _options.RoomId,
                _leaseOwner,
                _leaseEpoch,
                _leaseExpiresUtcMs,
                NowUtc());
        }

        private ulong NowUtc()
        {
            long value = _clock.UtcNowMs;
            return value < 0 ? 0UL : (ulong)value;
        }

        private void EnsureRoom(string roomId)
        {
            if (!string.Equals(roomId, _options.RoomId, StringComparison.Ordinal))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "Room '" + roomId + "' does not belong to this local host.");
            }
        }

        private void ThrowIfUnavailable()
        {
            if (_disposed)
            {
                throw new LocalTableException(LocalTableErrorKind.ChannelClosed, "The local table store is disposed.");
            }

            if (_faulted)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.Unavailable,
                    "The local table store is fenced after an unknown commit outcome.");
            }
        }

        private static string ReceiptKey(string accountId, RequestScopeId scopeId, RequestId requestId) =>
            accountId + "\u001f" + scopeId.Value + "\u001f" + requestId.Value;

        private static string OutboxKey(string matchId, int resultVersion) =>
            matchId + "\u001f" + resultVersion.ToString(CultureInfo.InvariantCulture);

        private void ReleaseLock()
        {
            if (_lockStream != null)
            {
                try
                {
                    _lockStream.Dispose();
                }
                catch
                {
                    // The OS handle is gone even if Dispose reports a flush error.
                }

                _lockStream = null;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                ReleaseLock();
            }
        }

        private sealed class PendingControlResult
        {
            public PendingControlResult(
                int seat,
                long expectedEpoch,
                TableControlChangeKind changeKind,
                string digest,
                string kind)
            {
                Seat = seat;
                ExpectedEpoch = expectedEpoch;
                ChangeKind = changeKind;
                Digest = digest;
                Kind = kind;
            }

            public int Seat { get; }

            public long ExpectedEpoch { get; }

            public TableControlChangeKind ChangeKind { get; }

            public string Digest { get; }

            public string Kind { get; }
        }

        private sealed class ReplayClockProxy : ITableClock
        {
            private readonly ITableClock _underlying;
            private long? _overrideUtcNowMs;

            public ReplayClockProxy(ITableClock underlying)
            {
                _underlying = underlying ?? throw new ArgumentNullException(nameof(underlying));
            }

            public void SetOverrideUtc(long? utcNowMs)
            {
                _overrideUtcNowMs = utcNowMs;
            }

            public long MonotonicMillis => _underlying.MonotonicMillis;

            public long UtcNowMs => _overrideUtcNowMs ?? _underlying.UtcNowMs;
        }
    }

    /// <summary>Path rules for the local save root (no Unity API and no traversal).</summary>
    public static class LocalTableHostPaths
    {
        public static string ResolveSaveDirectory(string saveDirectory)
        {
            if (string.IsNullOrWhiteSpace(saveDirectory))
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "SaveDirectory must be a non-empty local path.");
            }

            string full;
            try
            {
                full = Path.GetFullPath(saveDirectory);
            }
            catch (Exception exception)
            {
                throw new LocalTableException(
                    LocalTableErrorKind.InvalidOptions,
                    "SaveDirectory is not a valid local path: " + exception.Message,
                    exception);
            }

            string[] segments = full.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar });
            for (int i = 0; i < segments.Length; i++)
            {
                if (segments[i] == "..")
                {
                    throw new LocalTableException(
                        LocalTableErrorKind.InvalidOptions,
                        "SaveDirectory must not contain a parent traversal segment.");
                }
            }

            return full;
        }
    }
}
