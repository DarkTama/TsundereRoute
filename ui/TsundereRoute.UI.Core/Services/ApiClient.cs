using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Services;

public interface IApiClient
{
    Task<HealthResponse> GetHealthAsync(CancellationToken ct = default);
    Task<SummarySnapshot> GetSummaryAsync(CancellationToken ct = default);
    Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync(CancellationToken ct = default);
    Task<SummarySnapshot> SetModeAsync(string mode, CancellationToken ct = default);

    Task<EngineStatus> GetStatusAsync(CancellationToken ct = default);
    Task<EngineStatus> SwitchModeAsync(string mode, CancellationToken ct = default);
    Task<ActionResponse> ExecuteActionAsync(string cmd, string? ssid = null, CancellationToken ct = default);
    Task<AppConfig> GetConfigAsync(CancellationToken ct = default);
    Task<AppConfig> SaveConfigAsync(AppConfig config, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetWifiProfilesAsync(CancellationToken ct = default);
    Task<WifiNetworksResponse> GetWifiNetworksAsync(CancellationToken ct = default);
    Task<WifiConnectResponse> ConnectWifiAsync(string? profile, string? ssid = null, CancellationToken ct = default);
    Task<ClearEventsResponse> ClearEventsAsync(CancellationToken ct = default);

    Task<PingMonStatus> GetPingMonStatusAsync(CancellationToken ct = default);
    Task<PingMonHistoryResponse> GetPingMonHistoryAsync(string target, long? sinceMs = null, CancellationToken ct = default);
    Task<PingMonStatus> StartPingMonAsync(CancellationToken ct = default);
    Task<PingMonStatus> StopPingMonAsync(CancellationToken ct = default);
    Task<PingMonConfig> GetPingMonConfigAsync(CancellationToken ct = default);
    Task<PingMonConfig> SavePingMonConfigAsync(PingMonConfig config, CancellationToken ct = default);
    Task<PingMonConfig> SavePingMonPresetAsync(string name, IReadOnlyList<string>? targets = null, CancellationToken ct = default);
    Task<PingMonConfig> DeletePingMonPresetAsync(string name, CancellationToken ct = default);
    Task<string> ExportPingMonCsvAsync(CancellationToken ct = default);
    Task<TraceStatus> StartTraceAsync(TraceStartRequest request, CancellationToken ct = default);
    Task<TraceStatus> StopTraceAsync(CancellationToken ct = default);
    Task<TraceStatus> GetTraceStatusAsync(CancellationToken ct = default);
    Task<HistoryResponse> GetHistoryAsync(int days = 7, CancellationToken ct = default);
}

public sealed class ApiClient : IApiClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IRuntimeInfoProvider _runtimeInfoProvider;
    private readonly HttpClient _httpClient;

