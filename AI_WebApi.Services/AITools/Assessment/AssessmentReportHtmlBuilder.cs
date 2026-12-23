using System.Globalization;
using System.Net;
using System.Text;
using AI_WebApi.Model.DTOs.AITools;

namespace AI_WebApi.Services.AITools.Assessment;

/// <summary>
/// Renders the assessment report with the shared pink iRecog template.
/// Everything is inline CSS/SVG: the PNG renderer loads the page with no network access,
/// so no JavaScript or external chart library is used.
/// </summary>
public static class AssessmentReportHtmlBuilder
{
    public static string Build(AssessmentToolDataDto data)
    {
        var record = data.Records.FirstOrDefault();
        var html = new StringBuilder(20 * 1024);
        html.Append("<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\">");
        html.Append("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">");
        html.Append("<style>").Append(Styles).Append("</style></head><body><article class=\"report\">");
        BuildHeader(html, data, record);
        BuildPatientBar(html, data, record);
        html.Append("<main><section class=\"train\">");
        BuildTrainTitle(html, record);
        BuildMetrics(html, record);
        BuildVisualization(html, record);
        BuildInsight(html, data, record);
        html.Append("</section></main>");
        html.Append("</article></body></html>");
        return html.ToString();
    }

    private static void BuildHeader(StringBuilder html, AssessmentToolDataDto data, AssessmentRecordDto? record)
    {
        html.Append("<header class=\"report-header\"><h1>iRecog 量表报告</h1><p>")
            .Append(E(record?.ScaleName ?? "待识别量表"))
            .Append(" · 通用模板 v3.0</p></header>");
    }

    private static void BuildPatientBar(StringBuilder html, AssessmentToolDataDto data, AssessmentRecordDto? record)
    {
        var patient = data.Patient;
        var checkDate = string.IsNullOrWhiteSpace(patient.CheckDate)
            ? record?.RecordedAt?.ToString("yyyy-MM-dd") ?? "未记录"
            : patient.CheckDate;
        html.Append("<div class=\"patient-bar\">");
        Field(html, "姓名", patient.Name);
        Field(html, "账号", patient.Account);
        Field(html, "性别", patient.Gender);
        Field(html, "学历", patient.Education);
        Field(html, "年龄", patient.Age);
        Field(html, "住院号", string.Empty);
        Field(html, "检查日期", checkDate);
        Field(html, "科室", patient.Department);
        Field(html, "床号", patient.BedNo);
        html.Append("</div>");
    }

    private static void BuildTrainTitle(StringBuilder html, AssessmentRecordDto? record)
    {
        html.Append("<div class=\"train-title\"><i></i><h2>")
            .Append(E(record?.ScaleName ?? "待识别量表"))
            .Append("</h2><span>").Append(E(DomainLabel(record))).Append("</span></div>");
    }

    private static void BuildMetrics(StringBuilder html, AssessmentRecordDto? record)
    {
        html.Append("<div class=\"sub-title\">得分概览</div><div class=\"metrics\">");
        var score = record?.ReportedScore;
        var threshold = RiskThreshold(record);
        Metric(html, "本次得分", score is { } s ? Num(s) : "—", "分", true);
        Metric(html, "风险阈值", threshold is { } t ? "≥" + Num(t) : "未核验", threshold is null ? string.Empty : "分", false);
        Metric(html, "评估结论", record?.Interpretation?.BandLabel ?? "未判读", string.Empty, false);
        Metric(html, "题目总数", record is { QuestionCount: > 0 } ? record.QuestionCount.ToString(CultureInfo.InvariantCulture) : "—", "题", false);
        Metric(html, "已作答", record?.AnsweredItemCount?.ToString(CultureInfo.InvariantCulture) ?? "—", "题", false);
        html.Append("</div>");
    }

    private static void BuildVisualization(StringBuilder html, AssessmentRecordDto? record)
    {
        html.Append("<div class=\"sub-title\">数据可视化</div><div class=\"pathway-wrap\"><div class=\"pathway-main\">");
        html.Append("<div class=\"segment\"><div class=\"segment-head\"><div class=\"segment-name\">得分阈值刻度")
            .Append("<small>").Append(RiskThreshold(record).HasValue
                ? "指针为本次得分，红色区为风险区间"
                : "指针为本次得分；该量表未核验风险阈值").Append("</small></div></div>")
            .Append("<div class=\"chart-scroll\">").Append(ScaleSvg(record)).Append("</div></div>");

        var items = record?.Items ?? Array.Empty<AssessmentItemDto>();
        var answered = items.Count(x => x.Answered);
        html.Append("<div class=\"segment\"><div class=\"segment-head\"><div class=\"segment-name\">逐题作答还原")
            .Append("<small>患者所选选项以深粉色高亮</small></div><div class=\"stats\">")
            .Append("<div class=\"s-valid\"><b>").Append(answered).Append("</b>已作答</div>")
            .Append("<div class=\"s-miss\"><b>").Append(items.Count - answered).Append("</b>未作答</div>")
            .Append("</div></div>");

        if (items.Count == 0)
        {
            html.Append("<div class=\"empty-note\">源报告未记录逐题作答数据，无法还原题目与选项。</div>");
        }
        else
        {
            html.Append("<div class=\"q-list\">");
            foreach (var item in items) AppendQuestion(html, item);
            html.Append("</div>");
        }
        html.Append("<div class=\"foot-note\">").Append(E(ScoreNote(record))).Append("</div></div>");
        html.Append("</div><div class=\"legend\">")
            .Append("<div><i class=\"lg-selected\"></i>患者选项</div>")
            .Append("<div><i class=\"lg-unselected\"></i>未选中</div>")
            .Append("<div><i class=\"lg-risk\"></i>风险阈值</div>")
            .Append("</div></div>");
    }

    private static void AppendQuestion(StringBuilder html, AssessmentItemDto item)
    {
        html.Append("<div class=\"q-row\"><div class=\"q-title\">")
            .Append(item.Index).Append(".").Append(E(item.QuestionText ?? "源报告未记录题干"))
            .Append("</div><div class=\"opts\">");
        if (item.Options.Count == 0)
        {
            var label = item.Answered ? $"选项 {(item.OptionIndex ?? 0) + 1}（源报告未记录选项文字）" : "未作答";
            html.Append("<span class=\"opt").Append(item.Answered ? " selected" : string.Empty).Append("\">")
                .Append(E(label)).Append("</span>");
        }
        else
        {
            for (var i = 0; i < item.Options.Count; i++)
            {
                var selected = item.OptionIndex == i;
                var abnormal = selected && IsUncertain(item.Options[i]);
                html.Append("<span class=\"opt").Append(selected ? " selected" : string.Empty)
                    .Append(abnormal ? " abnormal" : string.Empty).Append("\">");
                if (abnormal) html.Append("<b class=\"warn-mark\">!</b>");
                html.Append(E(OptionLabel(item, i))).Append("</span>");
            }
        }
        html.Append("</div></div>");
    }

    private static string OptionLabel(AssessmentItemDto item, int index)
    {
        var option = item.Options[index];
        return index < item.OptionScores.Count ? option + "（" + Num(item.OptionScores[index]) + "分）" : option;
    }

    private static void BuildInsight(StringBuilder html, AssessmentToolDataDto data, AssessmentRecordDto? record)
    {
        html.Append("<div class=\"insight\"><div class=\"insight-head\"><i></i>文案解析 · 结论 / 解读 / 提示 / 建议</div><div class=\"insight-body\">");
        Insight(html, "tag-conclusion", "结论性评价", Conclusion(record));
        Insight(html, "tag-metric", "指标解读", MetricReading(record));
        Insight(html, "tag-alert", "异常提示", Alert(record));
        Insight(html, "tag-advice", "训练建议", Advice(data, record));
        html.Append("</div></div>");
    }

    private static void Field(StringBuilder html, string label, string? value) =>
        html.Append("<div>").Append(E(label)).Append("<b>").Append(E(string.IsNullOrWhiteSpace(value) ? "未记录" : value)).Append("</b></div>");

    private static void Metric(StringBuilder html, string label, string value, string unit, bool highlight) =>
        html.Append("<div class=\"metric").Append(highlight ? " highlight" : string.Empty).Append("\"><div class=\"label\">")
            .Append(E(label)).Append("</div><div class=\"value\">").Append(E(value))
            .Append(string.IsNullOrEmpty(unit) ? string.Empty : "<small>" + E(unit) + "</small>")
            .Append("</div></div>");

    private static void Insight(StringBuilder html, string cls, string label, string text)
    {
        html.Append("<div class=\"insight-row\"><span class=\"tag ").Append(cls).Append("\">")
            .Append(E(label)).Append("</span><p>").Append(E(text)).Append("</p></div>");
    }

    private static string DomainLabel(AssessmentRecordDto? record) => record?.ScaleType switch
    {
        1 or 8 or 9 or 10 or 11 or 12 => "认知功能 / 量表测评",
        6 or 7 => "记忆功能 / 量表测评",
        2 or 3 => "日常生活能力 / 量表测评",
        4 or 5 => "情绪状态 / 量表测评",
        _ => "量表测评"
    };

    private static decimal? RiskThreshold(AssessmentRecordDto? record)
    {
        if (record?.ScaleType == 1) return 2m;
        if (record?.ScaleType is not int type) return null;
        var bands = AssessmentInterpretationRules.Describe(type)?.Bands;
        var risk = bands?.FirstOrDefault(b => b.Label.Contains("重度") || b.Label.Contains("中度") ||
                                              b.Label.Contains("风险") || b.Label.Contains("关注"));
        return risk?.Min;
    }

    private static string Conclusion(AssessmentRecordDto? record)
    {
        if (record?.Interpretation is { Summary: { Length: > 0 } summary }) return summary;
        if (record?.ReportedScore is null) return "缺少可核验总分，未给出结论。";
        return "本次得分为 " + Num(record.ReportedScore.Value) + " 分；缺少可核验判读规则，未给出结论。";
    }

    private static string MetricReading(AssessmentRecordDto? record)
    {
        if (record is null) return "没有可解析的量表记录。";
        var parts = new List<string>();
        parts.Add(record.QuestionCount > 0
            ? $"共 {record.QuestionCount} 题，已作答 {record.AnsweredItemCount?.ToString(CultureInfo.InvariantCulture) ?? "未记录"} 题"
            : "源报告未记录题目数量");
        if (record.ReportedScore is { } score)
            parts.Add(record.ScaleMaxScore is { } max ? $"本次得分 {Num(score)} 分，满分 {Num(max)} 分" : $"本次得分 {Num(score)} 分");
        if (record.RecomputedScore is { } recomputed)
            parts.Add(recomputed == record.ReportedScore ? "选项分值复算一致" : "选项分值复算不一致，请核对原始记录");
        return string.Join("；", parts) + "。";
    }

    private static string Alert(AssessmentRecordDto? record)
    {
        if (record is null) return "没有可解析的量表记录，未标记异常。";
        var notes = new List<string>();
        var threshold = RiskThreshold(record);
        if (threshold is { } limit && record.ReportedScore is { } score)
            notes.Add(score >= limit
                ? $"本次得分达到关注线（≥{Num(limit)} 分），建议复核。"
                : $"本次得分低于关注线（≥{Num(limit)} 分）。");
        else notes.Add("该量表判读规则未核验，未标记异常。");
        if (record.Items.Any(i => i.Answered && IsUncertain(i.Options.ElementAtOrDefault(i.OptionIndex ?? -1) ?? string.Empty)))
            notes.Add("出现「不知道 / 不清楚」选项，建议结合家属或治疗师观察确认。");
        return string.Join("；", notes) + "。";
    }

    private static string Advice(AssessmentToolDataDto data, AssessmentRecordDto? record)
    {
        if (record?.ScaleType == 1)
            return "建议每 6 个月复测 AD8；若后续得分上升至 ≥2 分，建议转诊进行专业认知评估。";
        var check = data.Interpretation.NextChecks.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
        return string.IsNullOrWhiteSpace(check)
            ? "建议结合原始量表说明与治疗师意见复核，必要时复测。"
            : check!;
    }

    private static bool IsUncertain(string option) =>
        option.Contains("不知道") || option.Contains("不清楚") || option.Contains("不确定") || option.Contains("无法判断");

    private static string ScoreNote(AssessmentRecordDto? record)
    {
        if (record?.ScaleType == 1)
            return "得分说明：得分≥2 有可能为早期失智表现，建议进行专业诊断和评估。";
        if (record?.Interpretation is { Summary: { Length: > 0 } summary }) return summary;
        return "本报告按源记录总分呈现，判读需以原始量表说明为准。";
    }

    private static string ScaleSvg(AssessmentRecordDto? record)
    {
        const int x0 = 36, xEnd = 580;
        var standard = record?.ScaleType is int type ? AssessmentInterpretationRules.Describe(type) : null;
        decimal? max = standard?.MaxScore ?? record?.ScaleMaxScore;
        if (max is not { } maximum || maximum <= 0)
            return "<div class=\"empty-note\">该量表尚未确认满分，暂不绘制阈值刻度。</div>";

        var threshold = RiskThreshold(record);
        var px = (decimal value) => x0 + (double)(value / maximum) * (xEnd - x0);
        var svg = new StringBuilder();
        svg.Append("<svg viewBox=\"0 0 620 95\" width=\"100%\" height=\"95\" role=\"img\">");
        svg.Append("<rect x=\"").Append(x0).Append("\" y=\"38\" width=\"").Append(xEnd - x0)
            .Append("\" height=\"14\" rx=\"3\" fill=\"#F7AEC2\"/>");
        if (threshold is { } limit && limit < maximum)
        {
            var start = Math.Clamp(px(limit), x0, xEnd);
            svg.Append("<rect x=\"").Append(start.ToString("0.##", CultureInfo.InvariantCulture))
                .Append("\" y=\"38\" width=\"").Append((xEnd - start).ToString("0.##", CultureInfo.InvariantCulture))
                .Append("\" height=\"14\" rx=\"3\" fill=\"#D64545\"/>");
        }
        var step = maximum <= 20m ? 1m : maximum <= 100m ? 5m : 10m;
        for (var value = 0m; value <= maximum; value += step)
        {
            var x = px(value).ToString("0.##", CultureInfo.InvariantCulture);
            svg.Append("<line x1=\"").Append(x).Append("\" y1=\"52\" x2=\"").Append(x)
                .Append("\" y2=\"58\" stroke=\"#B5A0A8\"/>")
                .Append("<text x=\"").Append(x).Append("\" y=\"72\" text-anchor=\"middle\" font-size=\"10\" fill=\"#8A6572\">")
                .Append(Num(value)).Append("</text>");
        }
        if (threshold is { } cut)
        {
            var x = px(cut).ToString("0.##", CultureInfo.InvariantCulture);
            svg.Append("<line x1=\"").Append(x).Append("\" y1=\"28\" x2=\"").Append(x)
                .Append("\" y2=\"56\" stroke=\"#D64545\" stroke-width=\"1.5\" stroke-dasharray=\"3 2\"/>")
                .Append("<text x=\"").Append(x).Append("\" y=\"22\" text-anchor=\"middle\" font-size=\"10\" fill=\"#D64545\">阈值 ")
                .Append(Num(cut)).Append("</text>");
        }
        if (record?.ReportedScore is { } score)
        {
            var x = px(Math.Clamp(score, 0m, maximum)).ToString("0.##", CultureInfo.InvariantCulture);
            svg.Append("<path d=\"M").Append(x).Append(",34 l-6,-10 l12,0 z\" fill=\"#B8325C\"/>")
                .Append("<text x=\"").Append(x).Append("\" y=\"90\" text-anchor=\"middle\" font-size=\"10\" font-weight=\"600\" fill=\"#B8325C\">本次 ")
                .Append(Num(score)).Append(" 分</text>");
        }
        svg.Append("</svg>");
        return svg.ToString();
    }

    private static string Num(decimal value) => value == decimal.Truncate(value)
        ? decimal.Truncate(value).ToString("0", CultureInfo.InvariantCulture)
        : value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string E(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private const string Styles = @"
        :root{--primary:#F27D99;--primary-dark:#B8325C;--primary-light:#F7AEC2;--invalid:#D64545;
              --border:#F0D3DD;--bg-soft:#FDF0F4;--bg-lighter:#FBE1EA;--text:#2D3748;--text-2:#8A6572;--text-3:#B5A0A8}
        *{box-sizing:border-box;margin:0;padding:0}
        body{font-family:""PingFang SC"",""Microsoft YaHei"",""Helvetica Neue"",Arial,sans-serif;
             background:#FBF2F5;color:var(--text);font-size:13px;line-height:1.6;-webkit-font-smoothing:antialiased;padding:24px 16px}
        .report{max-width:1000px;margin:0 auto;background:#fff;border:1px solid var(--border);border-radius:12px;overflow:hidden;box-shadow:0 8px 32px rgba(242,125,153,.10)}
        .report-header{background:linear-gradient(135deg,#F27D99 0%,#F7AEC2 100%);color:#fff;padding:30px 36px}
        .report-header h1{font-size:24px;font-weight:600;letter-spacing:.5px;margin-bottom:6px}
        .report-header p{font-size:13px;opacity:.9}
        .patient-bar{display:flex;flex-wrap:wrap;gap:16px 32px;padding:16px 36px;background:var(--bg-soft);border-bottom:1px solid var(--border);font-size:12px;color:var(--text-2)}
        .patient-bar b{color:var(--text);font-weight:600;margin-left:8px}
        .train{padding:28px 36px;border-bottom:1px solid var(--border)}
        .train-title{display:flex;align-items:center;gap:10px;margin-bottom:20px}
        .train-title i{width:4px;height:20px;background:var(--primary);border-radius:2px;display:block}
        .train-title h2{font-size:17px;color:var(--primary-dark);font-weight:600}
        .train-title span{font-size:11px;color:var(--text-3);margin-left:auto}
        .sub-title{font-size:13px;color:var(--primary-dark);font-weight:600;margin:18px 0 12px;padding-left:10px;border-left:3px solid var(--primary)}
        .metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(130px,1fr));gap:12px}
        .metric{background:var(--bg-soft);border:1px solid var(--border);border-radius:8px;padding:12px 14px}
        .metric .label{font-size:11px;color:var(--text-2);margin-bottom:4px}
        .metric .value{font-size:22px;font-weight:700;color:var(--primary-dark);font-variant-numeric:tabular-nums;line-height:1.2}
        .metric .value small{font-size:12px;font-weight:500;color:var(--text-2);margin-left:2px}
        .metric.highlight{background:linear-gradient(135deg,#FDF0F4,#FBE1EA);border-color:var(--primary-light)}
        .pathway-wrap{display:flex;gap:20px;align-items:flex-start;flex-wrap:wrap}
        .pathway-main{flex:1 1 520px;min-width:0}
        .segment{border:1px solid var(--border);border-radius:8px;padding:14px 16px;margin-bottom:12px;background:#fff}
        .segment:last-child{margin-bottom:0}
        .segment-head{display:flex;justify-content:space-between;align-items:flex-start;gap:12px;margin-bottom:10px}
        .segment-name{font-size:12px;font-weight:600;color:var(--text)}
        .segment-name small{display:block;color:var(--text-2);font-weight:400;font-size:11px;margin-top:2px}
        .stats{display:flex;gap:14px;font-size:11px;color:var(--text-2);flex-shrink:0}
        .stats div{text-align:center}
        .stats b{display:block;font-size:18px;font-weight:700;line-height:1.2;font-variant-numeric:tabular-nums}
        .stats .s-valid b{color:var(--primary-dark)} .stats .s-miss b{color:var(--text-3)}
        .chart-scroll{overflow-x:auto}
        .chart-scroll svg{display:block;min-width:280px}
        .legend{display:flex;flex-direction:column;gap:6px;font-size:11px;color:var(--text-2);flex:0 0 96px;padding-top:6px}
        .legend div{display:flex;align-items:center;gap:7px}
        .legend i{width:12px;height:12px;border-radius:3px;display:block;flex-shrink:0}
        .legend .lg-selected{background:var(--primary-dark)} .legend .lg-unselected{background:#fff;border:1px solid var(--primary-light)} .legend .lg-risk{background:var(--invalid)}
        .q-list{border-top:1px solid var(--border)}
        .q-row{display:flex;align-items:flex-start;gap:16px;padding:11px 2px;border-bottom:1px solid var(--border)}
        .q-row:last-child{border-bottom:none}
        .q-title{flex:0 0 38%;font-size:12px;color:var(--text);line-height:1.7}
        .opts{flex:1;display:flex;flex-wrap:wrap;gap:4px 14px;justify-content:flex-end}
        .opt{font-size:12px;color:var(--text-2);white-space:nowrap}
        .opt.selected{color:var(--primary-dark);font-weight:600;background:var(--bg-lighter);border-radius:6px;padding:0 5px}
        .opt.abnormal{color:var(--invalid)}
        .warn-mark{display:inline-block;margin-right:4px;font-size:11px;color:var(--invalid)}
        .foot-note,.empty-note{font-size:11px;color:var(--text-3);margin-top:10px}
        .empty-note{padding:18px;text-align:center;border:1px dashed var(--border);border-radius:8px}
        .insight{margin-top:18px;border:1px solid var(--border);border-radius:8px;overflow:hidden;background:var(--bg-soft)}
        .insight-head{display:flex;align-items:center;gap:8px;padding:10px 16px;background:var(--bg-lighter);border-bottom:1px solid var(--border);font-size:13px;font-weight:600;color:var(--primary-dark)}
        .insight-head i{width:14px;height:14px;border-radius:4px;background:var(--primary);display:inline-block;position:relative;flex-shrink:0}
        .insight-body{padding:6px 16px}
        .insight-row{display:flex;gap:12px;padding:9px 0;border-bottom:1px solid var(--border);font-size:12px;line-height:1.7}
        .insight-row:last-child{border-bottom:none}
        .tag{flex:0 0 76px;align-self:flex-start;text-align:center;font-size:10px;color:#fff;border-radius:10px;padding:2px 0;white-space:nowrap}
        .tag-conclusion{background:#B8325C} .tag-metric{background:#6C5FA8} .tag-alert{background:#D64545} .tag-advice{background:#A86510}
        .insight-row p{flex:1;color:var(--text)}
        @media(max-width:640px){body{padding:0}.report{border-radius:0;border:none}.report-header,.patient-bar,.train{padding-left:20px;padding-right:20px}.legend{flex-direction:row;flex-wrap:wrap;flex-basis:100%}.q-row{flex-direction:column;gap:6px}.q-title{flex:none}.opts{justify-content:flex-start}}
        ";
}
