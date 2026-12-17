using System.Collections.Generic;

namespace NinjaPricer;

// The contained item's ID can be populated or replaced after the ground label appears.
// Only the world entity identifies this drop. Its ID is local to the area instance.
internal sealed class NamedDropTracker
{
    private const int Capacity = 4096;
    private readonly HashSet<(uint Area, uint WorldItem)> _seen = new();
    private readonly Queue<(uint Area, uint WorldItem)> _order = new();
    private uint _area;

    internal void UseArea(uint hash) => _area = hash;

    // Wait for a complete identity instead of queuing an alert under a temporary key.
    internal bool CanPlay(uint worldItem) =>
        _area != 0 && worldItem is not (0 or uint.MaxValue) && !_seen.Contains((_area, worldItem));

    // Remember only successful enqueues, so a missing file can be retried after a reload.
    internal void Remember(uint worldItem)
    {
        var key = (_area, worldItem);
        if (!_seen.Add(key)) return;
        _order.Enqueue(key);
        if (_order.Count > Capacity) _seen.Remove(_order.Dequeue());
    }

    internal void Clear()
    {
        _seen.Clear();
        _order.Clear();
    }
}
