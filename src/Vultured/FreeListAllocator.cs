namespace Vultured;

/// <summary>
/// Hands out aligned ranges of an abstract address space and merges them back on free.
/// Kept free of Vulkan types so the offset maths can be unit tested without a GPU.
/// </summary>
internal sealed class FreeListAllocator
{
    // Sorted by offset and never adjacent: Free merges neighbours.
    private readonly List<(ulong Offset, ulong Size)> _free = [];

    public ulong Capacity { get; }
    public ulong FreeBytes { get; private set; }
    public IReadOnlyList<(ulong Offset, ulong Size)> FreeRanges => _free;

    public FreeListAllocator(ulong capacity)
    {
        if (capacity == 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        FreeBytes = capacity;
        _free.Add((0, capacity));
    }

    /// <summary>First-fit allocation. Alignment padding stays in the free list, so Free needs only the requested size.</summary>
    public bool TryAllocate(ulong size, ulong alignment, out ulong offset)
    {
        if (size == 0) throw new ArgumentOutOfRangeException(nameof(size));
        if (alignment == 0) alignment = 1;

        for (var i = 0; i < _free.Count; i++)
        {
            var (start, length) = _free[i];
            var aligned = (start + alignment - 1) / alignment * alignment;
            var padding = aligned - start;
            if (padding >= length || length - padding < size) continue;

            var tail = length - padding - size;
            _free.RemoveAt(i);
            var insertAt = i;
            if (padding > 0) _free.Insert(insertAt++, (start, padding));
            if (tail > 0) _free.Insert(insertAt, (aligned + size, tail));

            FreeBytes -= size;
            offset = aligned;
            return true;
        }
        offset = 0;
        return false;
    }

    public void Free(ulong offset, ulong size)
    {
        if (size == 0 || offset + size > Capacity)
            throw new ArgumentOutOfRangeException(nameof(size), "Range lies outside the allocator.");

        var index = _free.FindIndex(r => r.Offset > offset);
        if (index < 0) index = _free.Count;

        if (index > 0 && _free[index - 1].Offset + _free[index - 1].Size > offset)
            throw new ArgumentException("Range overlaps a free range (double free?).", nameof(offset));
        if (index < _free.Count && offset + size > _free[index].Offset)
            throw new ArgumentException("Range overlaps a free range (double free?).", nameof(offset));

        var start = offset;
        var length = size;
        if (index < _free.Count && _free[index].Offset == offset + size)
        {
            length += _free[index].Size;
            _free.RemoveAt(index);
        }
        if (index > 0 && _free[index - 1].Offset + _free[index - 1].Size == start)
        {
            start = _free[index - 1].Offset;
            length += _free[index - 1].Size;
            _free.RemoveAt(--index);
        }
        _free.Insert(index, (start, length));
        FreeBytes += size;
    }
}
