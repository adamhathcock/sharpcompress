using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using SharpCompress.Common;
using SharpCompress.IO;
using SharpCompress.Services;

namespace SharpCompress;

internal static partial class Utility
{
    /// <summary>
    /// Gets the appropriate StringComparison for path checks based on the file system.
    /// Windows uses case-insensitive file systems, while Unix-like systems use case-sensitive file systems.
    /// </summary>
    internal static StringComparison PathComparison =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly HashSet<char> invalidChars = new(Path.GetInvalidFileNameChars());

    public static ReadOnlyCollection<T> ToReadOnly<T>(this IList<T> items) => new(items);

    /// <summary>
    /// Performs an unsigned bitwise right shift with the specified number
    /// </summary>
    /// <param name="number">Number to operate on</param>
    /// <param name="bits">Amount of bits to shift</param>
    /// <returns>The resulting number from the shift operation</returns>
    public static int URShift(int number, int bits) => (int)((uint)number >> bits);

    /// <summary>
    /// Performs an unsigned bitwise right shift with the specified number
    /// </summary>
    /// <param name="number">Number to operate on</param>
    /// <param name="bits">Amount of bits to shift</param>
    /// <returns>The resulting number from the shift operation</returns>
    public static long URShift(long number, int bits) => (long)((ulong)number >> bits);

    public static void SetSize(this List<byte> list, int count)
    {
        if (count > list.Count)
        {
            // Ensure the list only needs to grow once
            list.Capacity = count;
            for (var i = list.Count; i < count; i++)
            {
                list.Add(0x0);
            }
        }
        else
        {
            list.RemoveRange(count, list.Count - count);
        }
    }

    public static void ForEach<T>(this IEnumerable<T> items, Action<T> action)
    {
        foreach (var item in items)
        {
            action(item);
        }
    }

    public static IEnumerable<T> AsEnumerable<T>(this T item)
    {
        yield return item;
    }

