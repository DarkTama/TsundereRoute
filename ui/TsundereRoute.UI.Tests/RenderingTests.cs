using Xunit;
using TsundereRoute.UI.Core.Rendering;

namespace TsundereRoute.UI.Tests;

public class RenderingTests
{
    [Fact]
    public void UiActivity_is_active_only_when_visible_and_not_minimized()
    {
        UiActivity activity = new();
        Assert.True(activity.IsActive);

        activity.SetState(visible: true, minimized: true);
        Assert.False(activity.IsActive);

        activity.SetState(visible: false, minimized: false);
        Assert.False(activity.IsActive);

        activity.SetState(visible: true, minimized: false);
        Assert.True(activity.IsActive);
    }

    [Fact]
    public void UiActivity_raises_Changed_only_on_transitions()
    {
        UiActivity activity = new();
        List<bool> seen = [];
        activity.Changed += (_, active) => seen.Add(active);

        activity.SetState(true, false);
        activity.SetState(true, true);
        activity.SetState(false, true);
        activity.SetState(true, false);

        Assert.Equal(new[] { false, true }, seen);
    }

    [Fact]
    public void DeferredRender_renders_immediately_when_active()
    {
        int renders = 0;
        DeferredRender gate = new(() => true, () => renders++);

        gate.Request();
        gate.Request();

        Assert.Equal(2, renders);
        Assert.False(gate.IsPending);
    }

    [Fact]
    public void DeferredRender_skips_while_inactive_and_renders_once_on_resume()
    {
        bool active = false;
        int renders = 0;
        DeferredRender gate = new(() => active, () => renders++);

        gate.Request();
        gate.Request();
        gate.Request();
        Assert.Equal(0, renders);
        Assert.True(gate.IsPending);

        active = true;
        gate.Resume();
        gate.Resume();

        Assert.Equal(1, renders);
        Assert.False(gate.IsPending);
    }

    [Fact]
    public void DeferredRender_resume_without_missed_render_does_nothing()
    {
        int renders = 0;
        DeferredRender gate = new(() => true, () => renders++);

        gate.Resume();

        Assert.Equal(0, renders);
    }
}
