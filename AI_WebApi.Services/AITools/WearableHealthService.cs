using System.Globalization;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Repository.AITools;
using Newtonsoft.Json.Linq;

namespace AI_WebApi.Services.AITools;

public sealed class WearableHealthService : IWearableHealthService
{
    private readonly IWearableHealthRepository _repository;
    public WearableHealthService(IWearableHealthRepository repository) => _repository = repository;

    private sealed record Metric(string LocalType, string ReadScope, string Unit, bool Additive,
        Func<WearableSample, decimal?> Read);

    private static readonly Dictionary<string, Metric> Metrics = new(StringComparer.Ordinal)
    {
        ["steps"] = new("STEP", "step", "步", true, s => s.Steps),
        ["distance"] = new("DISTANCE", "distance", "米", true, s => s.DistanceMeters),
        ["calories"] = new("CALORIES", "calories", "千卡", true, s => s.Calories),
        ["activity"] = new("DAILY_ACTIVITY", "dailyactivitysummary", "分钟", true, s => s.ActivityDurationMin),
        ["heart_rate"] = new("HEART_RATE", "heartrate", "次/分", false, s => s.HeartRate),
        ["sleep"] = new("SLEEP", "sleep", "分钟", true, s => s.SleepDurationMin),
        ["blood_oxygen"] = new("BLOOD_OXYGEN", "oxygensaturation", "%", false, s => s.BloodOxygen),
        ["stress"] = new("STRESS", "stress", "分", false, s => s.StressScore)
    };

    private static string[] EnabledMetrics(WearableSource source)
    {
        if (string.IsNullOrWhiteSpace(source.GrantedScope) || string.IsNullOrWhiteSpace(source.AuthorizedDataTypes))
            return Array.Empty<string>();
        var granted = source.GrantedScope.Split(new[] { ' ', ',', '\t', '\r', '\n' },
            StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        try
        {
            var enabled = JArray.Parse(source.AuthorizedDataTypes).Where(x => x.Type == JTokenType.String)
                .Select(x => x.ToString()).ToHashSet(StringComparer.Ordinal);
            return Metrics.Where(x => enabled.Contains(x.Value.LocalType) &&
                granted.Contains($"https://www.huawei.com/healthkit/{x.Value.ReadScope}.read"))
                .Select(x => x.Key).ToArray();
        }
        catch (Newtonsoft.Json.JsonException) { return Array.Empty<string>(); }
    }

    public Task<ToolResponseDto<WearableHealthDto>> StatusAsync(TrustedPatientContext context,
        WearableStatusRequest request, string requestId, CancellationToken ct) =>
        ReadAsync(context, request, "get_wearable_health_status", requestId, ct);

    public Task<ToolResponseDto<WearableHealthDto>> SummaryAsync(TrustedPatientContext context,
        WearableSummaryRequest request, string requestId, CancellationToken ct) =>
        ReadAsync(context, request, "get_wearable_health_summary", requestId, ct);

    public Task<ToolResponseDto<WearableHealthDto>> MetricsAsync(TrustedPatientContext context,
        WearableMetricsRequest request, string requestId, CancellationToken ct) =>
        ReadAsync(context, request, "get_wearable_health_metrics", requestId, ct);

    private static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    private static string? Time(DateTime? date) => date?.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    private static bool ParseDay(string? value, out DateTime date) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date)
        && date.Year is >= 1001 and <= 9998;

    private static bool Window(WearableStatusRequest request, DateTime today, out DateTime start, out DateTime end)
    {
        start = end = today;
        if (request is WearableSummaryRequest summary)
        {
            if (summary.Date != null && !ParseDay(summary.Date, out start)) return false;
            switch (summary.Period)
            {
                case "day": end = start; break;
                case "week":
                    start = start.AddDays(-(((int)start.DayOfWeek + 6) % 7));
                    end = start.AddDays(6);
                    break;
                case "month":
                    start = new DateTime(start.Year, start.Month, 1);
                    end = start.AddMonths(1).AddDays(-1);
                    break;
                default: return false;
            }
            if (end > today) end = today;
        }
        else if (request is WearableMetricsRequest metrics)
        {
            if (metrics.Granularity != "day" || metrics.Metrics is not { Length: > 0 and <= 8 } ||
                metrics.Metrics.Any(x => x == null || !Metrics.ContainsKey(x)) ||
                metrics.Metrics.Distinct().Count() != metrics.Metrics.Length) return false;
            if (metrics.StartDate == null && metrics.EndDate == null) start = today.AddDays(-6);
            else if (!ParseDay(metrics.StartDate, out start) || !ParseDay(metrics.EndDate, out end)) return false;
        }
        return start <= end && end <= today && (end - start).Days < 31;
    }

