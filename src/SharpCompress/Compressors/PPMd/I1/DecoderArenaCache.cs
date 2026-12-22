using System;

namespace SharpCompress.Compressors.PPMd.I1;

// One idle dictionary per ZIP volume. Never share a live model, and never
// retain more than the standard 16 MiB dictionary plus allocator metadata.
internal sealed class DecoderArenaCache
{
    private readonly object _gate = new();
    private byte[]? _idle;
    private bool _closed;

    internal byte[]? Take(int length)
    {
        lock (_gate)
        {
            var arena = _idle;
            _idle = null;
            return arena?.Length == length ? arena : null;
        }
    }

    internal void Return(byte[] arena)
    {
        if (arena.Length > Allocator.HeapOffset + (16 << 20))
        {
            return;
        }

        // Models can contain past output. Clear before making the array
        // available to another entry, even if its properties are identical.
        Array.Clear(arena, 0, arena.Length);
        lock (_gate)
        {
            if (!_closed)
            {
                _idle ??= arena;
            }
        }
    }

    internal void Close()
    {
        lock (_gate)
        {
            _closed = true;
            _idle = null;
        }
    }
}
