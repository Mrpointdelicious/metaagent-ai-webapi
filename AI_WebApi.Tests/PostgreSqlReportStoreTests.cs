using System.Security.Cryptography;
using AI_WebApi.Extensions.ServiceExtensions;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Services.AITools.IReGo;
using Autofac;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Npgsql;

namespace AI_WebApi.Tests;

// Opt in with an isolated database initialized from tools/sql/patient_report_artifact.sql.
public sealed class ReportPostgresFactAttribute : FactAttribute
{
    internal static string? Connection => Environment.GetEnvironmentVariable("AI_WEBAPI_TEST_REPORT_POSTGRES");

    public ReportPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Connection)) Skip = "Requires AI_WEBAPI_TEST_REPORT_POSTGRES";
    }
}

public sealed class PostgreSqlReportStoreTests
{
    private static readonly PatientReportMetadata Scope =
        new(7, 12, new[] { 12, 13 }, "all_tenants", "scope-7", "assessment_single", "v1");
    private static readonly byte[] Png = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=");

    private static IOptions<IReGoToolOptions> Settings(string directory) => Options.Create(
        new IReGoToolOptions { ReportImage = new()
        {
            Mode = "PostgreSQL", SigningKey = Guid.NewGuid().ToString("N"), StoragePath = directory
        } });