    private async Task<ToolResponseDto<WearableHealthDto>> ReadAsync(TrustedPatientContext context,
        WearableStatusRequest request, string tool, string requestId, CancellationToken ct)
    {
        ToolResponseDto<WearableHealthDto> Response(string status, WearableHealthDto? data,
            string? code = null, string? message = null) =>
            ToolResponseDto<WearableHealthDto>.Create(tool, requestId, status, data,
                code == null ? null : new[] { code }, new ToolMetaDto
                { SourceCompleteness = status == ToolStatuses.Success ? "complete" : status }, message);
        ToolResponseDto<WearableHealthDto> Denied(string code, string message) =>
            Response(ToolStatuses.Unavailable, null, code, message);

        if (context.Access is not { ActorRole: "patient" } access || !access.AllowsOwner(context.PatientId))
            return Denied("PATIENT_SELF_REQUIRED", "仅支持患者本人查看。");
        var today = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        if (request.Provider != "huawei" || !Window(request, today, out var start, out var end))
            return Denied("INVALID_REQUEST", "请核对健康指标和日期范围，单次最多查询 31 天。");

        var sources = await _repository.SourcesAsync(context, ct);
        var bound = sources.Where(x => x.BindingId.HasValue).ToArray();
        static bool Authorized(WearableSource x) => x.AuthStatus == 1 && !string.IsNullOrWhiteSpace(x.GrantedScope);
        var active = bound.Where(Authorized).ToArray();
        var defaults = active.Where(x => x.IsDefault == 1).ToArray();
        var source = defaults.Length == 1 ? defaults[0] : active.Length == 1 ? active[0] : null;
        if (active.Length > 1 && source == null)
            return Denied("AMBIGUOUS_SOURCE", "存在多个可用设备，请先确认默认设备。");

        if (tool == "get_wearable_health_status")
        {
            var last = source == null ? null : await _repository.LastSyncAsync(context, source, ct);
            var state = last?.SyncStatus switch
            {
                0 => "in_progress", 1 => "success", 2 => "failed", 3 => "partial", _ => null
            };
            return Response(ToolStatuses.Success, new WearableHealthDto
            {
                PatientRef = context.PatientRef, Bound = bound.Length > 0,
                Authorized = source != null || bound.Length == 0 && sources.Any(Authorized),
                LastSyncStatus = state, LastSyncStart = Time(last?.SyncStartTime),
                LastSyncEnd = Time(last?.SyncEndTime), LastSyncRecords = last?.RecordsCount
            });
        }
        if (source == null)
            return bound.Length == 0
                ? Denied("NO_BINDING", "当前查询范围内没有绑定的华为健康设备。")
                : Denied("AUTHORIZATION_REQUIRED", "当前设备没有有效的华为健康授权。");

        var enabled = EnabledMetrics(source);
        var requested = (request as WearableMetricsRequest)?.Metrics ?? enabled;
        var keys = requested.Intersect(enabled).ToArray();
        if (keys.Length == 0) return Denied("METRICS_NOT_AUTHORIZED", "所选指标未获授权或尚未启用。");

        var samples = await _repository.SamplesAsync(context, source, keys, start, end.AddDays(1), ct);
        // SourceTime is the device's calendar day. Rows are daily snapshots, not increments.
        var days = new List<WearableDay>();
        DateTime? lastSync = null;
        foreach (var sample in samples.DistinctBy(s => s.SourceTime.Date).OrderBy(s => s.SourceTime))
        {
            var values = new Dictionary<string, decimal>();
            foreach (var key in keys)
                if (Metrics[key].Read(sample) is decimal value) values[key] = value;
            if (values.Count == 0) continue;
            days.Add(new WearableDay(Day(sample.SourceTime), values));
            if (lastSync == null || sample.SyncTime > lastSync) lastSync = sample.SyncTime;
        }
        var dayCount = (end - start).Days + 1;
        var stats = new Dictionary<string, WearableStatistic>();
        foreach (var key in keys)
        {
            var numbers = days.Where(d => d.Values.ContainsKey(key)).Select(d => d.Values[key]).ToArray();
            if (numbers.Length == 0) continue;
            stats[key] = new WearableStatistic(numbers.Length, Math.Round(numbers.Average(), 2),
                numbers.Min(), numbers.Max(), Metrics[key].Additive ? numbers.Sum() : null);
        }
        var data = new WearableHealthDto
        {
            PatientRef = context.PatientRef, Period = (request as WearableSummaryRequest)?.Period,
            StartDate = Day(start), EndDate = Day(end), IncludesToday = end == today,
            RequestedDays = dayCount, DaysWithData = days.Count, LastDataSync = Time(lastSync),
            Units = keys.ToDictionary(k => k, k => Metrics[k].Unit),
            Items = request is WearableMetricsRequest ? days : null,
            Summary = request is WearableSummaryRequest ? stats : null
        };
        if (days.Count == 0)
            return Response(ToolStatuses.Unavailable, data, "NO_DATA", "所选日期暂无可用的指标记录。");
        if (keys.Length != requested.Length)
            return Response(ToolStatuses.Partial, data, "PARTIAL_AUTHORIZATION", "仅返回已授权且已启用的指标。");
        if (stats.Count != keys.Length || stats.Values.Any(stat => stat.Days < dayCount))
            return Response(ToolStatuses.Partial, data, "INCOMPLETE_DATA", "部分日期或指标缺失，统计仅涵盖有记录的日期。");
        return Response(ToolStatuses.Success, data);
    }
}