    public static DateTime DosDateToDateTime(ushort iDate, ushort iTime, bool useFallback = true)
    {
        var year = (iDate / 512) + 1980;
        var month = iDate % 512 / 32;
        var day = iDate % 512 % 32;
        var hour = iTime / 2048;
        var minute = iTime % 2048 / 32;
        var second = iTime % 2048 % 32 * 2;

        var invalidDate = iDate == ushort.MaxValue || month == 0 || day == 0;
        if (!useFallback && (invalidDate || iTime == ushort.MaxValue))
        {
            return DateTime.MinValue;
        }

        if (invalidDate)
        {
            year = 1980;
            month = 1;
            day = 1;
        }

        if (iTime == ushort.MaxValue)
        {
            hour = minute = second = 0;
        }

        DateTime dt;
        try
        {
            dt = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Local);
        }
        catch
        {
            dt = new DateTime();
        }
        return dt;
    }

    private static readonly DateTime dosDateTimeMin = new(1980, 1, 1, 0, 0, 0);
    private static readonly DateTime dosDateTimeMax = new(2107, 12, 31, 23, 59, 58);

    public static uint DateTimeToDosTime(this DateTime? dateTime)
    {
        if (dateTime is null)
        {
            return 0;
        }

        var localDateTime = LibraryDefaults.Time.ToLocalTime(dateTime.Value);

        // The 7-bit year field only covers 1980 to 2107. Clamp other times to
        // that range instead of letting the year wrap around.
        if (localDateTime < dosDateTimeMin)
        {
            localDateTime = dosDateTimeMin;
        }
        else if (localDateTime > dosDateTimeMax)
        {
            localDateTime = dosDateTimeMax;
        }

        return (uint)(
            (localDateTime.Second / 2)
            | (localDateTime.Minute << 5)
            | (localDateTime.Hour << 11)
            | (localDateTime.Day << 16)
            | (localDateTime.Month << 21)
            | ((localDateTime.Year - 1980) << 25)
        );
    }

    public static DateTime DosDateToDateTime(uint iTime, bool useFallback = true) =>
        DosDateToDateTime((ushort)(iTime / 65536), (ushort)(iTime % 65536), useFallback);

    /// <summary>
    /// Convert Unix time value to a DateTime object.
    /// </summary>
    /// <param name="unixtime">The Unix time stamp you want to convert to DateTime.</param>
    /// <returns>Returns a DateTime object that represents value of the Unix time.</returns>
    public static DateTime UnixTimeToDateTime(long unixtime)
    {
        var sTime = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        return sTime.AddSeconds(unixtime);
    }

    extension(Stream source)
    {
        public long TransferTo(Stream destination, long maxLength, int? bufferSize)
        {
            // Use ReadOnlySubStream to limit reading and leverage framework's CopyTo
            using var limitedStream = new IO.ReadOnlySubStream(source, maxLength);
            limitedStream.CopyTo(destination, bufferSize ?? Constants.BufferSize);
            return limitedStream.Position;
        }

        public async ValueTask SkipAsync(
            long advanceAmount,
            CancellationToken cancellationToken = default
        )
        {
            if (source.CanSeek && source is not SharpCompressStream)
            {
                source.Position += advanceAmount;
                return;
            }

            var array = ArrayPool<byte>.Shared.Rent(Constants.BufferSize);
            try
            {
                while (advanceAmount > 0)
                {
                    var toRead = (int)Math.Min(array.Length, advanceAmount);
                    var read = await source
                        .ReadAsync(array, 0, toRead, cancellationToken)
                        .ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }

                    advanceAmount -= read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(array);
            }
        }

#if NET8_0_OR_GREATER
        public bool ReadFully(byte[] buffer)
        {
            try
            {
                source.ReadExactly(buffer);
                return true;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }

        public bool ReadFully(Span<byte> buffer)
        {
            try
            {
                source.ReadExactly(buffer);
                return true;
            }
            catch (EndOfStreamException)
            {
                return false;
            }
        }
#else
        public bool ReadFully(byte[] buffer)
        {
            var total = 0;
            int read;
            while ((read = source.Read(buffer, total, buffer.Length - total)) > 0)
            {
                total += read;
                if (total >= buffer.Length)
                {
                    return true;
                }
            }

            return (total >= buffer.Length);
        }

        public bool ReadFully(Span<byte> buffer)
        {
            var total = 0;
            int read;
            while ((read = source.Read(buffer.Slice(total, buffer.Length - total))) > 0)
            {
                total += read;
                if (total >= buffer.Length)
                {
                    return true;
                }
            }

            return (total >= buffer.Length);
        }
#endif

        /// <summary>
        /// Read exactly the requested number of bytes from a stream. Throws EndOfStreamException if not enough data is available.
        /// </summary>
        public void ReadExact(byte[] buffer, int offset, int length)
        {
#if LEGACY_DOTNET
            if (source is null)
            {
                throw new ArgumentNullException();
            }
#else
            ThrowHelper.ThrowIfNull(source);
#endif

            ThrowHelper.ThrowIfNull(buffer);

            if (offset < 0 || offset > buffer.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(offset));
            }

            if (length < 0 || length > buffer.Length - offset)
            {
                throw new ArgumentOutOfRangeException(nameof(length));
            }

            while (length > 0)
            {
                var fetched = source.Read(buffer, offset, length);
                if (fetched <= 0)
                {
                    throw new IncompleteArchiveException("Unexpected end of stream.");
                }

                offset += fetched;
                length -= fetched;
            }
        }
    }

    public static string TrimNulls(this string source) => source.Replace('\0', ' ').Trim();

    /// <summary>
    /// Normalizes TAR and ZIP entry names while preserving colons outside a drive prefix.
    /// </summary>
    internal static string NormalizeTarOrZipEntryName(string name)
    {
        // Leading separators can hide a drive prefix, as in "/C:/dir/file.txt".
        name = name.Replace('\\', '/').TrimStart('/');
        if (name.Length >= 2 && name[1] == ':' && (name[0] | 0x20) is >= 'a' and <= 'z')
        {
            name = name.Substring(2);
        }
        return name.Trim('/');
    }

    /// <summary>
    /// Swap the endianness of a UINT32
    /// </summary>
    /// <param name="number">The UINT32 you want to swap his endianness</param>
    /// <returns>Return the new UINT32 in the other endianness format</returns>
    public static uint SwapUINT32(uint number) =>
        (number >> 24)
        | ((number << 8) & 0x00FF0000)
        | ((number >> 8) & 0x0000FF00)
        | (number << 24);

    /// <summary>
    /// Insert a little endian UINT32 into a byte array
    /// </summary>
    /// <param name="buffer">The buffer to insert into</param>
    /// <param name="number">The UINT32 to insert</param>
    /// <param name="offset">Offset of the buffer to insert into</param>
    public static void SetLittleUInt32(ref byte[] buffer, uint number, long offset)
    {
        buffer[offset] = (byte)(number);
        buffer[offset + 1] = (byte)(number >> 8);
        buffer[offset + 2] = (byte)(number >> 16);
        buffer[offset + 3] = (byte)(number >> 24);
    }

    /// <summary>
    /// Insert a big endian UINT32 into a byte array
    /// </summary>
    /// <param name="buffer">The buffer to insert into</param>
    /// <param name="number">The UINT32 to insert</param>
    /// <param name="offset">Offset of the buffer to insert into</param>
    public static void SetBigUInt32(ref byte[] buffer, uint number, long offset)
    {
        buffer[offset] = (byte)(number >> 24);
        buffer[offset + 1] = (byte)(number >> 16);
        buffer[offset + 2] = (byte)(number >> 8);
        buffer[offset + 3] = (byte)number;
    }

    public static string ReplaceInvalidFileNameChars(string fileName) =>
        ReplaceInvalidChars(fileName, preserveSeparators: false);

    public static string ReplaceInvalidDirectoryNameChars(string directory)
    {
        // Replacing the colon of a drive would hide a path that has to be rejected.
#if NETFRAMEWORK
        // Framework's IsPathRooted rejects invalid characters before we can replace them.
        // Match its root prefixes without validating the rest of the path.
        var rooted =
            directory is ['/', ..]
            || (Path.DirectorySeparatorChar == '\\' && directory is ['\\', ..] or [_, ':', ..]);
#else
        var rooted = Path.IsPathRooted(directory);
#endif
        if (rooted)
        {
            return directory;
        }

        return ReplaceInvalidChars(directory, preserveSeparators: true);
    }

    private static string ReplaceInvalidChars(string value, bool preserveSeparators)
    {
        char[]? replaced = null;
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (
                preserveSeparators
                && (c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar)
            )
            {
                continue;
            }
            if (invalidChars.Contains(c))
            {
                replaced ??= value.ToCharArray();
                replaced[i] = '_';
            }
        }
        return replaced is null ? value : new string(replaced);
    }
}
