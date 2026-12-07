using Vortice.Direct3D11;

namespace LiveWallpaper.Rendering;

/// <summary>
/// Times the graphics card's work between <see cref="Begin"/> and <see cref="End"/> with timestamp queries. Results are
/// read a few frames later without waiting, so timing never stalls the processor; a frame is skipped when every query
/// set is still in flight.
/// </summary>
public sealed class GpuFrameTimer : IDisposable
{
    private const int SlotCount = 4;

    private readonly ID3D11DeviceContext _context;
    private readonly Slot[] _slots;
    private int _next;
    private Slot? _active;

    public GpuFrameTimer(GpuDevice gpu)
    {
        ArgumentNullException.ThrowIfNull(gpu);
        _context = gpu.Context;
        var queries = new List<ID3D11Query>(SlotCount * 3);
        try
        {
            for (var i = 0; i < SlotCount * 3; i++)
            {
                var type = i % 3 == 0 ? QueryType.TimestampDisjoint : QueryType.Timestamp;
                queries.Add(gpu.Device.CreateQuery(new QueryDescription(type, QueryFlags.None)));
            }
        }
        catch
        {
            foreach (var query in queries)
            {
                query.Dispose();
            }
            throw;
        }
        _slots = new Slot[SlotCount];
        for (var i = 0; i < SlotCount; i++)
        {
            _slots[i] = new Slot(queries[i * 3], queries[i * 3 + 1], queries[i * 3 + 2]);
        }
    }

    public void Begin()
    {
        var slot = _slots[_next];
        if (slot.IsPending)
        {
            _active = null;
            return;
        }
        _context.Begin(slot.Disjoint);
        _context.End(slot.Start);
        _active = slot;
    }

    public void End()
    {
        if (_active is not { } slot)
        {
            return;
        }
        _context.End(slot.Finish);
        _context.End(slot.Disjoint);
        slot.IsPending = true;
        _active = null;
        _next = (_next + 1) % SlotCount;
    }

    /// <summary>
    /// Reads every finished measurement, oldest first, and returns the newest in milliseconds; null when none finished
    /// since the last call, or the card's clock was unreliable for it (for example while its speed changed).
    /// </summary>
    public double? Collect()
    {
        double? newest = null;
        for (var i = 0; i < SlotCount; i++)
        {
            var slot = _slots[(_next + i) % SlotCount];
            if (!slot.IsPending)
            {
                continue;
            }
            if (!_context.GetData(slot.Disjoint, AsyncGetDataFlags.DoNotFlush, out QueryDataTimestampDisjoint clock)
                || !_context.GetData(slot.Start, AsyncGetDataFlags.DoNotFlush, out ulong start)
                || !_context.GetData(slot.Finish, AsyncGetDataFlags.DoNotFlush, out ulong finish))
            {
                // Queries finish in order, so later slots aren't ready either.
                break;
            }
            slot.IsPending = false;
            if (!clock.Disjoint && clock.Frequency > 0 && finish >= start)
            {
                newest = (finish - start) * 1000.0 / clock.Frequency;
            }
        }
        return newest;
    }

    public void Dispose()
    {
        foreach (var slot in _slots)
        {
            slot.Finish.Dispose();
            slot.Start.Dispose();
            slot.Disjoint.Dispose();
        }
    }

    private sealed class Slot(ID3D11Query disjoint, ID3D11Query start, ID3D11Query finish)
    {
        public ID3D11Query Disjoint { get; } = disjoint;

        public ID3D11Query Start { get; } = start;

        public ID3D11Query Finish { get; } = finish;

        public bool IsPending { get; set; }
    }
}
