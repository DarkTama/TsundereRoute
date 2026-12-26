using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace TsundereRoute.UI.Core.PingTracer;

public sealed record PingStatsRowSnapshot(
    string Id,
    int ColorIndex,
    string DisplayName,
    string CurrentText,
    string AvgText,
    string MinText,
    string MaxText,
    string JitterText,
    string LossText,
    string RemoveAutomationName,
    string IpText = "");

public partial class PingStatsRowModel : ObservableObject
{
    public PingStatsRowModel(PingStatsRowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Id = snapshot.Id;
        _colorIndex = snapshot.ColorIndex;
        _displayName = snapshot.DisplayName;
        _currentText = snapshot.CurrentText;
        _avgText = snapshot.AvgText;
        _minText = snapshot.MinText;
        _maxText = snapshot.MaxText;
        _jitterText = snapshot.JitterText;
        _lossText = snapshot.LossText;
        _removeAutomationName = snapshot.RemoveAutomationName;
        _ipText = snapshot.IpText;
    }

    public string Id { get; }

    [ObservableProperty]
    private int _colorIndex;

    [ObservableProperty]
    private string _displayName;

    [ObservableProperty]
    private string _currentText;

    [ObservableProperty]
    private string _avgText;

    [ObservableProperty]
    private string _minText;

    [ObservableProperty]
    private string _maxText;

    [ObservableProperty]
    private string _jitterText;

    [ObservableProperty]
    private string _lossText;

    [ObservableProperty]
    private string _removeAutomationName;

    /// <summary>The IP shown under the host name; empty when there is none to show.</summary>
    [ObservableProperty]
    private string _ipText;

    public virtual void Apply(PingStatsRowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ColorIndex = snapshot.ColorIndex;
        DisplayName = snapshot.DisplayName;
        CurrentText = snapshot.CurrentText;
        AvgText = snapshot.AvgText;
        MinText = snapshot.MinText;
        MaxText = snapshot.MaxText;
        JitterText = snapshot.JitterText;
        LossText = snapshot.LossText;
        RemoveAutomationName = snapshot.RemoveAutomationName;
        IpText = snapshot.IpText;
    }
}

public class PingStatsTableModel<TRow> where TRow : PingStatsRowModel
{
    private readonly Func<PingStatsRowSnapshot, TRow> _rowFactory;
    private readonly ObservableCollection<TRow> _rows = [];

    public PingStatsTableModel(Func<PingStatsRowSnapshot, TRow> rowFactory)
    {
        _rowFactory = rowFactory ?? throw new ArgumentNullException(nameof(rowFactory));
    }

    public ObservableCollection<TRow> Rows => _rows;

    public void Update(IReadOnlyList<PingStatsRowSnapshot>? incoming)
    {
        if (incoming is null || incoming.Count == 0)
        {
            if (_rows.Count > 0)
            {
                _rows.Clear();
            }

            return;
        }

        Dictionary<string, int> remainingCounts = new(incoming.Count, StringComparer.Ordinal);
        foreach (PingStatsRowSnapshot row in incoming)
        {
            remainingCounts[row.Id] = remainingCounts.GetValueOrDefault(row.Id) + 1;
        }

        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            string id = _rows[i].Id;
            if (remainingCounts.TryGetValue(id, out int remaining) && remaining > 0)
            {
                remainingCounts[id] = remaining - 1;
            }
            else
            {
                _rows.RemoveAt(i);
            }
        }

        for (int targetIndex = 0; targetIndex < incoming.Count; targetIndex++)
        {
            PingStatsRowSnapshot next = incoming[targetIndex];
            if (targetIndex < _rows.Count && string.Equals(_rows[targetIndex].Id, next.Id, StringComparison.Ordinal))
            {
                _rows[targetIndex].Apply(next);
                continue;
            }

            int existingIndex = -1;
            for (int j = targetIndex + 1; j < _rows.Count; j++)
            {
                if (string.Equals(_rows[j].Id, next.Id, StringComparison.Ordinal))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex >= 0)
            {
                _rows.Move(existingIndex, targetIndex);
                _rows[targetIndex].Apply(next);
            }
            else
            {
                _rows.Insert(targetIndex, _rowFactory(next));
            }
        }

        while (_rows.Count > incoming.Count)
        {
            _rows.RemoveAt(_rows.Count - 1);
        }
    }

    public void Clear()
    {
        if (_rows.Count > 0)
        {
            _rows.Clear();
        }
    }
}

public sealed class PingStatsTableModel : PingStatsTableModel<PingStatsRowModel>
{
    public PingStatsTableModel() : base(snapshot => new PingStatsRowModel(snapshot))
    {
    }
}
