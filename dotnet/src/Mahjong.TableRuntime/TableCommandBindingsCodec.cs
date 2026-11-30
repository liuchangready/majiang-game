using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Mahjong.Domain;

namespace Mahjong.TableRuntime
{
    /// <summary>
    /// One committed command's event-group boundary and the Domain fingerprint after the
    /// command. It is independent of the mutable history payload and lets recovery prove that
    /// commandVersion/ordinal grouping and each group's SourceFingerprint were not rewritten.
    /// </summary>
    public sealed class TableCommandBinding
    {
        public TableCommandBinding(ulong commandVersion, int eventCount, ulong sourceFingerprint)
        {
            if (commandVersion == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(commandVersion), "Command version starts at 1.");
            }

            if (eventCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(eventCount), "A committed command must emit at least one event.");
            }

            if (sourceFingerprint == 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sourceFingerprint), "Source fingerprint must be non-zero.");
            }

            CommandVersion = commandVersion;
            EventCount = eventCount;
            SourceFingerprint = sourceFingerprint;
        }

        public ulong CommandVersion { get; }

        public int EventCount { get; }

        public ulong SourceFingerprint { get; }
    }

    public static class TableCommandBindingsCodec
    {
        public const int FormatVersion = 1;
        internal const int CompanionOpeningDrawFormatVersion = 2;
        private const int Magic = 0x4D4A4342; // MJCB
        private const int MaxCommands = 1_000_000;

        public static byte[] Encode(IReadOnlyList<TableCommandBinding> bindings) =>
            Encode(bindings, openingDrawnTile: null);

        internal static byte[] Encode(
            IReadOnlyList<TableCommandBinding> bindings,
            DrawnTileEvidence? openingDrawnTile)
        {
            if (bindings == null)
            {
                throw new ArgumentNullException(nameof(bindings));
            }

            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                int version = openingDrawnTile.HasValue ? CompanionOpeningDrawFormatVersion : FormatVersion;
                writer.Write(version);
                writer.Write(bindings.Count);
                for (int i = 0; i < bindings.Count; i++)
                {
                    TableCommandBinding binding = bindings[i];
                    if (binding == null)
                    {
                        throw new ArgumentException("Command bindings contain null.", nameof(bindings));
                    }

                    writer.Write(binding.CommandVersion);
                    writer.Write(binding.EventCount);
                    writer.Write(binding.SourceFingerprint);
                }

                if (openingDrawnTile.HasValue)
                {
                    writer.Write(openingDrawnTile.Value.Seat);
                    writer.Write(openingDrawnTile.Value.Tile.Value);
                    writer.Write((byte)openingDrawnTile.Value.Source);
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        public static IReadOnlyList<TableCommandBinding> Decode(byte[] payload) =>
            Decode(payload, out _);

        internal static IReadOnlyList<TableCommandBinding> Decode(
            byte[] payload,
            out DrawnTileEvidence? openingDrawnTile)
        {
            if (payload == null || payload.Length < 8)
            {
                throw new InvalidDataException("Command binding payload is empty or truncated.");
            }

            using (var stream = new MemoryStream(payload, writable: false))
            using (var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                if (reader.ReadInt32() != Magic)
                {
                    throw new InvalidDataException("Command binding magic is invalid.");
                }

                int version = reader.ReadInt32();
                if (version != FormatVersion && version != CompanionOpeningDrawFormatVersion)
                {
                    throw new InvalidDataException("Unsupported command binding schema.");
                }

                int count = reader.ReadInt32();
                if (count < 0 || count > MaxCommands)
                {
                    throw new InvalidDataException("Command binding count is invalid.");
                }

                var bindings = new List<TableCommandBinding>(count);
                for (int i = 0; i < count; i++)
                {
                    ulong cmdVersion = reader.ReadUInt64();
                    int eventCount = reader.ReadInt32();
                    ulong fingerprint = reader.ReadUInt64();
                    if (cmdVersion != (ulong)(i + 1))
                    {
                        throw new InvalidDataException("Command binding versions must be contiguous from 1.");
                    }

                    bindings.Add(new TableCommandBinding(cmdVersion, eventCount, fingerprint));
                }

                openingDrawnTile = null;
                if (version == CompanionOpeningDrawFormatVersion)
                {
                    int seat = reader.ReadInt32();
                    int tileValue = reader.ReadInt32();
                    byte sourceByte = reader.ReadByte();
                    if (seat < 0 || seat > 3)
                    {
                        throw new InvalidDataException("Companion opening draw seat is invalid.");
                    }

                    if (tileValue < 0 || tileValue >= TileId.Count)
                    {
                        throw new InvalidDataException("Companion opening draw tile id is invalid.");
                    }

                    if (!Enum.IsDefined(typeof(DrawSource), sourceByte) ||
                        (DrawSource)sourceByte != DrawSource.DealExtra)
                    {
                        throw new InvalidDataException("Companion opening draw source is invalid.");
                    }

                    openingDrawnTile = new DrawnTileEvidence(
                        new TileId(tileValue),
                        seat,
                        (DrawSource)sourceByte);
                }

                if (stream.Position != payload.Length)
                {
                    throw new InvalidDataException("Command binding payload has trailing bytes.");
                }

                return bindings;
            }
        }

        public static IReadOnlyList<TableCommandBinding> Build(IReadOnlyList<TableEventRecord> history)
        {
            if (history == null)
            {
                throw new ArgumentNullException(nameof(history));
            }

            var bindings = new List<TableCommandBinding>();
            int index = 0;
            ulong version = 1;
            while (index < history.Count)
            {
                TableEventRecord first = history[index];
                if (first.CommandVersion.Value != version)
                {
                    throw new InvalidOperationException(
                        "Committed history command versions must be contiguous from 1.");
                }

                ulong fingerprint = 0;
                int count = 0;
                while (index < history.Count && history[index].CommandVersion.Value == version)
                {
                    TableEventRecord record = history[index];
                    if (record.Ordinal != count)
                    {
                        throw new InvalidOperationException(
                            "Committed history ordinals must be contiguous within a command.");
                    }

                    if (record.Payload == null)
                    {
                        throw new InvalidOperationException(
                            "Committed history event lacks its fact binding payload.");
                    }

                    TableEventFact fact = TableEventFactCodec.Decode(record.Payload);
                    if (fact.CommandVersion != record.CommandVersion || fact.Ordinal != record.Ordinal)
                    {
                        throw new InvalidOperationException(
                            "Committed history payload does not bind its command/ordinal.");
                    }

                    if (fingerprint == 0)
                    {
                        fingerprint = fact.SourceFingerprint;
                    }
                    else if (fingerprint != fact.SourceFingerprint)
                    {
                        throw new InvalidOperationException(
                            "Committed events in one command disagree on SourceFingerprint.");
                    }

                    count++;
                    index++;
                }

                bindings.Add(new TableCommandBinding(version, count, fingerprint));
                version++;
            }

            return bindings;
        }
    }
}
