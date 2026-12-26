using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using TsundereRoute.UI.Core.Models;

namespace TsundereRoute.UI.Core.Json;

/// <summary>
/// Source-generated JSON metadata for the backend API, so the same code runs in the
/// trimmed NativeAOT tray without reflection. Every type the API client sends or
/// receives must be listed here (a test checks the client's signatures).
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(RuntimeInfo))]
[JsonSerializable(typeof(HealthResponse))]
[JsonSerializable(typeof(SummarySnapshot))]
[JsonSerializable(typeof(BackendNotification))]
[JsonSerializable(typeof(List<AdapterInfo>))]
[JsonSerializable(typeof(EngineStatus))]
[JsonSerializable(typeof(ModeRequest))]
[JsonSerializable(typeof(ActionRequest))]
[JsonSerializable(typeof(ActionResponse))]
[JsonSerializable(typeof(AppConfig))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(WifiNetworksResponse))]
[JsonSerializable(typeof(WifiConnectRequest))]
[JsonSerializable(typeof(WifiConnectResponse))]
[JsonSerializable(typeof(ClearEventsResponse))]
[JsonSerializable(typeof(PingMonStatus))]
[JsonSerializable(typeof(PingMonHistoryResponse))]
[JsonSerializable(typeof(PingMonConfig))]
[JsonSerializable(typeof(PingMonPresetSaveRequest))]
[JsonSerializable(typeof(PingMonPresetDeleteRequest))]
[JsonSerializable(typeof(TraceStartRequest))]
[JsonSerializable(typeof(TraceStatus))]
[JsonSerializable(typeof(HistoryResponse))]
[JsonSerializable(typeof(ApiErrorResponse))]
public sealed partial class CoreJsonContext : JsonSerializerContext
{
    /// <summary>The metadata for <typeparamref name="T"/>; throws if it was not registered.</summary>
    public static JsonTypeInfo<T> InfoFor<T>() => (JsonTypeInfo<T>)Default.Options.GetTypeInfo(typeof(T));

    /// <summary>The metadata for the runtime type of a request body.</summary>
    public static JsonTypeInfo InfoFor(Type type) => Default.Options.GetTypeInfo(type);
}

/// <summary>Metadata for ui-state.json (indented, case-sensitive like before).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(WindowBoundsState))]
public sealed partial class StateJsonContext : JsonSerializerContext
{
}
