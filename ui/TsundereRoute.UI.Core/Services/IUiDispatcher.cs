namespace TsundereRoute.UI.Core.Services;

public interface IUiDispatcher
{
    bool TryEnqueue(Action action);
}

public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public static ImmediateUiDispatcher Instance { get; } = new();

    public bool TryEnqueue(Action action)
    {
        action();
        return true;
    }
}
