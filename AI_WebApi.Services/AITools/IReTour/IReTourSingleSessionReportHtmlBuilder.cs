using System.Globalization;
using System.Net;
using System.Text;
using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.DTOs.AITools;
using Newtonsoft.Json.Linq;

namespace AI_WebApi.Services.AITools.IReTour;

/// <summary>
/// IReTour single-session presentation in the green "training response pathway"
/// visual system. All SVGs are rendered server-side so the PNG snapshot does not
/// depend on browser JavaScript.
/// </summary>
public sealed class IReTourSingleSessionReportHtmlBuilder :
    IIReTourSingleSessionReportHtmlBuilder
{
    public string Build(IReTourSessionAnalysisDto analysis)
    {
        var metrics = analysis.Result.Metrics
            .Where(x => x.ValueStatus == "valid" && x.NormalizedValue.HasValue)
            .ToArray();

        var html = new StringBuilder();
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">")
            .Append("<title>iReTOUR 训练响应步道报告</title><style>")
            .Append(Styles)
            .Append("</style></head><body><div class=\"report\">");

        BuildHeader(html, analysis);
        BuildPatientBar(html, analysis, metrics.Length);
        BuildTrainingSection(html, analysis, metrics);

        html.Append("</div></body></html>");
        return AI_WebApi.Services.AITools.PatientContext.RecordTenantPresentation.AddToHtml(
            html.ToString(), analysis);
    }

    private static void BuildHeader(StringBuilder html, IReTourSessionAnalysisDto analysis)
    {
        html.Append("<header class=\"report-header\"><h1>iReTOUR「旅图」康复步道 · 训练响应步道</h1>")
            .Append("<p>单次训练报告 · 绿色步道可视化 · 所有图形均由服务端按本次记录生成</p>")
            .Append("</header>");
    }

    private static void BuildPatientBar(
        StringBuilder html, IReTourSessionAnalysisDto analysis, int metricCount)
    {
        html.Append("<div class=\"patient-bar\">")
            .Append("<div>训练项目<b>").Append(E(analysis.Activity.DisplayName)).Append("</b></div>")
            .Append("<div>报告日期<b>").Append(E(FormatTime(analysis.Time.ExecutionEndedAt ??
                analysis.Time.SourceRecordCreatedAt))).Append("</b></div>")
            .Append("<div>训练状态<b>").Append(E(TrainingStateLabel(analysis.Time.TrainingState))).Append("</b></div>")
            .Append("<div>可用指标<b>").Append(metricCount).Append(" 项</b></div>")
            .Append("</div>");
    }

    private static void BuildTrainingSection(
        StringBuilder html, IReTourSessionAnalysisDto analysis,
        IReadOnlyList<IReTourMetricDto> metrics)
    {
        html.Append("<section class=\"train\">")
            .Append("<div class=\"train-title\"><i></i><h2>")
            .Append(E(analysis.Activity.DisplayName))
            .Append("</h2><span>").Append(E(ActivityFocus(analysis.Activity.CanonicalCode)))
            .Append("</span></div>");

        html.Append("<div class=\"sub-title\">设置参数</div><div class=\"params\">");
        var parameters = analysis.Plan.Parameters.Where(x => !string.IsNullOrWhiteSpace(x.Value)).ToArray();
        if (parameters.Length == 0 && analysis.Plan.DurationSeconds is > 0)
        {
            html.Append("<div>时间设置<b>").Append(analysis.Plan.DurationSeconds.Value).Append(" 秒</b></div>");
        }
        foreach (var parameter in parameters)
        {
            html.Append("<div>").Append(E(parameter.DisplayName)).Append("<b>")
                .Append(E(parameter.Value)).Append("</b></div>");
        }
        if (parameters.Length == 0 && analysis.Plan.DurationSeconds is not > 0)
        {
            html.Append("<div>记录设置<b>未记录</b></div>");
        }
        html.Append("</div>");

        html.Append("<div class=\"sub-title\">训练结果</div><div class=\"metrics\">");
        if (metrics.Count == 0)
        {
            html.Append("<div class=\"metric\"><div class=\"label\">结果记录</div><div class=\"value\">未记录</div></div>");
        }
        else
        {
            foreach (var metric in metrics.Take(8))
            {
                html.Append("<div class=\"metric\"><div class=\"label\">")
                    .Append(E(metric.DisplayName)).Append("</div><div class=\"value\">")
                    .Append(E(FormatMetric(metric))).Append("</div></div>");
            }
        }
        html.Append("</div>");

        html.Append("<div class=\"sub-title\">数据可视化</div>");
        BuildPathway(html, analysis);

        BuildInsight(html, analysis, metrics);
        html.Append("</section>");
    }

    private static void BuildPathway(StringBuilder html, IReTourSessionAnalysisDto analysis)
    {
        var details = analysis.Result.PathwayDetails;
        var svg = PathwaySvg.Render(details, out var note);
        html.Append("<div class=\"pathway-wrap\"><div class=\"pathway-main\">")
            .Append("<div class=\"segment\"><div class=\"segment-head\"><div class=\"segment-name\">")
            .Append(E(analysis.Activity.DisplayName))
            .Append("<small>").Append(E(note)).Append("</small></div></div>")
            .Append("<div class=\"chart-scroll\">").Append(svg).Append("</div>")
            .Append("</div></div><div class=\"legend\">")
            .Append("<div><i class=\"lg-valid\"></i>有效 / 踩准</div>")
            .Append("<div><i class=\"lg-invalid\"></i>错误 / 偏差</div>")
            .Append("<div><i class=\"lg-miss\"></i>未踩踏</div>")
            .Append("</div></div>");
    }

    private static void BuildInsight(
        StringBuilder html, IReTourSessionAnalysisDto analysis,
        IReadOnlyList<IReTourMetricDto> metrics)
    {
        var reading = analysis.Interpretation;
        var rows = new (string Tag, string Class, string Text)[]
        {
            ("结论性评价", "tag-conclusion", FirstText(reading.Summary,
                metrics.Count == 0
                    ? "本次训练暂无可用于生成报告的汇总结果。"
                    : $"本次训练共读取 {metrics.Count} 项有效汇总指标，详细结果见上方指标卡。")),
            ("指标解读", "tag-metric", FirstText(reading.Observations,
                "指标按源记录白名单展示；数值变化不等同于康复效果。")),
            ("异常提示", "tag-alert", FirstText(reading.Limitations,
                "本次记录未标记额外异常；请结合原始训练记录与临床观察判断。")),
            ("训练建议", "tag-advice", FirstText(reading.NextChecks,
                "建议结合连续多次训练记录观察趋势，再调整训练参数。"))
        };

        html.Append("<div class=\"insight\"><div class=\"insight-head\"><i></i>文案解析 · 结论 / 解读 / 提示 / 建议</div><div class=\"insight-body\">");
        foreach (var row in rows)
        {
            html.Append("<div class=\"insight-row\"><span class=\"tag ")
                .Append(row.Class).Append("\">").Append(row.Tag).Append("</span><p>")
                .Append(E(row.Text)).Append("</p></div>");
        }
        html.Append("</div></div>");
    }

    private static string FirstText(IReadOnlyList<string> texts, string fallback)
    {
        var first = texts.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        return string.IsNullOrWhiteSpace(first) ? fallback : first;
    }

    private static string FirstText(string text, string fallback) =>
        string.IsNullOrWhiteSpace(text) ? fallback : text;

    private static string FormatMetric(IReTourMetricDto metric) =>
        metric.NormalizedValue.HasValue
            ? IReTourReportMetricFormatter.Value(
                metric.MetricCode, metric.NormalizedValue.Value, metric.Unit)
            : "未记录";

    private static string ActivityFocus(string code) => code switch
    {
        "reaction_primary" or "reaction_secondary" => "定向力 / 认知 / 下肢控制",
        "balance_bridge" => "重心控制 / 平衡能力",
        "gait_assessment" => "步态 / 步行参数",
        "vibration_primary" or "rhythm_primary" => "节律控制 / 步态稳定性",
        _ => "步态 / 步行速度"
    };

    private static string TrainingStateLabel(string state) => state switch
    {
        "completed" => "完整完成",
        "interrupted" => "训练中断",
        "not_started" => "尚未开始",
        "not_completed" => "未完成",
        _ => "状态待确认"
    };

    private static string FormatTime(DateTimeOffset? value) =>
        value?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "未记录";

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private const string Styles = @"
:root{--primary:#1E9E7A;--primary-dark:#147A5E;--primary-light:#5CC9A3;--purple:#7B72C4;--orange:#E8A84C;--border:#D3E8E0;--bg-soft:#EAF6F1;--bg-lighter:#D9EFE6;--text:#2D3748;--text-2:#738A82;--text-3:#A3B5AF;--invalid:#D64545;--miss:#C0D0E0}
*{box-sizing:border-box;margin:0;padding:0}
body{font-family:'PingFang SC','Microsoft YaHei','Helvetica Neue',Arial,sans-serif;background:#EEF6F2;color:var(--text);font-size:13px;line-height:1.6;padding:24px 16px;-webkit-font-smoothing:antialiased}
.report{max-width:1000px;margin:0 auto;background:#fff;border:1px solid var(--border);border-radius:12px;overflow:hidden;box-shadow:0 8px 32px rgba(61,95,224,.08)}
.report-header{background:linear-gradient(135deg,#1E9E7A 0%,#5CC9A3 100%);color:#fff;padding:30px 36px}
.report-header h1{font-size:24px;font-weight:600;letter-spacing:.5px;margin-bottom:6px}
.report-header p{font-size:13px;opacity:.9}
.patient-bar{display:flex;flex-wrap:wrap;gap:32px;padding:16px 36px;background:var(--bg-soft);border-bottom:1px solid var(--border);font-size:12px;color:var(--text-2)}
.patient-bar b{color:var(--text);font-weight:600;margin-left:8px}
.train{padding:28px 36px;border-bottom:1px solid var(--border)}
.train:last-child{border-bottom:none}
.train-title{display:flex;align-items:center;gap:10px;margin-bottom:20px}
.train-title i{width:4px;height:20px;background:var(--primary);border-radius:2px;display:block}
.train-title h2{font-size:17px;color:var(--primary-dark);font-weight:600}
.train-title span{font-size:11px;color:var(--text-3);margin-left:auto}
.sub-title{font-size:13px;color:var(--primary-dark);font-weight:600;margin:18px 0 12px;padding-left:10px;border-left:3px solid var(--primary)}
.params{display:flex;flex-wrap:wrap;gap:10px 28px;font-size:12px;color:var(--text-2)}
.params div{min-width:120px}
.params b{display:block;color:var(--text);font-weight:600;font-size:13px;margin-top:2px}
.metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(120px,1fr));gap:12px}
.metric{background:var(--bg-soft);border:1px solid var(--border);border-radius:8px;padding:12px 14px}
.metric .label{font-size:11px;color:var(--text-2);margin-bottom:4px}
.metric .value{font-size:20px;font-weight:700;color:var(--primary-dark);font-variant-numeric:tabular-nums;line-height:1.2;overflow-wrap:anywhere}
.pathway-wrap{display:flex;gap:20px;align-items:flex-start;flex-wrap:wrap}
.pathway-main{flex:1 1 520px;min-width:0}
.segment{border:1px solid var(--border);border-radius:8px;padding:14px 16px;background:#fff}
.segment-head{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;margin-bottom:10px}
.segment-name{font-size:12px;font-weight:600;color:var(--text)}
.segment-name small{display:block;color:var(--text-2);font-weight:400;font-size:11px;margin-top:2px}
.chart-scroll{overflow-x:auto}
.chart-scroll svg{display:block;width:100%;height:auto;min-width:300px}
.legend{display:flex;flex-direction:column;gap:6px;font-size:11px;color:var(--text-2);flex:0 0 112px;padding-top:6px}
.legend div{display:flex;align-items:center;gap:7px}
.legend i{width:12px;height:12px;border-radius:50%;display:block;flex-shrink:0}
.legend .lg-valid{background:var(--primary)}.legend .lg-invalid{background:var(--invalid)}.legend .lg-miss{background:#fff;border:2px dashed var(--miss)}
.insight{margin-top:18px;border:1px solid var(--border);border-radius:8px;overflow:hidden;background:var(--bg-soft)}
.insight-head{display:flex;align-items:center;gap:8px;padding:10px 16px;background:var(--bg-lighter);border-bottom:1px solid var(--border);font-size:13px;font-weight:600;color:var(--primary-dark)}
.insight-head i{width:14px;height:14px;border-radius:4px;background:var(--primary);display:inline-block;position:relative;flex-shrink:0}
.insight-body{padding:6px 16px}
.insight-row{display:flex;gap:12px;padding:9px 0;border-bottom:1px solid var(--border);font-size:12px;line-height:1.7}
.insight-row:last-child{border-bottom:none}
.tag{flex:0 0 76px;align-self:flex-start;text-align:center;font-size:10px;color:#fff;border-radius:10px;padding:2px 0;white-space:nowrap}
.tag-conclusion{background:var(--primary)}.tag-metric{background:var(--purple)}.tag-alert{background:var(--invalid)}.tag-advice{background:var(--orange)}
.insight-row p{flex:1;color:var(--text)}
@media (max-width:640px){body{padding:0}.report{border-radius:0;border:none}.report-header,.patient-bar,.train{padding-left:20px;padding-right:20px}.legend{flex-direction:row;flex-wrap:wrap;flex-basis:100%}}
";

    /// <summary>Server-side SVG builders for the point-level evidence we actually have.</summary>
    private static class PathwaySvg
    {
        private const string Green = "#1E9E7A";
        private const string Red = "#D64545";
        private const string Orange = "#E8A84C";
        private const string Miss = "#C0D0E0";
        private const string Line = "#D3E8E0";
        private const string Dark = "#147A5E";
        private static readonly string[] Directions =
            { "前", "右前", "右", "右后", "后", "左后", "左", "左前" };

        public static string Render(JObject? details, out string note)
        {
            var chart = details?["g_chartData"] as JObject ?? details?["rice_ItemInfo"] as JObject;
            if (HasCounts(chart, "riceRightPoint") || HasCounts(chart, "riceTargetPoint"))
            {
                note = "按八方向目标点位的有效 / 错误 / 未踩踏分布绘制";
                return Rice(chart!);
            }

            var balance = details?["g_balanceData"] as JArray;
            if (balance != null && balance.Count > 0)
            {
                note = "重心偏离时间轴按源 step 编码映射为黄 / 橙 / 红段";
                return Balance(balance);
            }

            var steps = details?["g_stepActual"] as JArray;
            if (steps != null && steps.Count > 0)
            {
                note = "点位有效性按源记录 time 字段判定，空值表示未踩踏";
                return Steps(steps);
            }

            note = "本次记录未提供点位级数据，仅展示汇总指标";
            return Empty();
        }

        private static bool HasCounts(JObject? chart, string name) =>
            chart?[name] is JObject obj && obj.Properties().Any();

        private static Dictionary<int, int> Counts(JObject? chart, string name)
        {
            var result = new Dictionary<int, int>();
            if (chart?[name] is not JObject obj) return result;
            foreach (var property in obj.Properties())
            {
                if (int.TryParse(property.Name, NumberStyles.Integer, CultureInfo.InvariantCulture, out var key) &&
                    decimal.TryParse(property.Value.ToString(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                    result[key] = (int)Math.Round(value);
            }
            return result;
        }

        private static string Rice(JObject chart)
        {
            var right = Counts(chart, "riceRightPoint");
            var wrong = Counts(chart, "riceWrongPoint");
            var target = Counts(chart, "riceTargetPoint");
            var pass = Counts(chart, "ricePassPoint");
            var max = Enumerable.Range(1, 8).Select(i => Math.Max(target.GetValueOrDefault(i), pass.GetValueOrDefault(i)))
                .DefaultIfEmpty(1).Max();
            if (max <= 0) max = 1;

            const int cx = 180, cy = 150, r = 96;
            var svg = new StringBuilder();
            svg.Append("<svg viewBox=\"0 0 360 300\" role=\"img\" aria-label=\"八方向响应雷达图\">");
            for (var ring = 1; ring <= 4; ring++)
            {
                var rr = r * ring / 4.0;
                var points = string.Join(" ", Enumerable.Range(0, 8).Select(i =>
                {
                    var a = (-90 + i * 45) * Math.PI / 180;
                    return $"{(cx + rr * Math.Cos(a)):F1},{(cy + rr * Math.Sin(a)):F1}";
                }));
                svg.Append($"<polygon points=\"{points}\" fill=\"none\" stroke=\"{Line}\" stroke-width=\"1\"/>");
            }
            for (var i = 0; i < 8; i++)
            {
                var a = (-90 + i * 45) * Math.PI / 180;
                svg.Append($"<line x1=\"{cx}\" y1=\"{cy}\" x2=\"{cx + r * Math.Cos(a):F1}\" y2=\"{cy + r * Math.Sin(a):F1}\" stroke=\"{Line}\"/>");
                var lx = cx + (r + 32) * Math.Cos(a);
                var ly = cy + (r + 32) * Math.Sin(a);
                svg.Append($"<text x=\"{lx:F1}\" y=\"{ly + 4:F1}\" text-anchor=\"middle\" font-size=\"11\" fill=\"#738A82\">{Directions[i]}</text>");
            }
            var shape = string.Join(" ", Enumerable.Range(1, 8).Select(i =>
            {
                var a = (-90 + (i - 1) * 45) * Math.PI / 180;
                var rr = r * Math.Max(target.GetValueOrDefault(i), pass.GetValueOrDefault(i)) / (double)max;
                return $"{(cx + rr * Math.Cos(a)):F1},{(cy + rr * Math.Sin(a)):F1}";
            }));
            svg.Append($"<polygon points=\"{shape}\" fill=\"rgba(30,158,122,.22)\" stroke=\"{Green}\" stroke-width=\"2\"/>");
            for (var i = 1; i <= 8; i++)
            {
                var a = (-90 + (i - 1) * 45) * Math.PI / 180;
                var rr = r * Math.Max(target.GetValueOrDefault(i), pass.GetValueOrDefault(i)) / (double)max;
                var x = cx + rr * Math.Cos(a);
                var y = cy + rr * Math.Sin(a);
                var state = wrong.GetValueOrDefault(i) > 0 ? "invalid" :
                    right.GetValueOrDefault(i) > 0 ? "valid" : "miss";
                Dot(svg, x, y, state, i, 9);
            }
            svg.Append($"<circle cx=\"{cx}\" cy=\"{cy}\" r=\"5\" fill=\"{Dark}\"/><text x=\"{cx}\" y=\"{cy + 22}\" text-anchor=\"middle\" font-size=\"10\" fill=\"#738A82\">站立点</text>");
            svg.Append("</svg>");

            var bars = new StringBuilder();
            for (var i = 1; i <= 8; i++)
            {
                var valid = right.GetValueOrDefault(i);
                var invalid = wrong.GetValueOrDefault(i);
                var miss = Math.Max(0, target.GetValueOrDefault(i) - valid - invalid);
                var total = Math.Max(1, valid + invalid + miss);
                var unit = 100.0 / total;
                bars.Append($"<div style=\"display:flex;align-items:center;gap:8px;font-size:11px;margin-top:5px\">")
                    .Append($"<span style=\"width:28px;color:#738A82\">{Directions[i - 1]}</span>")
                    .Append("<span style=\"flex:1;height:11px;background:#D9EFE6;border-radius:6px;display:flex;overflow:hidden\">")
                    .Append($"<span style=\"width:{valid * unit:F1}%;background:{Green}\"></span>")
                    .Append($"<span style=\"width:{invalid * unit:F1}%;background:{Red}\"></span>")
                    .Append($"<span style=\"width:{miss * unit:F1}%;background:{Miss}\"></span></span>")
                    .Append($"<span style=\"width:34px;text-align:right;color:#2D3748\">{valid}/{total}</span></div>");
            }
            return svg.Append(bars).ToString();
        }

        private static string Steps(JArray steps)
        {
            var svg = new StringBuilder();
            var drawn = 0;
            foreach (var segment in steps.Take(3))
            {
                if (segment is not JArray points || points.Count == 0) continue;
                drawn++;
                var y = drawn == 1 ? 44 : drawn == 2 ? 92 : 140;
                var count = Math.Min(points.Count, 20);
                var step = 560.0 / Math.Max(1, count - 1);
                var plotted = new List<(double X, double Y, string State, int Number)>();
                for (var i = 0; i < count; i++)
                {
                    var point = points[i] as JObject;
                    var hasTime = point?["time"] != null && point["time"]!.Type != JTokenType.Null;
                    var number = SensorNumber(point);
                    plotted.Add((50 + i * step, y + (i % 2 == 0 ? -8 : 8), hasTime ? "valid" : "miss", number));
                }
                svg.Append($"<text x=\"12\" y=\"{y}\" font-size=\"10\" fill=\"#738A82\">第{drawn}段</text>");
                svg.Append($"<polyline points=\"{string.Join(" ", plotted.Select(p => $"{p.X:F1},{p.Y:F1}"))}\" fill=\"none\" stroke=\"{Line}\" stroke-width=\"1.5\" stroke-dasharray=\"4 3\"/>");
                foreach (var point in plotted)
                    Dot(svg, point.X, point.Y, point.State, point.Number, 8);
            }
            if (drawn == 0) return Empty();
            return $"<svg viewBox=\"0 0 620 {40 + drawn * 48}\" role=\"img\" aria-label=\"行走响应步道\">{svg}</svg>";
        }

        private static int SensorNumber(JObject? point)
        {
            if (point == null) return 0;
            foreach (var name in new[] { "g_StrightSensorInfo", "g_TransverseSensorInfo", "sensor", "g_StepSensorInfo" })
            {
                if (point[name] is JToken token &&
                    int.TryParse(token.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
                    return value;
            }
            return 0;
        }

        private static string Balance(JArray balance)
        {
            var items = balance.OfType<JObject>().Take(40).ToArray();
            if (items.Length == 0) return Empty();
            var totalDuration = items.Sum(item => Math.Max(1, Duration(item)));
            var svg = new StringBuilder();
            svg.Append("<svg viewBox=\"0 0 660 110\" role=\"img\" aria-label=\"重心偏离时间轴\">");
            svg.Append("<text x=\"12\" y=\"20\" font-size=\"11\" fill=\"#147A5E\" font-weight=\"600\">重心偏离时间轴</text>");
            var x = 12.0;
            foreach (var item in items)
            {
                var duration = Math.Max(1, Duration(item));
                var width = 636.0 * duration / totalDuration;
                var level = StepLevel(item["step"]);
                var fill = level switch { 1 => "#F6D98A", 2 => Orange, 3 => Red, _ => "#EAF6F1" };
                svg.Append($"<rect x=\"{x:F1}\" y=\"36\" width=\"{Math.Max(1, width):F1}\" height=\"34\" rx=\"3\" fill=\"{fill}\" stroke=\"{Line}\"/>");
                x += width;
            }
            svg.Append("<text x=\"12\" y=\"94\" font-size=\"10\" fill=\"#738A82\">黄=轻度 · 橙=中度 · 红=重度 · 留白=未记录偏离</text>");
            svg.Append("</svg>");
            return svg.ToString();
        }

        private static int Duration(JObject item) =>
            int.TryParse(item["duration"]?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

        private static int StepLevel(JToken? token)
        {
            if (!int.TryParse(token?.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step)) return 0;
            return step switch
            {
                1 or 2 => 1,
                3 or 4 => 2,
                5 or 6 => 3,
                _ => 0
            };
        }

        private static string Empty() =>
            "<svg viewBox=\"0 0 620 90\" role=\"img\" aria-label=\"暂无点位图\">" +
            "<rect x=\"12\" y=\"18\" width=\"596\" height=\"54\" rx=\"8\" fill=\"#EAF6F1\" stroke=\"#D3E8E0\"/>" +
            "<text x=\"310\" y=\"50\" text-anchor=\"middle\" font-size=\"13\" fill=\"#738A82\">本次记录未提供点位级数据</text></svg>";

        private static void Dot(StringBuilder svg, double x, double y, string state, int number, int radius)
        {
            if (state == "valid" || state == "invalid")
            {
                var fill = state == "valid" ? Green : Red;
                svg.Append($"<circle cx=\"{x:F1}\" cy=\"{y:F1}\" r=\"{radius}\" fill=\"{fill}\"/>");
                var mark = state == "valid"
                    ? $"M{x - 4:F1},{y:F1} L{x - 1:F1},{y + 3.5:F1} L{x + 4.5:F1},{y - 3.5:F1}"
                    : $"M{x - 3.5:F1},{y - 3.5:F1} L{x + 3.5:F1},{y + 3.5:F1} M{x + 3.5:F1},{y - 3.5:F1} L{x - 3.5:F1},{y + 3.5:F1}";
                svg.Append($"<path d=\"{mark}\" stroke=\"#fff\" stroke-width=\"2\" fill=\"none\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");
            }
            else
            {
                svg.Append($"<circle cx=\"{x:F1}\" cy=\"{y:F1}\" r=\"{radius}\" fill=\"#fff\" stroke=\"{Miss}\" stroke-width=\"2\" stroke-dasharray=\"3 2\"/>");
            }
            if (number > 0)
                svg.Append($"<text x=\"{x:F1}\" y=\"{y - radius - 5:F1}\" text-anchor=\"middle\" font-size=\"9\" fill=\"{Dark}\">{number}</text>");
        }
    }
}
