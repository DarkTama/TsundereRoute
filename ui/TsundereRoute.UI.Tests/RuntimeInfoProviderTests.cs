using TsundereRoute.UI.Core.Models;
using TsundereRoute.UI.Core.Services;
using Xunit;

namespace TsundereRoute.UI.Tests;

public sealed class RuntimeInfoProviderTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _runtimePath;

    public RuntimeInfoProviderTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "TsundereRouteTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _runtimePath = Path.Combine(_tempDir, "runtime.json");
    }

    [Fact]
    public void ValidRuntimeJsonWithAlivePid_LoadsSuccessfully()
    {
        File.WriteAllText(_runtimePath, """
            {"base_url": "http://127.0.0.1:9099/", "token": "abc123", "pid": 4242, "version": "1.2.3"}
            """);

        using RuntimeInfoProvider provider = new(_runtimePath, isProcessAlive: pid => pid == 4242, watchFile: false);

        Assert.True(provider.IsBackendRunning);
        Assert.Equal("http://127.0.0.1:9099", provider.BaseUrl);
        Assert.Equal("abc123", provider.Token);
        Assert.Equal(4242, provider.Current?.Pid);
        Assert.Equal("1.2.3", provider.Current?.Version);
    }

    [Fact]
    public void DeadPid_ReturnsNullAndNotRunning()
    {
        File.WriteAllText(_runtimePath, """
            {"base_url": "http://127.0.0.1:9099", "token": "abc123", "pid": 9999, "version": "1.2.3"}
            """);

        using RuntimeInfoProvider provider = new(_runtimePath, isProcessAlive: _ => false, watchFile: false);

        Assert.False(provider.IsBackendRunning);
        Assert.Null(provider.Current);
        Assert.Null(provider.BaseUrl);
        Assert.Null(provider.Token);
    }

    [Fact]
    public void MissingOrMalformedFile_ReturnsNull()
    {
        using RuntimeInfoProvider missingProvider = new(_runtimePath, isProcessAlive: _ => true, watchFile: false);
        Assert.False(missingProvider.IsBackendRunning);

        File.WriteAllText(_runtimePath, "{ not valid json");
        Assert.Null(missingProvider.Refresh());
        Assert.False(missingProvider.IsBackendRunning);
    }

    [Fact]
    public void Refresh_DetectsRotatedTokenAndRaisesChanged()
    {
        File.WriteAllText(_runtimePath, """
            {"base_url": "http://127.0.0.1:9099", "token": "token-v1", "pid": 100, "version": "1.0.0"}
            """);

        using RuntimeInfoProvider provider = new(_runtimePath, isProcessAlive: _ => true, watchFile: false);
        Assert.Equal("token-v1", provider.Token);

        RuntimeInfo? observed = null;
        provider.Changed += (_, info) => observed = info;

        File.WriteAllText(_runtimePath, """
            {"base_url": "http://127.0.0.1:9099", "token": "token-v2", "pid": 101, "version": "1.0.0"}
            """);

        RuntimeInfo? refreshed = provider.Refresh();

        Assert.NotNull(refreshed);
        Assert.Equal("token-v2", refreshed!.Token);
        Assert.Equal("token-v2", provider.Token);
        Assert.Equal(refreshed, observed);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }
}
