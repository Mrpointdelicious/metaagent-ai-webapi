using AI_WebApi.Controllers;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Services.AITools.IReGo;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace AI_WebApi.Tests;

/// <summary>
/// The shared-report link is intentionally a capability URL: anyone holding the full
/// artifact_ref can read the PNG forever, with no identity proof and no access_grant.
/// These tests lock that behaviour so it is not silently broken by a future scope change.
/// </summary>
public sealed class SharedReportLinkTests
{
    [Fact]
    public async Task Shared_link_reads_artifact_without_identity_or_grant()
    {
        var store = Store();
        var reference = store.CreateArtifactRef(
            "patient_scope_v2_" + new string('a', 32),
            "assessment:1",
            "snapshot-a",
            "assessment-single-v1");
        store.Store(reference, new byte[] { 1, 2, 3, 4 });

        var controller = Controller(store);
        var result = await controller.SharedReportContent(reference);

        var file = Assert.IsType<FileContentResult>(result);
        Assert.Equal("image/png", file.ContentType);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, file.FileContents);
    }

    [Fact]
    public async Task Shared_link_uses_long_lived_cache_header()
    {
        var store = Store();
        var reference = store.CreateArtifactRef(
            "patient_scope_v2_" + new string('a', 32),
            "assessment:1",
            "snapshot-a",
            "assessment-single-v1");
        store.Store(reference, new byte[] { 9 });
        var controller = Controller(store);

        await controller.SharedReportContent(reference);

        Assert.Equal("private, max-age=31536000, immutable",
            controller.Response.Headers["Cache-Control"].ToString());
    }

    [Fact]
    public async Task Shared_link_returns_not_found_for_unknown_or_malformed_ref()
    {
        var controller = Controller(Store());
        Assert.IsType<NotFoundResult>(await controller.SharedReportContent("irego_scope_v2_" + new string('0', 64)));
        Assert.IsType<NotFoundResult>(await controller.SharedReportContent("../etc/passwd"));
    }

    internal static PatientReportArtifactsV2Controller Controller(IIReGoReportArtifactStore store) =>
        new(new StubResolver(), store,
            Options.Create(new PatientAccessOptions { IdentitySigningKey = new string('k', 40) }))
        { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };

    private static EphemeralIReGoReportArtifactStore Store() =>
        new(Options.Create(new IReGoToolOptions
        {
            ReportImage = new() { SigningKey = new string('r', 40) }
        }));

    private sealed class StubResolver : IPatientAccessContextResolver
    {
        public Task<PatientAccessResolution> ResolveAsync(
            DifySystemContextDto? input, string? dataScope, string requestId, CancellationToken ct) =>
            Task.FromResult(new PatientAccessResolution(null, "STUB", 401));
    }
}
