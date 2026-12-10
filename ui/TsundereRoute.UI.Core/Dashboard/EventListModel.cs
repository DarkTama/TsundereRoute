using System.Collections.ObjectModel;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Dashboard;

public sealed class EventListModel
{
    public const int DefaultMaxEvents = 100;

    private readonly int _maxEvents;
    private readonly ObservableCollection<EngineEvent> _events = [];

    public EventListModel(int maxEvents = DefaultMaxEvents)
    {
        if (maxEvents <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEvents));
        }

        _maxEvents = maxEvents;
    }

    public ObservableCollection<EngineEvent> Events => _events;

    public int Count => _events.Count;

    public void Update(IEnumerable<EngineEvent>? events)
    {
        if (events is null)
        {
            if (_events.Count > 0)
            {
                _events.Clear();
            }

            return;
        }

        List<EngineEvent> target = events
            .OrderByDescending(e => e.Timestamp)
            .ThenByDescending(e => e.Id)
            .Take(_maxEvents)
            .ToList();

        if (target.Count == 0)
        {
            if (_events.Count > 0)
            {
                _events.Clear();
            }

            return;
        }

        Dictionary<EventKey, int> remainingCounts = new(target.Count);
        foreach (EngineEvent ev in target)
        {
            EventKey key = GetKey(ev);
            remainingCounts[key] = remainingCounts.GetValueOrDefault(key) + 1;
        }

        for (int i = _events.Count - 1; i >= 0; i--)
        {
            EventKey key = GetKey(_events[i]);
            if (remainingCounts.TryGetValue(key, out int remaining) && remaining > 0)
            {
                remainingCounts[key] = remaining - 1;
            }
            else
            {
                _events.RemoveAt(i);
            }
        }

        for (int targetIndex = 0; targetIndex < target.Count; targetIndex++)
        {
            EngineEvent desired = target[targetIndex];
            EventKey desiredKey = GetKey(desired);

            if (targetIndex < _events.Count && GetKey(_events[targetIndex]) == desiredKey)
            {
                if (!Equals(_events[targetIndex], desired))
                {
                    _events[targetIndex] = desired;
                }

                continue;
            }

            int existingIndex = -1;
            for (int j = targetIndex + 1; j < _events.Count; j++)
            {
                if (GetKey(_events[j]) == desiredKey)
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                _events.Move(existingIndex, targetIndex);
                if (!Equals(_events[targetIndex], desired))
                {
                    _events[targetIndex] = desired;
                }
            }
            else
            {
                _events.Insert(targetIndex, desired);
            }
        }

        while (_events.Count > target.Count)
        {
            _events.RemoveAt(_events.Count - 1);
        }
    }

    public void Clear()
    {
        if (_events.Count > 0)
        {
            _events.Clear();
        }
    }

    private static EventKey GetKey(EngineEvent ev) => new(ev.Id, ev.Timestamp);

    private readonly record struct EventKey(long Id, DateTimeOffset Timestamp);
}
