using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Repository.AITools;
using AI_WebApi.Services.AITools;
using Newtonsoft.Json;

namespace AI_WebApi.Tests;

public sealed class WearableHealthTests
{
    private static TrustedPatientContext Context(string role = "patient", int owner = 7) => new()
    {
        PatientId = 7,
        Access = new PatientAccessContext(PatientAccessContextTests.Key)
        {
            AnchorUserId = owner, ActorRole = role, DataScope = "current_tenant",
            CurrentBusinessId = 1, ScopeFingerprint = "scope"
        }
    };

    // The same patient has a second tenant and a superseded provider account in this tenant.
    private static WearableHealthService Prepare(PatientAccessTestDatabase db)
    {
        const string schemaAndData = """
            CREATE TABLE dbhealthprovideraccount (Id INTEGER PRIMARY KEY, UserId INTEGER, BusinessId INTEGER,
                ProviderCode TEXT, AuthStatus INTEGER, GrantedScope TEXT, AccessToken TEXT, RefreshToken TEXT);
            CREATE TABLE dbhealthdevice (Id INTEGER PRIMARY KEY, DeviceBrand TEXT, IsDeleted INTEGER, Status INTEGER);
            CREATE TABLE dbuserhealthdevice (Id INTEGER PRIMARY KEY, UserId INTEGER, BusinessId INTEGER,
                ProviderAccountId INTEGER, DeviceId INTEGER, IsDefault INTEGER, Status INTEGER, UnbindTime TEXT,
                IsDeleted INTEGER, AuthorizedDataTypes TEXT, DeviceSn TEXT);
            CREATE TABLE dbdatasynclog (Id INTEGER PRIMARY KEY, UserId INTEGER, BusinessId INTEGER, ProviderAccountId INTEGER,
                DataSource TEXT, SyncStatus INTEGER, SyncStartTime TEXT, SyncEndTime TEXT, RecordsCount INTEGER, ErrorMessage TEXT);
            CREATE TABLE dbuserhealthdata (Id INTEGER PRIMARY KEY, UserId INTEGER, BusinessId INTEGER, ProviderAccountId INTEGER,
                IsDeleted INTEGER, SourceTime TEXT, SyncTime TEXT, DataVersion INTEGER, Steps INTEGER, DistanceMeters INTEGER,
                Calories INTEGER, ActivityDurationMin INTEGER, HeartRate INTEGER, SleepDurationMin INTEGER, BloodOxygen INTEGER,
                StressScore INTEGER);
            INSERT INTO dbhealthprovideraccount VALUES
                (10,7,1,'huawei',1,NULL,'PRIVATE-access','PRIVATE-refresh'),
                (11,7,1,'huawei',3,NULL,NULL,NULL),
                (12,7,2,'huawei',1,NULL,NULL,NULL),
                (13,9,1,'huawei',1,NULL,NULL,NULL);
            UPDATE dbhealthprovideraccount SET GrantedScope='https://www.huawei.com/healthkit/step.read https://www.huawei.com/healthkit/sleep.read https://www.huawei.com/healthkit/heartrate.read';
            INSERT INTO dbhealthdevice VALUES (1,'huawei',0,1);
            INSERT INTO dbuserhealthdevice
                SELECT Id,UserId,BusinessId,Id,1,1,1,NULL,0,'["STEP","SLEEP"]','PRIVATE-sn' FROM dbhealthprovideraccount;
            INSERT INTO dbdatasynclog VALUES
                (1,7,1,10,'huawei',1,'2020-12-26 02:00:00','2020-12-26 02:00:01',2,'PRIVATE-error'),
                (2,7,1,11,'huawei',1,'2020-12-27 02:00:00','2020-12-27 02:00:01',99,NULL);
            INSERT INTO dbuserhealthdata (UserId,BusinessId,ProviderAccountId,IsDeleted,SourceTime,SyncTime,DataVersion,Steps,HeartRate,SleepDurationMin) VALUES
                (7,1,10,0,'2020-12-20 12:00:00','2020-12-20 18:00:00',1,900,70,400),
                (7,1,10,0,'2020-12-21 12:00:00','2020-12-21 18:00:00',1,0,70,NULL),
                (7,1,10,1,'2020-12-22 12:00:00','2020-12-22 18:00:00',1,900,70,400),
                (7,1,11,0,'2020-12-23 12:00:00','2020-12-23 18:00:00',1,900,70,400),
                (7,2,12,0,'2020-12-24 12:00:00','2020-12-24 18:00:00',1,900,70,400),
                (9,1,13,0,'2020-12-25 12:00:00','2020-12-25 18:00:00',1,900,70,400),
                (7,1,10,0,'2020-12-27 12:00:00','2020-12-27 18:00:00',1,320,70,360),
                (7,1,10,0,'2020-12-28 12:00:00','2020-12-28 18:00:00',1,900,70,400);
            """;
        foreach (var sql in schemaAndData.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            db.Db.Ado.ExecuteCommand(sql);
        return new WearableHealthService(new WearableHealthRepository(db));
    }

    [Fact]
    public async Task Weekly_summary_and_daily_rows_share_the_same_scope_and_do_not_fill_gaps()
    {
        using var db = new PatientAccessTestDatabase();
        var service = Prepare(db);
        var ctx = Context();
        var weekly = await service.SummaryAsync(ctx, new() { Period = "week", Date = "2020-12-24" }, "r", default);
        Assert.Equal(ToolStatuses.Partial, weekly.Status);
        Assert.Contains("INCOMPLETE_DATA", weekly.ReasonCodes);
        var data = Assert.IsType<WearableHealthDto>(weekly.Data);
        Assert.Equal(ctx.PatientRef, data.PatientRef);
        Assert.Equal("2020-12-21", data.StartDate);
        Assert.Equal("2020-12-27", data.EndDate);
        Assert.Equal(7, data.RequestedDays);
        Assert.Equal(2, data.DaysWithData);
        Assert.Equal(320m, data.Summary!["steps"].Total);
        Assert.Equal(160m, data.Summary["steps"].Average);
        Assert.Equal(1, data.Summary["sleep"].Days);
        Assert.False(data.Summary.ContainsKey("heart_rate"));

        var daily = await service.MetricsAsync(ctx, new()
        {
            StartDate = data.StartDate, EndDate = data.EndDate, Metrics = new[] { "steps", "sleep", "heart_rate" }
        }, "r", default);
        Assert.Equal(ToolStatuses.Partial, daily.Status);
        Assert.Contains("PARTIAL_AUTHORIZATION", daily.ReasonCodes);
        var rows = daily.Data!.Items!;
        Assert.Equal(2, rows.Count);
        var first = rows.Single(x => x.Date == data.StartDate);
        Assert.Equal(0m, first.Values["steps"]);
        Assert.False(first.Values.ContainsKey("sleep"));
        Assert.Equal(320m, rows.Single(x => x.Date == data.EndDate).Values["steps"]);
        Assert.All(rows, row => Assert.False(row.Values.ContainsKey("heart_rate")));
    }

    [Fact]
    public async Task Status_exposes_only_safe_fields_and_uses_the_authorized_accounts_sync()
    {
        using var db = new PatientAccessTestDatabase();
        var service = Prepare(db);
        var response = await service.StatusAsync(Context(), new(), "r", default);
        Assert.True(response.Data!.Bound);
        Assert.True(response.Data.Authorized);
        Assert.Equal(2, response.Data.LastSyncRecords);
        Assert.DoesNotContain("PRIVATE", JsonConvert.SerializeObject(response));
    }

    [Theory]
    [InlineData("doctor", 7)]
    [InlineData("student", 7)]
    [InlineData("patient", 9)]
    public async Task Only_the_matching_patient_can_use_all_three_tools(string role, int owner)
    {
        using var db = new PatientAccessTestDatabase();
        var service = Prepare(db);
        var ctx = Context(role, owner);
        var responses = new[]
        {
            await service.StatusAsync(ctx, new(), "r", default),
            await service.SummaryAsync(ctx, new() { Date = "2020-12-21" }, "r", default),
            await service.MetricsAsync(ctx, new()
            {
                Metrics = new[] { "steps" }, StartDate = "2020-12-21", EndDate = "2020-12-27"
            }, "r", default)
        };
        Assert.All(responses, response =>
        {
            Assert.Equal(ToolStatuses.Unavailable, response.Status);
            Assert.Contains("PATIENT_SELF_REQUIRED", response.ReasonCodes);
            Assert.Null(response.Data);
        });
    }

    [Theory]
    [InlineData("UPDATE dbhealthprovideraccount SET AuthStatus=3 WHERE Id=10", "AUTHORIZATION_REQUIRED")]
    [InlineData("UPDATE dbhealthprovideraccount SET GrantedScope=NULL WHERE Id=10", "AUTHORIZATION_REQUIRED")]
    [InlineData("UPDATE dbuserhealthdevice SET UnbindTime='2020-12-27 10:00:00'", "NO_BINDING")]
    [InlineData("UPDATE dbhealthprovideraccount SET GrantedScope='https://www.huawei.com/healthkit/sleep.read'", "METRICS_NOT_AUTHORIZED")]
    public async Task Revoked_access_excludes_previously_synced_steps(string change, string reason)
    {
        using var db = new PatientAccessTestDatabase();
        var service = Prepare(db);
        db.Db.Ado.ExecuteCommand(change);
        var result = await service.MetricsAsync(Context(), new()
            { StartDate = "2020-12-21", EndDate = "2020-12-27", Metrics = new[] { "steps" } }, "r", default);
        Assert.Equal(ToolStatuses.Unavailable, result.Status);
        Assert.Contains(reason, result.ReasonCodes);
        Assert.Null(result.Data);
    }

    [Theory]
    [InlineData("2020-12-31", "2020-12-01")]
    [InlineData("2020-11-30", "2020-12-31")]
    [InlineData("2020-11-31", "2020-12-01")]
    [InlineData("2020-12-01", null)]
    public async Task Invalid_or_oversized_date_windows_do_not_return_metrics(string from, string? to)
    {
        using var db = new PatientAccessTestDatabase();
        var result = await Prepare(db).MetricsAsync(Context(), new()
            { StartDate = from, EndDate = to, Metrics = new[] { "steps" } }, "r", default);
        Assert.Equal(ToolStatuses.Unavailable, result.Status);
        Assert.Contains("INVALID_REQUEST", result.ReasonCodes);
    }
}
