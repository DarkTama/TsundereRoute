using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class ReconnectBackoffTests
{
    [Fact]
    public void GetDelay_FollowsExponentialSequenceCappedAt15Seconds()
    {
        double[] expectedSeconds = [1, 2, 4, 8, 15, 15, 15];

        for (int attempt = 0; attempt < expectedSeconds.Length; attempt++)
        {
            TimeSpan actual = ReconnectBackoff.GetDelay(attempt);
            Assert.Equal(TimeSpan.FromSeconds(expectedSeconds[attempt]), actual);
        }
    }

    [Fact]
    public void GetDelay_NegativeAttemptClampsToInitialDelay()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), ReconnectBackoff.GetDelay(-3));
    }
}
