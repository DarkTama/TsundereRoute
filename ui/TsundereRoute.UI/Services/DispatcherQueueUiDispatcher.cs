using Microsoft.UI.Dispatching;
using TsundereRoute.UI.Core.Services;

namespace TsundereRoute.UI.Services;

public sealed class DispatcherQueueUiDispatcher : IUiDispatcher
{
    private readonly DispatcherQueue _dispatcherQueue;

    public DispatcherQueueUiDispatcher(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue ?? throw new ArgumentNullException(nameof(dispatcherQueue));
    }

    public bool TryEnqueue(Action action)
    {
        if (_dispatcherQueue.HasThreadAccess)
        {
            action();
            return true;
        }

        return _dispatcherQueue.TryEnqueue(() => action());
    }
}
