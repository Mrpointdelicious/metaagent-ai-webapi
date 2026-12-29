using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Repository.UnitOfWorks;
using SqlSugar;

namespace AI_WebApi.Repository.AITools;

public sealed class WearableSource
{
    public long AccountId { get; set; }
    public int BusinessId { get; set; }
    public int AuthStatus { get; set; }
    public long? BindingId { get; set; }
    public int IsDefault { get; set; }
    public string? AuthorizedDataTypes { get; set; }
    public string? GrantedScope { get; set; }
}

public sealed class WearableSync
{
    public DateTime SyncStartTime { get; set; }
    public DateTime? SyncEndTime { get; set; }
    public int SyncStatus { get; set; }
    public int? RecordsCount { get; set; }
}

public sealed class WearableSample
{
    public DateTime SourceTime { get; set; }
    public DateTime? SyncTime { get; set; }
    public int? Steps { get; set; }
    public int? DistanceMeters { get; set; }
    public int? Calories { get; set; }
    public int? ActivityDurationMin { get; set; }
    public int? HeartRate { get; set; }
    public int? SleepDurationMin { get; set; }
    public decimal? BloodOxygen { get; set; }
    public int? StressScore { get; set; }
}

public interface IWearableHealthRepository
{
    Task<IReadOnlyList<WearableSource>> SourcesAsync(TrustedPatientContext context, CancellationToken ct);
    Task<WearableSync?> LastSyncAsync(TrustedPatientContext context, WearableSource source, CancellationToken ct);
    Task<IReadOnlyList<WearableSample>> SamplesAsync(TrustedPatientContext context, WearableSource source,
        IReadOnlyList<string> metrics, DateTime start, DateTime endExclusive, CancellationToken ct);
}

public sealed class WearableHealthRepository : IWearableHealthRepository
{
    private readonly SqlSugarScopeProvider _db;
    public WearableHealthRepository(IUnitOfWorkManage unit) =>
        _db = unit.GetDbClient().GetConnectionScope("project_main");

    private const string Scope = @" a.UserId=@patient AND a.ProviderCode='huawei'
        AND (@tenant IS NULL OR a.BusinessId=@tenant)";

    // A bound device must belong to this account, patient and tenant, even for all_tenants.
    private const string Binding = @" dbuserhealthdevice d ON d.ProviderAccountId=a.Id
        AND d.UserId=a.UserId AND d.BusinessId=a.BusinessId
        AND d.IsDeleted=0 AND d.Status=1 AND d.UnbindTime IS NULL
        AND EXISTS (SELECT 1 FROM dbhealthdevice x WHERE x.Id=d.DeviceId
                    AND x.DeviceBrand='huawei' AND x.Status=1 AND x.IsDeleted=0)";

    private static List<SugarParameter> Parameters(TrustedPatientContext context, WearableSource? source = null)
    {
        var access = context.RequireAccess();
        if (access.ActorRole != "patient" || source != null && !access.AllowsTenant(source.BusinessId))
            throw new UnauthorizedAccessException();
        var parameters = new List<SugarParameter>
        {
            new("@patient", access.AnchorUserId),
            new("@tenant", access.DataScope == "current_tenant" ? access.CurrentBusinessId : null)
        };
        if (source != null)
        {
            parameters.Add(new("@account", source.AccountId));
            parameters.Add(new("@business", source.BusinessId));
            parameters.Add(new("@binding", source.BindingId));
        }
        return parameters;
    }

    public async Task<IReadOnlyList<WearableSource>> SourcesAsync(TrustedPatientContext context, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await _db.Ado.SqlQueryAsync<WearableSource>(
            @"SELECT a.Id AccountId,a.BusinessId,a.AuthStatus,a.GrantedScope,d.Id BindingId,
                COALESCE(d.IsDefault,0) IsDefault,d.AuthorizedDataTypes
              FROM dbhealthprovideraccount a LEFT JOIN " + Binding + " WHERE " + Scope,
            Parameters(context).ToArray());
    }

    private const string Selected = @" AND a.Id=@account AND a.BusinessId=@business
        AND d.Id=@binding AND a.AuthStatus=1";

    public async Task<WearableSync?> LastSyncAsync(TrustedPatientContext context, WearableSource source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rows = await _db.Ado.SqlQueryAsync<WearableSync>(
            @"SELECT l.SyncStartTime,l.SyncEndTime,l.SyncStatus,l.RecordsCount
              FROM dbhealthprovideraccount a JOIN " + Binding + @"
              JOIN dbdatasynclog l ON l.UserId=a.UserId AND l.BusinessId=a.BusinessId
                AND l.ProviderAccountId=a.Id AND l.DataSource='huawei'
              WHERE " + Scope + Selected + " ORDER BY l.SyncStartTime DESC,l.Id DESC LIMIT 1",
            Parameters(context, source).ToArray());
        return rows.FirstOrDefault();
    }

    public async Task<IReadOnlyList<WearableSample>> SamplesAsync(TrustedPatientContext context, WearableSource source,
        IReadOnlyList<string> metrics, DateTime start, DateTime endExclusive, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Only select requested and granted fields. No caller-supplied identifiers enter SQL.
        var columns = string.Join(",", metrics.Select(key => key switch
        {
            "steps" => "r.Steps",
            "distance" => "r.DistanceMeters",
            "calories" => "r.Calories",
            "activity" => "r.ActivityDurationMin",
            "heart_rate" => "r.HeartRate",
            "sleep" => "r.SleepDurationMin",
            "blood_oxygen" => "r.BloodOxygen",
            "stress" => "r.StressScore",
            _ => throw new ArgumentOutOfRangeException(nameof(metrics))
        }));
        var parameters = Parameters(context, source);
        parameters.Add(new("@fromDay", start));
        parameters.Add(new("@untilDay", endExclusive));
        parameters.Add(new("@grants", source.GrantedScope));
        parameters.Add(new("@enabled", source.AuthorizedDataTypes));
        // Recheck permissions on the read. Do not count daily snapshots twice or use stale aggregate caches.
        return await _db.Ado.SqlQueryAsync<WearableSample>(
            @"SELECT r.SourceTime,r.SyncTime," + columns + @"
              FROM dbhealthprovideraccount a JOIN " + Binding + @"
              JOIN dbuserhealthdata r ON r.UserId=a.UserId AND r.BusinessId=a.BusinessId
                AND r.ProviderAccountId=a.Id AND r.IsDeleted=0
              WHERE " + Scope + Selected + @"
                AND a.GrantedScope=@grants AND CAST(d.AuthorizedDataTypes AS CHAR)=@enabled
                AND r.SourceTime>=@fromDay AND r.SourceTime<@untilDay
              ORDER BY r.SourceTime DESC,r.DataVersion DESC,r.Id DESC", parameters.ToArray());
    }
}