    public ApiClient(IRuntimeInfoProvider runtimeInfoProvider, HttpClient httpClient)
    {
        _runtimeInfoProvider = runtimeInfoProvider ?? throw new ArgumentNullException(nameof(runtimeInfoProvider));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    public Task<HealthResponse> GetHealthAsync(CancellationToken ct = default) =>
        SendJsonAsync<HealthResponse>(HttpMethod.Get, "/api/health", body: null, ct);

    public Task<SummarySnapshot> GetSummaryAsync(CancellationToken ct = default) =>
        SendJsonAsync<SummarySnapshot>(HttpMethod.Get, "/api/summary", body: null, ct);

    public async Task<IReadOnlyList<AdapterInfo>> GetAdaptersAsync(CancellationToken ct = default) =>
        await SendJsonAsync<List<AdapterInfo>>(HttpMethod.Get, "/api/adapters", body: null, ct).ConfigureAwait(false);

    public Task<SummarySnapshot> SetModeAsync(string mode, CancellationToken ct = default) =>
        SendJsonAsync<SummarySnapshot>(HttpMethod.Post, "/api/mode", new ModeRequest { Mode = mode }, ct);

    public Task<EngineStatus> GetStatusAsync(CancellationToken ct = default) =>
        SendJsonAsync<EngineStatus>(HttpMethod.Get, "/api/status", body: null, ct);

    public Task<EngineStatus> SwitchModeAsync(string mode, CancellationToken ct = default) =>
        SendJsonAsync<EngineStatus>(HttpMethod.Post, "/api/switch", new ModeRequest { Mode = mode }, ct);

    public Task<ActionResponse> ExecuteActionAsync(string cmd, string? ssid = null, CancellationToken ct = default) =>
        SendJsonAsync<ActionResponse>(
            HttpMethod.Post,
            "/api/action",
            new ActionRequest { Cmd = cmd, Ssid = ssid ?? string.Empty },
            ct);

    public Task<AppConfig> GetConfigAsync(CancellationToken ct = default) =>
        SendJsonAsync<AppConfig>(HttpMethod.Get, "/api/config", body: null, ct);

    public Task<AppConfig> SaveConfigAsync(AppConfig config, CancellationToken ct = default) =>
        SendJsonAsync<AppConfig>(HttpMethod.Post, "/api/config", config, ct);

    public async Task<IReadOnlyList<string>> GetWifiProfilesAsync(CancellationToken ct = default) =>
        await SendJsonAsync<List<string>>(HttpMethod.Get, "/api/wifi/profiles", body: null, ct).ConfigureAwait(false);

    public Task<WifiNetworksResponse> GetWifiNetworksAsync(CancellationToken ct = default) =>
        SendJsonAsync<WifiNetworksResponse>(HttpMethod.Get, "/api/wifi/networks", body: null, ct);

    public Task<WifiConnectResponse> ConnectWifiAsync(string? profile, string? ssid = null, CancellationToken ct = default) =>
        SendJsonAsync<WifiConnectResponse>(
            HttpMethod.Post,
            "/api/wifi/connect",
            new WifiConnectRequest { Profile = profile ?? string.Empty, Ssid = ssid ?? string.Empty },
            ct);

    public Task<ClearEventsResponse> ClearEventsAsync(CancellationToken ct = default) =>
        SendJsonAsync<ClearEventsResponse>(HttpMethod.Post, "/api/events/clear", body: null, ct);

    public Task<PingMonStatus> GetPingMonStatusAsync(CancellationToken ct = default) =>
        SendJsonAsync<PingMonStatus>(HttpMethod.Get, "/api/pingmon/status", body: null, ct);

    public async Task<PingMonHistoryResponse> GetPingMonHistoryAsync(string target, long? sinceMs = null, CancellationToken ct = default)
    {
        string path = $"/api/pingmon/history?target={Uri.EscapeDataString(target)}";
        if (sinceMs.HasValue)
        {
            path += $"&since={sinceMs.Value}";
        }

        return await SendJsonAsync<PingMonHistoryResponse>(HttpMethod.Get, path, body: null, ct).ConfigureAwait(false);
    }

    public Task<PingMonStatus> StartPingMonAsync(CancellationToken ct = default) =>
        SendJsonAsync<PingMonStatus>(HttpMethod.Post, "/api/pingmon/start", body: null, ct);

    public Task<PingMonStatus> StopPingMonAsync(CancellationToken ct = default) =>
        SendJsonAsync<PingMonStatus>(HttpMethod.Post, "/api/pingmon/stop", body: null, ct);

    public Task<PingMonConfig> GetPingMonConfigAsync(CancellationToken ct = default) =>
        SendJsonAsync<PingMonConfig>(HttpMethod.Get, "/api/pingmon/config", body: null, ct);

    public Task<PingMonConfig> SavePingMonConfigAsync(PingMonConfig config, CancellationToken ct = default) =>
        SendJsonAsync<PingMonConfig>(HttpMethod.Post, "/api/pingmon/config", config, ct);

    public Task<PingMonConfig> SavePingMonPresetAsync(string name, IReadOnlyList<string>? targets = null, CancellationToken ct = default) =>
        SendJsonAsync<PingMonConfig>(
            HttpMethod.Post,
            "/api/pingmon/preset/save",
            new PingMonPresetSaveRequest { Name = name, Targets = targets },
            ct);

    public Task<PingMonConfig> DeletePingMonPresetAsync(string name, CancellationToken ct = default) =>
        SendJsonAsync<PingMonConfig>(
            HttpMethod.Post,
            "/api/pingmon/preset/delete",
            new PingMonPresetDeleteRequest { Name = name },
            ct);

    public async Task<string> ExportPingMonCsvAsync(CancellationToken ct = default)
    {
        using HttpResponseMessage response = await SendWithAuthRetryAsync(HttpMethod.Get, "/api/pingmon/export.csv", null, ct)
            .ConfigureAwait(false);
        return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    public Task<TraceStatus> StartTraceAsync(TraceStartRequest request, CancellationToken ct = default) =>
        SendJsonAsync<TraceStatus>(HttpMethod.Post, "/api/trace/start", request, ct);

    public Task<TraceStatus> StopTraceAsync(CancellationToken ct = default) =>
        SendJsonAsync<TraceStatus>(HttpMethod.Post, "/api/trace/stop", body: null, ct);

    public Task<TraceStatus> GetTraceStatusAsync(CancellationToken ct = default) =>
        SendJsonAsync<TraceStatus>(HttpMethod.Get, "/api/trace/status", body: null, ct);

    public Task<HistoryResponse> GetHistoryAsync(int days = 7, CancellationToken ct = default) =>
        SendJsonAsync<HistoryResponse>(HttpMethod.Get, $"/api/history?days={days}", null, ct);

    private async Task<T> SendJsonAsync<T>(HttpMethod method, string relativePath, object? body, CancellationToken ct)
    {
        string? jsonBody = body is null ? null : JsonSerializer.Serialize(body, JsonOptions);
        using HttpResponseMessage response = await SendWithAuthRetryAsync(method, relativePath, jsonBody, ct)
            .ConfigureAwait(false);

        string payload = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        T? result = JsonSerializer.Deserialize<T>(payload, JsonOptions);
        if (result is null)
        {
            throw new ApiException(response.StatusCode, "Empty or invalid JSON response.", payload);
        }

        return result;
    }

    private async Task<HttpResponseMessage> SendWithAuthRetryAsync(
        HttpMethod method,
        string relativePath,
        string? jsonBody,
        CancellationToken ct)
    {
        RuntimeInfo runtime = _runtimeInfoProvider.Current
            ?? _runtimeInfoProvider.Refresh()
            ?? throw new BackendNotRunningException();

        HttpResponseMessage response = await SendOnceAsync(runtime, method, relativePath, jsonBody, ct).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();

            RuntimeInfo? refreshed = _runtimeInfoProvider.Refresh();
            if (refreshed is null)
            {
                throw new BackendNotRunningException();
            }

            response = await SendOnceAsync(refreshed, method, relativePath, jsonBody, ct).ConfigureAwait(false);
        }

        if (!response.IsSuccessStatusCode)
        {
            string raw = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            HttpStatusCode status = response.StatusCode;
            response.Dispose();

            string message = ExtractErrorMessage(raw, status);
            if (status == HttpStatusCode.Unauthorized)
            {
                throw new ApiUnauthorizedException(message, raw);
            }

            throw new ApiException(status, message, raw);
        }

        return response;
    }

    private async Task<HttpResponseMessage> SendOnceAsync(
        RuntimeInfo runtime,
        HttpMethod method,
        string relativePath,
        string? jsonBody,
        CancellationToken ct)
    {
        string url = $"{runtime.BaseUrl.TrimEnd('/')}{relativePath}";
        using HttpRequestMessage request = new(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", runtime.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        if (jsonBody is not null)
        {
            request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    private static string ExtractErrorMessage(string rawBody, HttpStatusCode status)
    {
        if (!string.IsNullOrWhiteSpace(rawBody))
        {
            try
            {
                ApiErrorResponse? parsed = JsonSerializer.Deserialize<ApiErrorResponse>(rawBody, JsonOptions);
                if (!string.IsNullOrWhiteSpace(parsed?.Error))
                {
                    return parsed.Error;
                }
            }
            catch (JsonException)
            {
                // Fall back to trimmed plain-text response body.
            }

            return rawBody.Trim();
        }

        return status.ToString();
    }
}
