using AI_WebApi.IServices.AITools;

namespace AI_WebApi.Services.AITools;

internal static class PatientReportRendering
{
    // Only the PNG is cached. A text request uses the same template and verified snapshot
    // even when the image already exists. Never re-query the source or overwrite a cache hit.
    public static async Task<string?> EnsureAsync(
        IIReGoReportImageRenderer renderer,
        IIReGoReportArtifactStore store,
        string reference,
        Func<string> buildHtml,
        PatientReportLayout layout,
        bool includeText,
        CancellationToken cancellationToken)
    {
        var cached = store.TryGet(reference, out _);
        if (!includeText || renderer is not IPatientReportTextRenderer textRenderer)
        {
            if (!cached)
                store.Store(reference, await renderer.RenderPngAsync(buildHtml(), cancellationToken));
            return null;
        }

        try
        {
            var (png, text) = await textRenderer.RenderPatientReportAsync(
                buildHtml(), layout, !cached, cancellationToken);
            if (!cached) store.Store(reference, png ?? throw new InvalidOperationException("Missing report image"));
            return string.IsNullOrWhiteSpace(text) || text.Length > 6000 ? null : text;
        }
        catch (Exception) when (cached && !cancellationToken.IsCancellationRequested)
        {
            // Failure of the optional text projection does not invalidate the existing PNG.
            return null;
        }
    }
}
