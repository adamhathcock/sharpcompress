using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using SharpCompress.Services;

namespace SharpCompress.Common.Tar.Headers;

internal sealed partial class TarHeader
{
    internal static readonly DateTime EPOCH = new(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public TarHeader(
        IArchiveEncoding archiveEncoding,
        TarHeaderWriteFormat writeFormat = TarHeaderWriteFormat.GNU_TAR_LONG_LINK
    )
    {
        ArchiveEncoding = archiveEncoding;
        WriteFormat = writeFormat;
    }

    internal TarHeaderWriteFormat WriteFormat { get; set; }
    internal string? Name { get; set; }
    internal string? LinkName { get; set; }

    internal TarEntryMetadata? Metadata { get; set; }
    internal long Size { get; set; }
    internal DateTime LastModifiedTime { get; set; }
    internal EntryType EntryType { get; set; }
    internal Stream? PackedStream { get; set; }
    internal IArchiveEncoding ArchiveEncoding { get; }

    internal const int BLOCK_SIZE = 512;
    internal const long MAX_ENTRY_SIZE = long.MaxValue - (BLOCK_SIZE - 1);

    // Maximum size for long name/link headers to prevent memory exhaustion attacks
    // This is generous enough for most real-world scenarios (32KB)
    private const int MAX_LONG_NAME_SIZE = 32768;
    private const int MAX_PAX_HEADER_SIZE = 65536;
    private const long MAX_USTAR_OWNER_ID = 2_097_151;
    private const long MIN_GNU_OWNER_ID = -4_611_686_018_427_387_904;
    private const long MAX_GNU_OWNER_ID = 4_611_686_018_427_387_903;
    private const byte BASE256_MARKER = 128;
    private const byte BASE256_SIGN_BIT = 64;

    // Largest value of a twelve-byte numeric field written as eleven octal digits
    // plus a terminator (077777777777).
    private const long MAX_OCTAL_FIELD_VALUE = 0x1FFFFFFFF;

    internal sealed class PaxMetadata
    {
        internal string? Name { get; set; }
        internal string? LinkName { get; set; }
        internal long? Mode { get; set; }
        internal long? UserId { get; set; }
        internal long? GroupId { get; set; }
        internal long? Size { get; set; }
        internal DateTime? LastModifiedTime { get; set; }

        internal PaxMetadata Clone() =>
            new()
            {
                Name = Name,
                LinkName = LinkName,
                Mode = Mode,
                UserId = UserId,
                GroupId = GroupId,
                Size = Size,
                LastModifiedTime = LastModifiedTime,
            };

        internal void ApplyTo(TarHeader header, string? longName = null, string? longLink = null)
        {
            // Clearing a PAX override leaves a preceding GNU extension available as a fallback.
            header.Name = Name ?? longName ?? header.Name;
            header.LinkName = LinkName ?? longLink ?? header.LinkName;

            if (Size.HasValue)
            {
                header.Size = Size.Value;
            }

            if (LastModifiedTime.HasValue)
            {
                header.LastModifiedTime = LastModifiedTime.Value;
            }

            if (Mode.HasValue || UserId.HasValue || GroupId.HasValue)
            {
                header.Metadata = new TarEntryMetadata
                {
                    Mode = Mode ?? header.Metadata?.Mode,
                    UserId = UserId ?? header.Metadata?.UserId,
                    GroupId = GroupId ?? header.Metadata?.GroupId,
                };
            }
        }
    }

    internal static readonly byte[] ZeroPadding = new byte[2 * BLOCK_SIZE];

    internal void Write(Stream output, byte[]? buffer = null)
    {
        buffer ??= new byte[BLOCK_SIZE];
        switch (WriteFormat)
        {
            case TarHeaderWriteFormat.GNU_TAR_LONG_LINK:
                WriteGnuTarLongLink(output, buffer);
                break;
            case TarHeaderWriteFormat.USTAR:
                WriteUstar(output, buffer);
                break;
            default:
                throw new ArchiveOperationException("This should be impossible...");
        }
    }

    private void WriteUstar(Stream output, byte[] buffer)
    {
        Array.Clear(buffer, 0, buffer.Length);
        WriteMetadata(buffer);

        //ArchiveEncoding.UTF8.GetBytes("magic").CopyTo(buffer, 257);
        var nameByteCount = ArchiveEncoding
            .GetEncoding()
            .GetByteCount(Name.NotNull("Name is null"));

        if (nameByteCount > 100)
        {
            // if name is longer, try to split it into name and namePrefix

            string fullName = Name.NotNull("Name is null");

            // find all directory separators
            // NOTE: tar entry names always use '/', TarWriter normalizes them, so don't use Path.DirectorySeparatorChar
            List<int> dirSeps = new List<int>();
            for (int i = 0; i < fullName.Length; i++)
            {
                if (fullName[i] == '/')
                {
                    dirSeps.Add(i);
                }
            }

            // find the right place to split the name
            int splitIndex = -1;
            for (int i = 0; i < dirSeps.Count; i++)
            {
#if NET6_0_OR_GREATER
                int count = ArchiveEncoding
                    .GetEncoding()
                    .GetByteCount(fullName.AsSpan(0, dirSeps[i]));
#else
                int count = ArchiveEncoding
                    .GetEncoding()
                    .GetByteCount(fullName.Substring(0, dirSeps[i]));
#endif
                if (count <= 155)
                {
                    splitIndex = dirSeps[i];
                }
                else
                {
                    break;
                }
            }

            if (splitIndex == -1)
            {
                throw new InvalidFormatException(
                    $"Tar header USTAR format can not fit file name \"{fullName}\" of length {nameByteCount}! Directory separator not found! Try using GNU Tar format instead!"
                );
            }

            string namePrefix = fullName.Substring(0, splitIndex);
            string name = fullName.Substring(splitIndex + 1);

            if (this.ArchiveEncoding.GetEncoding().GetByteCount(namePrefix) > 155)
            {
                throw new InvalidFormatException(
                    $"Tar header USTAR format can not fit file name \"{fullName}\" of length {nameByteCount}! Try using GNU Tar format instead!"
                );
            }

            if (this.ArchiveEncoding.GetEncoding().GetByteCount(name) > 100)
            {
                throw new InvalidFormatException(
                    $"Tar header USTAR format can not fit file name \"{fullName}\" of length {nameByteCount}! Try using GNU Tar format instead!"
                );
            }

            // write name prefix
            WriteStringBytes(ArchiveEncoding.Encode(namePrefix), buffer, 345, 155);
            // write partial name
            WriteStringBytes(ArchiveEncoding.Encode(name), buffer, 100);
        }
        else
        {
            WriteStringBytes(ArchiveEncoding.Encode(Name.NotNull("Name is null")), buffer, 100);
        }

        WriteSize(buffer);
        WriteModificationTime(buffer);
        buffer[156] = (byte)EntryType;
        WriteUstarLinkName(buffer);

        // write ustar magic field
        WriteStringBytes(Encoding.ASCII.GetBytes("ustar"), buffer, 257, 6);
        // write ustar version "00"
        buffer[263] = 0x30;
        buffer[264] = 0x30;

        var crc = RecalculateChecksum(buffer);
        WriteOctalBytes(crc, buffer, 148, 8);

        output.Write(buffer, 0, buffer.Length);
    }

    private void WriteGnuTarLongLink(Stream output, byte[] buffer)
    {
        Array.Clear(buffer, 0, buffer.Length);
        WriteMetadata(buffer);

        var name = Name.NotNull("Name is null");
        // A long link target gets its own record first; the next pass writes the name.
        var isLongLink = LinkName is not null && GetGnuLongNamePayload(LinkName) is not null;
        var longNamePayload = GetGnuLongNamePayload(isLongLink ? LinkName! : name);
        if (longNamePayload is not null)
        {
            // Set mock filename and filetype to indicate the next block is the actual name of the file
            WriteStringBytes("././@LongLink", buffer, 0, 100);
            buffer[156] = (byte)(isLongLink ? EntryType.LongLink : EntryType.LongName);
            WriteOctalBytes(longNamePayload.Length, buffer, 124, 12);
        }
        else
        {
            WriteStringBytes(ArchiveEncoding.Encode(name), buffer, 100);
            WriteSize(buffer);
            WriteModificationTime(buffer);
            buffer[156] = (byte)EntryType;
            WriteStringBytes(ArchiveEncoding.Encode(LinkName ?? string.Empty), buffer, 157, 100);
        }

        var crc = RecalculateChecksum(buffer);
        WriteOctalBytes(crc, buffer, 148, 8);

        output.Write(buffer, 0, buffer.Length);

        if (longNamePayload is not null)
        {
            WriteLongNamePayload(output, longNamePayload);
            if (isLongLink)
            {
                LinkName = TruncateToFit(LinkName!);
            }
            else
            {
                Name = TruncateToFit(name);
            }
            WriteGnuTarLongLink(output, buffer);
        }
    }

    // Leave room for a replacement character if truncation splits a multibyte
    // sequence, so the fallback fits without another long-name record.
    private string TruncateToFit(string name) =>
        ArchiveEncoding.Decode(
            ArchiveEncoding.Encode(name),
            0,
            100 - ArchiveEncoding.GetEncoding().GetMaxByteCount(1)
        );

    private void WriteUstarLinkName(byte[] buffer)
    {
        var linkName = ArchiveEncoding.Encode(LinkName ?? string.Empty);
        if (linkName.Length > 100)
        {
            throw new InvalidFormatException(
                $"Tar header USTAR format can not fit link target \"{LinkName}\" of length {linkName.Length}! Try using GNU Tar format instead!"
            );
        }

        WriteStringBytes(linkName, buffer, 157, 100);
    }

    // The declared payload includes the encoded NUL, which can use more than one byte.
    private byte[]? GetGnuLongNamePayload(string name) =>
        ArchiveEncoding.GetEncoding().GetByteCount(name) > 100
            ? ArchiveEncoding.Encode(name + '\0')
            : null;

    private static void WriteLongNamePayload(Stream output, byte[] payload)
    {
        output.Write(payload, 0, payload.Length);

        var paddingLength = GetPaddingLength(payload.Length);
        if (paddingLength > 0)
        {
            output.Write(ZeroPadding, 0, paddingLength);
        }
    }

    internal bool Read(BinaryReader reader, PaxMetadata? globalPaxMetadata = null)
    {
        globalPaxMetadata ??= new PaxMetadata();
        var pendingMetadata = globalPaxMetadata.Clone();
        string? longName = null;
        string? longLink = null;
        byte[] buffer;
        EntryType entryType;

        while (true)
        {
            buffer = ReadBlock(reader);

            if (buffer.Length == 0)
            {
                return false;
            }

            entryType = ReadEntryType(buffer);

            // LongName and LongLink headers can follow each other and need
            // to apply to the header that follows them.
            if (entryType == EntryType.LongName)
            {
                longName = ReadLongName(reader, buffer);
                pendingMetadata.Name = longName;
                continue;
            }

            if (entryType == EntryType.LongLink)
            {
                longLink = ReadLongName(reader, buffer);
                pendingMetadata.LinkName = longLink;
                continue;
            }

            if (entryType == EntryType.LocalExtendedHeader)
            {
                ReadPaxMetadata(reader, buffer, pendingMetadata);
                continue;
            }

            if (entryType == EntryType.GlobalExtendedHeader)
            {
                ReadPaxMetadata(reader, buffer, globalPaxMetadata);
                pendingMetadata = globalPaxMetadata.Clone();
                continue;
            }

            break;
        }

        // Check header checksum
        if (!checkChecksum(buffer))
        {
            return false;
        }

        Name = DecodeNullTerminated(buffer, 0, 100);
        EntryType = entryType;
        Size = ReadSize(buffer);
        LinkName = null;

        // for symlinks, additionally read the linkname
        if (entryType == EntryType.SymLink || entryType == EntryType.HardLink)
        {
            LinkName = DecodeNullTerminated(buffer, 157, 100);
        }

        Metadata = new TarEntryMetadata
        {
            Mode = ReadAsciiInt64Base8(buffer, 100, 7),
            UserId = ReadOwnerId(buffer, 108),
            GroupId = ReadOwnerId(buffer, 116),
        };

        LastModifiedTime = ReadModificationTime(buffer);
        Magic = ArchiveEncoding.Decode(buffer, 257, 6).TrimNulls();

        if (
            !string.IsNullOrEmpty(Magic)
            && "ustar".Equals(Magic, StringComparison.Ordinal)
            && !HasGnuMagic(buffer)
        )
        {
            var namePrefix = DecodeNullTerminated(buffer, 345, 157);

            if (!string.IsNullOrEmpty(namePrefix))
            {
                Name = namePrefix + "/" + Name;
            }
        }

        pendingMetadata.ApplyTo(this, longName, longLink);

        if (entryType != EntryType.LongName && Name.Length == 0)
        {
            return false;
        }

        return true;
    }

    // The magic and version of a GNU header are "ustar  ", those of a POSIX header "ustar", NUL
    // and "00". A GNU header has no name prefix: that place holds atime, ctime and sparse data.
    private static bool HasGnuMagic(byte[] buffer) => buffer[262] == ' ' && buffer[263] == ' ';

    private string ReadLongName(BinaryReader reader, byte[] buffer)
    {
        var nameBytes = ReadMetadataPayload(reader, buffer, MAX_LONG_NAME_SIZE, "Long name");
        return DecodeNullTerminated(nameBytes, 0, nameBytes.Length);
    }

    // Name fields end at the first NUL (or fill the field). Spaces are part of
    // the name, so do not trim them. The field is decoded before looking for
    // the NUL, so encodings such as UTF-16 are not split mid-character. A
    // field that starts with NUL keeps the lenient reading, so damaged headers
    // are not mistaken for the end of the archive.
    private string DecodeNullTerminated(byte[] buffer, int offset, int count)
    {
        var decoded = ArchiveEncoding.Decode(buffer, offset, count);
#if LEGACY_DOTNET
        var end = decoded.IndexOf('\0');
#else
        var end = decoded.IndexOf('\0', StringComparison.Ordinal);
#endif
        if (end == 0)
        {
            return decoded.TrimNulls();
        }

        return end < 0 ? decoded : decoded.Substring(0, end);
    }

    private void ReadPaxMetadata(BinaryReader reader, byte[] buffer, PaxMetadata pendingMetadata)
    {
        var payload = ReadMetadataPayload(reader, buffer, MAX_PAX_HEADER_SIZE, "PAX header");
        ParsePaxRecords(payload, pendingMetadata);
    }

    private byte[] ReadMetadataPayload(
        BinaryReader reader,
        byte[] buffer,
        int maxSize,
        string payloadName
    )
    {
        var size = ReadSize(buffer);

        // Validate size to prevent memory exhaustion from malformed headers
        if (size < 0 || size > maxSize)
        {
            throw new InvalidFormatException(
                $"{payloadName} size {size} is invalid or exceeds maximum allowed size of {maxSize} bytes"
            );
        }

        var payloadLength = (int)size;
        var payload = reader.ReadBytes(payloadLength);

        if (payload.Length != payloadLength)
        {
            throw new InvalidFormatException($"{payloadName} data is truncated.");
        }

        SkipMetadataPadding(reader, payloadLength);
        return payload;
    }

    private static void SkipMetadataPadding(BinaryReader reader, int payloadLength)
    {
        var paddingLength = GetPaddingLength(payloadLength);
        if (paddingLength == 0)
        {
            return;
        }

        var padding = reader.ReadBytes(paddingLength);
        if (padding.Length != paddingLength)
        {
            throw new InvalidFormatException("Metadata payload padding is truncated.");
        }
    }

    private static int GetPaddingLength(int payloadLength)
    {
        var remainder = payloadLength % BLOCK_SIZE;
        return remainder == 0 ? 0 : BLOCK_SIZE - remainder;
    }

    private static void ParsePaxRecords(byte[] payload, PaxMetadata pendingMetadata)
    {
        var index = 0;
        while (index < payload.Length)
        {
            var spaceIndex = Array.IndexOf(payload, (byte)' ', index);
            if (spaceIndex <= index)
            {
                throw new InvalidFormatException("Invalid PAX record: missing length separator.");
            }

            var recordLength = ParsePaxRecordLength(payload, index, spaceIndex - index);
            if (recordLength <= 0 || recordLength > payload.Length - index)
            {
                throw new InvalidFormatException(
                    "Invalid PAX record: record length exceeds payload."
                );
            }

            var recordEnd = index + recordLength;
            if (payload[recordEnd - 1] != (byte)'\n')
            {
                throw new InvalidFormatException(
                    "Invalid PAX record: record does not end with newline."
                );
            }

            var keyValueStart = spaceIndex + 1;
            var keyValueLength = recordEnd - keyValueStart - 1;
            var equalsIndex = Array.IndexOf(payload, (byte)'=', keyValueStart, keyValueLength);
            if (equalsIndex <= keyValueStart)
            {
                throw new InvalidFormatException(
                    "Invalid PAX record: missing key/value separator."
                );
            }

            var key = Encoding.UTF8.GetString(payload, keyValueStart, equalsIndex - keyValueStart);
            var valueStart = equalsIndex + 1;
            var valueLength = recordEnd - valueStart - 1;
            var value = Encoding.UTF8.GetString(payload, valueStart, valueLength);

            ApplyPaxKeyValue(pendingMetadata, key, value);
            index = recordEnd;
        }
    }

    private static int ParsePaxRecordLength(byte[] payload, int offset, int length)
    {
        var lengthText = Encoding.ASCII.GetString(payload, offset, length);
        if (
            !int.TryParse(
                lengthText,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var value
            )
        )
        {
            throw new InvalidFormatException($"Invalid PAX record length '{lengthText}'.");
        }

        if (value <= 0)
        {
            throw new InvalidFormatException("Invalid PAX record length: value must be positive.");
        }

        return value;
    }

    private static void ApplyPaxKeyValue(PaxMetadata pendingMetadata, string key, string value)
    {
        switch (key)
        {
            // For interoperability, empty PAX names clear the override and
            // fall back to a GNU extension or the base header.
            case "path":
                pendingMetadata.Name = value.Length == 0 ? null : value;
                break;
            case "linkpath":
                pendingMetadata.LinkName = value.Length == 0 ? null : value;
                break;
            case "size":
                pendingMetadata.Size = ParsePaxInt64(value, key, allowNegative: false);
                break;
            case "mtime":
                pendingMetadata.LastModifiedTime = ParsePaxTimestamp(value, key);
                break;
            case "uid":
                pendingMetadata.UserId = ParsePaxInt64(value, key);
                break;
            case "gid":
                pendingMetadata.GroupId = ParsePaxInt64(value, key);
                break;
            case "mode":
                pendingMetadata.Mode = ParsePaxMode(value);
                break;
        }
    }

    private static long ParsePaxMode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidFormatException("Invalid PAX value for 'mode': value is empty.");
        }

