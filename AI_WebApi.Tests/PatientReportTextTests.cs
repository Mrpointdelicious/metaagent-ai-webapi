using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.AITools;
using AI_WebApi.Services.AITools.IReGo;
using Microsoft.Extensions.Options;

namespace AI_WebApi.Tests;

public sealed class PatientReportTextTests
{
    [BrowserFact]
    public async Task Only_visible_summary_nodes_are_returned_for_each_patient_report()
    {
        await using var renderer = new PlaywrightIReGoReportImageRenderer(Options.Create(new IReGoToolOptions()));
        const string html = """
            <main>
            <section><table><tr><td>不应返回机构明细</td></tr></table></section>
            <p>测评汇总</p><table><tr><td>总分未核验</td></tr></table>
            <section class="note"><ul><li>解读限制</li></ul></section>
            <p><small>不应返回快照</small></p>
            <div class="patient-bar">不应返回患者姓名</div>
            <div class="smart-evaluation">训练总览</div>
            <div class="overview-summary">趋势概览</div>
            <div class="evaluation-boundary">解读限制</div>
            <div class="metrics"><div class="metric">本次得分 10 分</div></div>
            <div class="insight-row">解读限制</div>
            <div class="insight-row" hidden>不应返回隐藏项</div>
            <div class="insight-row">https://example.test/不应返回链接</div>
            <div class="disclaimer">解读限制</div>
            </main>
            """;
        foreach (var layout in Enum.GetValues<PatientReportLayout>())
        {
            var (png, text) = await renderer.RenderPatientReportAsync(
                html, layout, layout == PatientReportLayout.Assessment, default);
            Assert.Equal(layout == PatientReportLayout.Assessment, png is { Length: > 0 });
            Assert.Contains("解读限制", text);
            Assert.DoesNotContain("不应返回", text);
            Assert.Contains(layout switch
            {
                PatientReportLayout.IReGoSingle => "训练总览",
                PatientReportLayout.IReGoTrend or PatientReportLayout.IReTourTrend => "趋势概览",
                PatientReportLayout.IReCog => "总分未核验",
                _ => "本次得分 10 分"
            }, text);
        }
    }

    private sealed class BrowserFactAttribute : FactAttribute
    {
        public BrowserFactAttribute()
        {
            if (!File.Exists("/usr/bin/chromium") && !File.Exists("/usr/bin/chromium-browser") &&
                !File.Exists(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe") &&
                !File.Exists(@"C:\Program Files\Microsoft\Edge\Application\msedge.exe"))
                Skip = "需要本机 Chromium 或 Edge 进行可见文字验证";
        }
    }
}
