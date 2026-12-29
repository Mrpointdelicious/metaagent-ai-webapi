using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;

namespace AI_WebApi.Services.AITools;

internal static class PatientReportRendering
{
    public static PatientReportMetadata Metadata(
        TrustedPatientContext context, IReadOnlyList<PatientTenantSegmentDto> segments,
        string reportType, string templateVersion)
    {
        var access = context.Access;
        return new(context.PatientId, access?.CurrentBusinessId, access?.ReportTenantIds(segments),
            access?.DataScope, access?.ScopeFingerprint, reportType, templateVersion);
    }

    // Only the PNG is cached. A text request uses the same template and verified snapshot
    // even when the image already exists. Never re-query the source or overwrite a cache hit.
    public static async Task<string?> EnsureAsync(
        IIReGoReportImageRenderer renderer,
        IIReGoReportArtifactStore store,
        string reference,
        Func<string> buildHtml,
        PatientReportMetadata metadata,
        PatientReportLayout layout,
        bool includeText,
        CancellationToken cancellationToken)
    {
        var cached = await store.TryReuseAsync(reference, metadata, cancellationToken);
        if (!includeText || renderer is not IPatientReportTextRenderer textRenderer)
        {
            if (!cached)
                await store.StoreAsync(reference, await renderer.RenderPngAsync(buildHtml(), cancellationToken),
                    metadata, cancellationToken);
            return null;
        }

        try
        {
            var (png, text) = await textRenderer.RenderPatientReportAsync(
                buildHtml(), layout, !cached, cancellationToken);
            if (!cached)
                await store.StoreAsync(reference, png ?? throw new InvalidOperationException("Missing report image"),
                    metadata, cancellationToken);
            return string.IsNullOrWhiteSpace(text) || text.Length > 6000 ? null : text;
        }
        catch (Exception) when (cached && !cancellationToken.IsCancellationRequested)
        {
            // Failure of the optional text projection does not invalidate the existing PNG.
            return null;
        }
    }
}
