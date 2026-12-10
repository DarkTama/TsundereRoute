using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Dashboard;

public sealed class EventListModel
{
    public const int DefaultMaxEvents = 100;

    private readonly int _maxEvents;
    private readonly List<EngineEvent> _events = [];

    public EventListModel(int maxEvents = DefaultMaxEvents)
    {
        if (maxEvents <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEvents));
        }

        _maxEvents = maxEvents;
    }

    public IReadOnlyList<EngineEvent> Events => _events;

    public int Count => _events.Count;

    public void Update(IEnumerable<EngineEvent>? events)
    {
        _events.Clear();
        if (events is null)
        {
            return;
        }

        IEnumerable<EngineEvent> ordered = events
            .OrderByDescending(e => e.Timestamp)
            .ThenByDescending(e => e.Id)
            .Take(_maxEvents);

        _events.AddRange(ordered);
    }

    public void Clear()
    {
        _events.Clear();
    }
}
