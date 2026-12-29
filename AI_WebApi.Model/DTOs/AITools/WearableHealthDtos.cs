using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace AI_WebApi.Model.DTOs.AITools;

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy))]
public class WearableStatusRequest
{
    public DifySystemContextDto? SystemContext { get; init; }
    public string? DataScope { get; init; }
    public string Provider { get; init; } = "huawei";
}

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy))]
public sealed class WearableSummaryRequest : WearableStatusRequest
{
    public string Period { get; init; } = "day";
    public string? Date { get; init; }
}

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy))]
public sealed class WearableMetricsRequest : WearableStatusRequest
{
    public string[] Metrics { get; init; } = Array.Empty<string>();
    public string? StartDate { get; init; }
    public string? EndDate { get; init; }
    public string Granularity { get; init; } = "day";
}

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy), ItemNullValueHandling = NullValueHandling.Ignore)]
public sealed class WearableHealthDto
{
    public string PatientRef { get; init; } = string.Empty;
    public string Provider => "huawei";
    public bool? Bound { get; init; }
    public bool? Authorized { get; init; }
    public string? LastSyncStatus { get; init; }
    public string? LastSyncStart { get; init; }
    public string? LastSyncEnd { get; init; }
    public int? LastSyncRecords { get; init; }
    public string? Period { get; init; }
    public string? StartDate { get; init; }
    public string? EndDate { get; init; }
    public int? RequestedDays { get; init; }
    public int? DaysWithData { get; init; }
    public bool? IncludesToday { get; init; }
    public string? LastDataSync { get; init; }
    public IReadOnlyDictionary<string, string>? Units { get; init; }
    public IReadOnlyList<WearableDay>? Items { get; init; }
    public IReadOnlyDictionary<string, WearableStatistic>? Summary { get; init; }
}

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy))]
public sealed record WearableDay(string Date, Dictionary<string, decimal> Values);

[JsonObject(NamingStrategyType = typeof(SnakeCaseNamingStrategy))]
public sealed record WearableStatistic(int Days, decimal Average, decimal Minimum, decimal Maximum,
    [property: JsonProperty(NullValueHandling = NullValueHandling.Ignore)] decimal? Total);