        if (IsOctalDigitsOnly(value))
        {
            return Convert.ToInt64(value, 8);
        }

        return ParsePaxInt64(value, "mode", allowNegative: false);
    }

    private static bool IsOctalDigitsOnly(string value)
    {
        foreach (var ch in value)
        {
            if (ch < '0' || ch > '7')
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static long ParsePaxInt64(string value, string key, bool allowNegative = true)
    {
        if (
            !long.TryParse(
                value,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var parsed
            )
        )
        {
            throw new InvalidFormatException($"Invalid PAX value for '{key}': '{value}'.");
        }

        if (!allowNegative && parsed < 0)
        {
            throw new InvalidFormatException($"Invalid PAX value for '{key}': '{value}'.");
        }

        return parsed;
    }

    private static DateTime ParsePaxTimestamp(string value, string key)
    {
        if (
            !double.TryParse(
                value,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var seconds
            )
        )
        {
            throw new InvalidFormatException($"Invalid PAX value for '{key}': '{value}'.");
        }

        try
        {
            return LibraryDefaults.Time.ToLocalTime(EPOCH.AddSeconds(seconds));
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidFormatException($"Invalid PAX value for '{key}': '{value}'.", ex);
        }
    }

    private static EntryType ReadEntryType(byte[] buffer) => (EntryType)buffer[156];

    private static long ReadSize(byte[] buffer)
    {
        var size =
            (buffer[124] & 0x80) != 0
                ? ReadBase256Size(buffer)
                : ReadAsciiInt64Base8(buffer, 124, 11);

        // Negative sizes can rewind seekable archives; oversized sizes overflow padding.
        // Validate here so ordinary entries and metadata use the same sync/async guard.
        if (size is < 0 or > MAX_ENTRY_SIZE)
        {
            throw new InvalidFormatException($"Invalid TAR entry size: {size}.");
        }

        return size;
    }

    private static long ReadBase256Size(byte[] buffer)
    {
        // Only the last eight bytes fit in a long. Do not silently truncate the
        // remaining value bits, including the sign bits of GNU negative sizes.
        var leadingBits = (buffer[124] & 0x7F) | buffer[125] | buffer[126] | buffer[127];
        if (leadingBits != 0)
        {
            throw new InvalidFormatException("TAR entry size does not fit in 64 bits.");
        }

        return BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(128, 8));
    }

    private static byte[] ReadBlock(BinaryReader reader)
    {
        var buffer = reader.ReadBytes(BLOCK_SIZE);

        if (buffer.Length != 0 && buffer.Length < BLOCK_SIZE)
        {
            throw new InvalidFormatException("Buffer is invalid size");
        }
        return buffer;
    }

    private static void WriteStringBytes(ReadOnlySpan<byte> name, Span<byte> buffer, int length)
    {
        name.CopyTo(buffer);
        var i = Math.Min(length, name.Length);
        buffer.Slice(i, length - i).Clear();
    }

    private static void WriteStringBytes(
        ReadOnlySpan<byte> name,
        Span<byte> buffer,
        int offset,
        int length
    )
    {
        name.CopyTo(buffer.Slice(offset));
        var i = Math.Min(length, name.Length);
        buffer.Slice(offset + i, length - i).Clear();
    }

    private static void WriteStringBytes(string name, byte[] buffer, int offset, int length)
    {
        int i;

        for (i = 0; i < length && i < name.Length; ++i)
        {
            buffer[offset + i] = (byte)name[i];
        }

        for (; i < length; ++i)
        {
            buffer[offset + i] = 0;
        }
    }

    private static void WriteOctalBytes(long value, byte[] buffer, int offset, int length)
    {
        var val = Convert.ToString(value, 8);
        var shift = length - val.Length - 1;
        for (var i = 0; i < shift; i++)
        {
            buffer[offset + i] = (byte)' ';
        }
        for (var i = 0; i < val.Length; i++)
        {
            buffer[offset + i + shift] = (byte)val[i];
        }
    }

    private static int ReadAsciiInt32Base8(byte[] buffer, int offset, int count)
    {
        var s = Encoding.UTF8.GetString(buffer, offset, count).TrimNulls();
        if (string.IsNullOrEmpty(s))
        {
            return 0;
        }
        return Convert.ToInt32(s, 8);
    }

    private static long ReadAsciiInt64Base8(byte[] buffer, int offset, int count)
    {
        var s = Encoding.UTF8.GetString(buffer, offset, count).TrimNulls();
        if (string.IsNullOrEmpty(s))
        {
            return 0;
        }
        return Convert.ToInt64(s, 8);
    }

    private void WriteMetadata(byte[] buffer)
    {
        // Apply defaults only when serializing. Explicit zero values must not be
        // confused with metadata that was never supplied.
        var metadata = Metadata.GetValueOrDefault();
        WriteOctalBytes(metadata.GetModeForWriting(), buffer, 100, 8);
        WriteOwnerId(metadata.UserId ?? 0, buffer, 108);
        WriteOwnerId(metadata.GroupId ?? 0, buffer, 116);
    }

    private void WriteOwnerId(long value, byte[] buffer, int offset)
    {
        if (value is >= 0 and <= MAX_USTAR_OWNER_ID)
        {
            WriteOctalBytes(value, buffer, offset, 8);
            return;
        }

        if (WriteFormat == TarHeaderWriteFormat.USTAR)
        {
            throw new InvalidFormatException(
                $"TAR owner/group ID {value} does not fit USTAR's seven octal digits. Try using GNU Tar format instead."
            );
        }

        // The marker consumes one bit; the remaining 63 bits hold a signed value.
        if (value is < MIN_GNU_OWNER_ID or > MAX_GNU_OWNER_ID)
        {
            throw new InvalidFormatException(
                $"TAR owner/group ID {value} does not fit GNU base-256."
            );
        }
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(offset, 8), value);
        buffer[offset] |= BASE256_MARKER;
    }

    private void WriteSize(byte[] buffer)
    {
        if (Size <= MAX_OCTAL_FIELD_VALUE)
        {
            WriteOctalBytes(Size, buffer, 124, 12);
            return;
        }

        if (WriteFormat == TarHeaderWriteFormat.USTAR)
        {
            throw new InvalidFormatException(
                $"TAR entry size {Size} does not fit USTAR's eleven octal digits. Try using GNU Tar format instead."
            );
        }

        WriteBase256(Size, buffer, 124);
    }

    private void WriteModificationTime(byte[] buffer)
    {
        var modifiedUtc = LibraryDefaults.Time.ToUniversalTime(LastModifiedTime);
        var time = (long)(modifiedUtc - EPOCH).TotalSeconds;
        if (time is >= 0 and <= MAX_OCTAL_FIELD_VALUE)
        {
            WriteOctalBytes(time, buffer, 136, 12);
            return;
        }

        // Octal cannot hold times before 1970 or after 2242-03-16; writing them
        // anyway spills into the size and checksum fields.
        if (WriteFormat == TarHeaderWriteFormat.USTAR)
        {
            throw new InvalidFormatException(
                $"TAR modification time {modifiedUtc:u} does not fit USTAR's eleven octal digits. Try using GNU Tar format instead."
            );
        }

        WriteBase256(time, buffer, 136);
    }

    // GNU base-256: a twelve-byte big-endian two's complement value with the top
    // bit set as a marker. Negative values already have the top bit set.
    private static void WriteBase256(long value, byte[] buffer, int offset)
    {
        var field = buffer.AsSpan(offset, 12);
        field.Slice(0, 4).Fill(value < 0 ? (byte)0xFF : (byte)0);
        BinaryPrimitives.WriteInt64BigEndian(field.Slice(4), value);
        field[0] |= BASE256_MARKER;
    }

    private static DateTime ReadModificationTime(byte[] buffer)
    {
        long seconds;
        if ((buffer[136] & BASE256_MARKER) == 0)
        {
            seconds = ReadAsciiInt64Base8(buffer, 136, 11);
        }
        else
        {
            // GNU tar writes times before 1970 (and after 2242) in base-256.
            var negative = (buffer[136] & BASE256_SIGN_BIT) != 0;
            var extension = negative ? (byte)0xFF : (byte)0;
            seconds = BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(140, 8));
            if (
                buffer[136] != (negative ? (byte)0xFF : BASE256_MARKER)
                || buffer[137] != extension
                || buffer[138] != extension
                || buffer[139] != extension
                || seconds < 0 != negative
            )
            {
                throw new InvalidFormatException("TAR modification time does not fit in 64 bits.");
            }
        }

        try
        {
            return LibraryDefaults.Time.ToLocalTime(EPOCH.AddSeconds(seconds));
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new InvalidFormatException($"Invalid TAR modification time: {seconds}.", ex);
        }
    }

    private static long ReadOwnerId(byte[] buffer, int offset)
    {
        if ((buffer[offset] & BASE256_MARKER) == 0)
        {
            return ReadAsciiInt64Base8(buffer, offset, 7);
        }

        var value = BinaryPrimitives.ReadInt64BigEndian(buffer.AsSpan(offset, 8));
        // Negative values are already sign-extended; positive values only need the
        // base-256 marker cleared. Do not truncate large IDs to a signed 32-bit int.
        return (buffer[offset] & BASE256_SIGN_BIT) != 0 ? value : value & long.MaxValue;
    }

    private static long ReadAsciiInt64(byte[] buffer, int offset, int count)
    {
        var s = Encoding.UTF8.GetString(buffer, offset, count).TrimNulls();
        if (string.IsNullOrEmpty(s))
        {
            return 0;
        }
        return Convert.ToInt64(s, Constants.DefaultCultureInfo);
    }

    private static readonly byte[] eightSpaces =
    {
        (byte)' ',
        (byte)' ',
        (byte)' ',
        (byte)' ',
        (byte)' ',
        (byte)' ',
        (byte)' ',
        (byte)' ',
    };

    internal static bool checkChecksum(byte[] buf)
    {
        const int eightSpacesChksum = 256;
        var buffer = new Span<byte>(buf).Slice(0, 512);
        int posix_sum = eightSpacesChksum;
        int sun_sum = eightSpacesChksum;

        foreach (byte b in buffer)
        {
            posix_sum += b;
            sun_sum += unchecked((sbyte)b);
        }

        // Special case, empty file header
        if (posix_sum == eightSpacesChksum)
        {
            return true;
        }

        // Remove current checksum from calculation
        foreach (byte b in buffer.Slice(148, 8))
        {
            posix_sum -= b;
            sun_sum -= unchecked((sbyte)b);
        }

        // Read and compare checksum for header
        var crc = ReadAsciiInt64Base8(buf, 148, 7);
        if (crc != posix_sum && crc != sun_sum)
        {
            return false;
        }

        return true;
    }

    internal static int RecalculateChecksum(byte[] buf)
    {
        // Set default value for checksum. That is 8 spaces.
        eightSpaces.CopyTo(buf, 148);

        // Calculate checksum
        var headerChecksum = 0;
        foreach (var b in buf)
        {
            headerChecksum += b;
        }
        return headerChecksum;
    }

    internal static int RecalculateAltChecksum(byte[] buf)
    {
        eightSpaces.CopyTo(buf, 148);
        var headerChecksum = 0;
        foreach (var b in buf)
        {
            if ((b & 0x80) == 0x80)
            {
                headerChecksum -= b ^ 0x80;
            }
            else
            {
                headerChecksum += b;
            }
        }
        return headerChecksum;
    }

    public long? DataStartPosition { get; set; }

    public string? Magic { get; set; }
}
