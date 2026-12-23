using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace SharpCompress.IO;

public partial class SourceStream
{
    [Zomp.SyncMethodGenerator.CreateSyncVersion]
    public override async Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (count <= 0)
        {
            return 0;
        }

        var total = count;
        while (count != 0)
        {
            var r = await Current
                .ReadAsync(
                    buffer,
                    offset,
                    (int)Math.Min(count, CurrentLength - Current.Position),
                    cancellationToken
                )
                .ConfigureAwait(false);
            count -= r;
            offset += r;

            if (!IsVolumes && count != 0 && Current.Position == CurrentLength)
            {
                // A zero-byte read at a part boundary can precede more data.
                if (!TryAdvancePart(CurrentLength))
                {
                    break;
                }
            }
            else if (r == 0)
            {
                break;
            }
        }

        return total - count;
    }

#if !LEGACY_DOTNET

    // A large async extraction can suspend here once per compressed input refill.
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        var total = buffer.Length;
        while (!buffer.IsEmpty)
        {
            var r = await Current
                .ReadAsync(
                    buffer.Slice(0, (int)Math.Min(buffer.Length, CurrentLength - Current.Position)),
                    cancellationToken
                )
                .ConfigureAwait(false);
            buffer = buffer.Slice(r);

            if (!IsVolumes && !buffer.IsEmpty && Current.Position == CurrentLength)
            {
                if (!TryAdvancePart(CurrentLength))
                {
                    break;
                }
            }
            else if (r == 0)
            {
                break;
            }
        }

        return total - buffer.Length;
    }
#endif
}
