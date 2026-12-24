using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using Microsoft.Extensions.Options;
using Microsoft.Playwright;

namespace AI_WebApi.Services.AITools.IReGo;

public sealed class PlaywrightIReGoReportImageRenderer :
    IPatientReportTextRenderer,
    IAsyncDisposable
{
    private readonly IReGoReportImageOptions _options;
    private readonly SemaphoreSlim _renderSlots;
    private readonly SemaphoreSlim _browserLock = new(1, 1);
    private IPlaywright? _playwright;
    private IBrowser? _browser;

    public PlaywrightIReGoReportImageRenderer(IOptions<IReGoToolOptions> options)
    {
        _options = options.Value.ReportImage;
        _renderSlots = new SemaphoreSlim(
            Math.Clamp(_options.MaxConcurrentRenders, 1, 4));
    }

    public async Task<byte[]> RenderPngAsync(
        string html,
        CancellationToken cancellationToken = default) =>
        (await RenderAsync(html, null, true, cancellationToken)).Png!;

    public Task<(byte[]? Png, string? Text)> RenderPatientReportAsync(
        string html, PatientReportLayout layout, bool renderImage, CancellationToken cancellationToken) =>
        RenderAsync(html, layout, renderImage, cancellationToken);

    private async Task<(byte[]? Png, string? Text)> RenderAsync(
        string html, PatientReportLayout? layout, bool renderImage, CancellationToken cancellationToken)
    {
        await _renderSlots.WaitAsync(cancellationToken);
        try
        {
            var browser = await BrowserAsync();
            await using var context = await browser.NewContextAsync(
                new BrowserNewContextOptions
                {
                    ViewportSize = new ViewportSize
                    {
                        Width = 1200,
                        Height = 900
                    },
                    DeviceScaleFactor = 1
                });
            var page = await context.NewPageAsync();
            var timeout = Math.Clamp(_options.RenderTimeoutSeconds, 5, 60) * 1000;
            page.SetDefaultTimeout(timeout);
            await page.SetContentAsync(
                html,
                new PageSetContentOptions
                {
                    WaitUntil = WaitUntilState.NetworkIdle,
                    Timeout = timeout
                });
            var png = renderImage ? await page.ScreenshotAsync(new PageScreenshotOptions
            {
                FullPage = true,
                Type = ScreenshotType.Png,
                Animations = ScreenshotAnimations.Disabled,
                Timeout = timeout
            }) : null;
            if (layout == null) return (png, null);

            try
            {
                return (png, await VisibleSummaryAsync(page, layout.Value));
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return (png, null);
            }
        }
        finally
        {
            _renderSlots.Release();
        }
    }

    // Read the rendered, patient-facing summary only. Never export the full document,
    // private patient bar, detailed item answers, tenant tables, SVG data or snapshot footer.
    private static async Task<string?> VisibleSummaryAsync(IPage page, PatientReportLayout layout)
    {
        var selector = layout switch
        {
            PatientReportLayout.IReGoSingle =>
                ".hero-meta, .counts, .completion-row, .smart-evaluation, .disclaimer",
            PatientReportLayout.IReGoTrend =>
                ".hero .facts, .overview-summary, .overview-eval-item, .evaluation-boundary, .notice",
            PatientReportLayout.IReTourSingle =>
                ".train-title, .metrics .metric, .insight-row",
            PatientReportLayout.IReTourTrend =>
                ".hero .facts, .overview-summary, .evaluation-boundary, main > section > p, " +
                "main > section > ul > li, .notice",
            PatientReportLayout.IReCog =>
                "main > p:first-of-type, main > table > tbody > tr, main > .note li",
            PatientReportLayout.Assessment =>
                ".train-title, .metrics .metric, .insight-row",
            _ => throw new ArgumentOutOfRangeException(nameof(layout))
        };
        var blocks = await page.Locator($":is({selector}):visible").AllInnerTextsAsync();
        var lines = new List<string>();
        foreach (var block in blocks)
        {
            var line = string.Join(" ", block.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            if (line.Length == 0 || line.Contains("://") ||
                line.Contains("www.", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("access_grant=", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("irego_scope_v2_", StringComparison.OrdinalIgnoreCase))
                continue;
            lines.Add(line);
        }
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    private async Task<IBrowser> BrowserAsync()
    {
        if (_browser is { IsConnected: true })
        {
            return _browser;
        }

        await _browserLock.WaitAsync();
        try
        {
            if (_browser is { IsConnected: true })
            {
                return _browser;
            }

            _playwright ??= await Playwright.CreateAsync();
            _browser = await _playwright.Chromium.LaunchAsync(
                new BrowserTypeLaunchOptions
                {
                    Headless = true,
                    ExecutablePath = ResolveExecutablePath(),
                    Args = new[]
                    {
                        "--no-sandbox",
                        "--disable-dev-shm-usage",
                        "--disable-gpu",
                        "--disable-extensions"
                    }
                });
            return _browser;
        }
        finally
        {
            _browserLock.Release();
        }
    }

    private string? ResolveExecutablePath()
    {
        var configured = _options.BrowserExecutablePath?.Trim();
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        var candidates = new[]
        {
            "/usr/bin/chromium",
            "/usr/bin/chromium-browser",
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe"
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public async ValueTask DisposeAsync()
    {
        if (_browser != null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();
        _browserLock.Dispose();
        _renderSlots.Dispose();
    }
}