    [Theory]
    [InlineData("PostgreSQL", typeof(PostgreSqlReportArtifactStore))]
    [InlineData("DurableFileSystem", typeof(FileSystemIReGoReportArtifactStore))]
    public void Container_selects_the_configured_singleton(string mode, Type expected)
    {
        var builder = new ContainerBuilder();
        var settings = Settings("unused");
        settings.Value.ReportImage.Mode = mode;
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["ConnectionStrings:PatientReports"] = "Host=localhost;Database=unused" }).Build();
        builder.RegisterInstance(config).As<IConfiguration>();
        builder.RegisterInstance(settings).As<IOptions<IReGoToolOptions>>();
        builder.RegisterModule(new AutofacModuleRegister());
        using var container = builder.Build();
        var store = container.Resolve<IIReGoReportArtifactStore>();
        Assert.IsType(expected, store);
        Assert.Single(container.Resolve<IEnumerable<IIReGoReportArtifactStore>>());
        Assert.Same(store, container.Resolve<IIReGoReportArtifactStore>());
    }

    [Fact]
    public void PostgreSQL_requires_configuration_and_never_infers_record_institutions()
    {
        Assert.Throws<InvalidOperationException>(() => new PostgreSqlReportArtifactStore(Settings("unused"), ""));
        var access = new PatientAccessContext("reference-key") { CurrentBusinessId = 42 };
        var tenant = access.Tenant(13, "verified_record");
        Assert.Equal(new[] { 13 }, access.ReportTenantIds(new PatientTenantSegmentDto[]
            { new() { RecordTenant = tenant }, new() { RecordTenant = tenant } }));
        Assert.Null(access.ReportTenantIds(new PatientTenantSegmentDto[]
            { new() { RecordTenant = tenant }, new() }));
    }

    [ReportPostgresFact]
    public async Task Concurrent_generation_is_immutable_and_reopens_anonymously_after_restart()
    {
        var options = Settings(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var store = new PostgreSqlReportArtifactStore(options, ReportPostgresFactAttribute.Connection);
        var fs = new FileSystemIReGoReportArtifactStore(options);
        var reference = fs.CreateArtifactRef("patient_scope_v2_a", "assessment", "source", "v1");
        Assert.Equal(reference, store.CreateArtifactRef("patient_scope_v2_a", "assessment", "source", "v1"));
        Assert.False(await store.TryReuseAsync(reference, Scope, default));
        await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => store.StoreAsync(reference, Png, Scope, default)));
        await store.StoreAsync(reference, new byte[] { 1, 2, 3 }, Scope, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.StoreAsync(reference, Png, Scope with { PatientId = 8 }, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.TryReuseAsync(reference, Scope with { ScopeFingerprint = "other" }, default));
        Assert.False(Directory.Exists(options.Value.ReportImage.StoragePath));
        var reopened = new PostgreSqlReportArtifactStore(options, ReportPostgresFactAttribute.Connection);
        var controller = SharedReportLinkTests.Controller(reopened);
        var file = Assert.IsType<FileContentResult>(await controller.SharedReportContent(reference));
        Assert.Equal(Png, file.FileContents);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal("private, max-age=31536000, immutable", controller.Response.Headers["Cache-Control"].ToString());
        Assert.Equal(Png, reopened.Resolve(fs.IssueAccessToken(reference, DateTimeOffset.UtcNow.AddMinutes(1))).Bytes);

        await using var db = new NpgsqlConnection(ReportPostgresFactAttribute.Connection);
        await db.OpenAsync();
        await using var cmd = new NpgsqlCommand(@"SELECT patient_id, business_id, tenant_ids, sha256, size_bytes,
            report_type, template_version, generated_at IS NOT NULL FROM report.patient_report_artifact
            WHERE artifact_ref = @ref", db);
        cmd.Parameters.AddWithValue("ref", reference);
        await using var row = await cmd.ExecuteReaderAsync();
        Assert.True(await row.ReadAsync());
        Assert.Equal(7, row.GetInt32(0));
        Assert.Equal(12, row.GetInt32(1));
        Assert.Equal(Scope.TenantIds, row.GetFieldValue<int[]>(2));
        Assert.Equal(SHA256.HashData(Png), row.GetFieldValue<byte[]>(3));
        Assert.Equal(Png.Length, row.GetInt32(4));
        Assert.Equal(Scope.ReportType, row.GetString(5));
        Assert.Equal(Scope.TemplateVersion, row.GetString(6));
        Assert.True(row.GetBoolean(7));
        Assert.False(await row.ReadAsync());
    }

    [ReportPostgresFact]
    public async Task Legacy_volume_is_read_only_on_miss_and_never_hides_a_database_failure()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var options = Settings(dir.FullName);
            var reference = "irego_img_v1_" + Guid.NewGuid().ToString("N");
            var fs = new FileSystemIReGoReportArtifactStore(options);
            fs.Store(reference, Png);
            var store = new PostgreSqlReportArtifactStore(options, ReportPostgresFactAttribute.Connection);
            Assert.Equal(Png, await store.ReadAsync(reference, default));
            Assert.Null(await store.ReadAsync("../invalid", default));
            await using var db = new NpgsqlConnection(ReportPostgresFactAttribute.Connection);
            await db.OpenAsync();
            await using var check = new NpgsqlCommand(@"SELECT patient_id IS NULL AND generated_at IS NULL
                FROM report.patient_report_artifact WHERE artifact_ref = @ref", db);
            check.Parameters.AddWithValue("ref", reference);
            Assert.Null(await check.ExecuteScalarAsync());
            Assert.True(await store.TryReuseAsync(reference, Scope, default));
            Assert.Equal(true, await check.ExecuteScalarAsync());
            var noVolume = Settings(Path.Combine(dir.FullName, "unmounted"));
            var reopened = new PostgreSqlReportArtifactStore(noVolume, ReportPostgresFactAttribute.Connection);
            Assert.Equal(Png, await reopened.ReadAsync(reference, default));
            var missing = new NpgsqlConnectionStringBuilder(ReportPostgresFactAttribute.Connection)
                { Database = "missing_" + Guid.NewGuid().ToString("N") };
            var offline = new PostgreSqlReportArtifactStore(options, missing.ConnectionString);
            var api = SharedReportLinkTests.Controller(offline);
            Assert.Equal(503, Assert.IsType<StatusCodeResult>(await api.SharedReportContent(reference)).StatusCode);
            Assert.Equal("no-store", api.Response.Headers["Cache-Control"].ToString());
            var newRef = "irego_img_v1_" + Guid.NewGuid().ToString("N");
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => offline.StoreAsync(newRef, Png, Scope, default));
            Assert.False(fs.TryGet(newRef, out _));
        }
        finally { dir.Delete(true); }
    }
}
