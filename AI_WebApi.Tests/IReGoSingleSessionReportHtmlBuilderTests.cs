using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Services.AITools.IReGo;

namespace AI_WebApi.Tests;

public sealed class IReGoSingleSessionReportHtmlBuilderTests
{
    [Fact]
    public void Html_matches_confirmed_patient_facing_template_rules()
    {
        var plan = Block(1, "game", "game", "宇宙拼图",
            Metric("plan_game_mode", 3),
            Metric("plan_set_time", 1));
        var report = Block(1, "game", "game", "宇宙拼图",
            Metric("game_mode", 3),
            Metric("game_difficulty", 2),
            Metric("game_score", 10),
            Metric("game_training_duration", 1));
        var analysis = new IReGoSessionAnalysisDto
        {
            Time = new IReGoSessionTimeDto
            {
                ScheduledAt = DateTimeOffset.Parse("2025-05-21T09:00:00+08:00"),
                ReportRecordedAt = DateTimeOffset.Parse("2025-05-21T14:10:00+08:00"),
                TrainingState = "completed"
            },
            Plan = new IReGoPlanDetailDto { Blocks = new[] { plan } },
            ReportBlocks = new[] { report },
            BlockComparison = new[]
            {
                new IReGoBlockComparisonDto
                {
                    PlanSequence = 1,
                    ReportSequence = 1,
                    Status = "matched_exact"
                }
            }
        };

        var html = new IReGoSingleSessionReportHtmlBuilder().Build(
            analysis,
            Evaluation(1, "excellent"));

        Assert.Contains("本次训练已结束", html);
        Assert.Contains("计划项目完成率</span><strong>100%", html);
        Assert.Contains("AI评价", html);
        Assert.Contains("纳入统计的计划项目共1项，其中1项与实际训练匹配", html);
        Assert.DoesNotContain("实际训练与原计划有差异", html);
        Assert.Contains("本次游戏表现评价为<b>未评价</b>", html);
        Assert.Contains("宇宙拼图", html);
        Assert.Contains("训练得分", html);
        Assert.Contains(">10<", html);
        var heroEnd = html.IndexOf("</header>", StringComparison.Ordinal);
        var heroHtml = html[..heroEnd];
        Assert.DoesNotContain("训练游戏得分", heroHtml);
        Assert.Equal(4, CountOccurrences(heroHtml, "<span>"));
        Assert.Contains("计划与实际训练对照", html);
        Assert.DoesNotContain("计划中未完成的训练", html);
        Assert.DoesNotContain("实际完成的计划外训练", html);
        var comparisonStart = html.IndexOf(
            "计划与实际训练对照",
            StringComparison.Ordinal);
        var detailsStart = html.IndexOf(
            "各训练项目详情",
            StringComparison.Ordinal);
        var comparisonHtml = html[comparisonStart..detailsStart];
        Assert.Contains("游戏模式", comparisonHtml);
        Assert.DoesNotContain("训练难度", comparisonHtml);
        Assert.DoesNotContain("训练得分", comparisonHtml);
        Assert.DoesNotContain("<span>训练时长</span>", comparisonHtml);
        Assert.DoesNotContain("暂不可比", html);
        Assert.DoesNotContain("可比项目完成率", html);
        Assert.DoesNotContain("样本计数", html);
        Assert.DoesNotContain("ReportMode", html);
        Assert.DoesNotContain("数据质量", html);
    }

    [Fact]
    public void Completed_session_explains_unmatched_plan_items_using_only_eligible_items()
    {
        var analysis = new IReGoSessionAnalysisDto
        {
            Time = new IReGoSessionTimeDto { TrainingState = "completed" },
            Plan = new IReGoPlanDetailDto
            {
                Blocks = new[]
                {
                    Block(1, "sit_stand", "training", "坐站训练"),
                    Block(2, "unknown", "unknown", "其他项目")
                }
            },
            ReportBlocks = new[]
            {
                Block(1, "walking", "training", "步行训练"),
                Block(2, "game", "game", "训练游戏", Metric("game_score", 1))
            }
        };

        var html = new IReGoSingleSessionReportHtmlBuilder().Build(
            analysis, CompletionOnlyEvaluation());

        Assert.Contains("本次训练已结束", html);
        Assert.Contains("计划项目完成率</span><strong>0%", html);
        Assert.Contains("纳入统计的计划项目共1项，其中0项与实际训练匹配", html);
        Assert.Contains("实际训练与原计划有差异，完成率只反映项目匹配情况", html);
        Assert.Contains("得分1分，本次游戏表现评价为<b>未评价</b>", html);
        Assert.DoesNotContain("第一列 · 计划", html);
        Assert.Contains("计划中未完成的训练", html);
        Assert.Contains("实际完成的计划外训练", html);
    }

    [Fact]
    public void Comparison_pairs_by_sequence_and_separates_unmatched_items_from_completion()
    {
        var analysis = new IReGoSessionAnalysisDto
        {
            Time = new IReGoSessionTimeDto { TrainingState = "completed" },
            Plan = new IReGoPlanDetailDto
            {
                Blocks = new[]
                {
                    Block(2, "sit_stand", "training", "坐站训练", Metric("plan_set_time", 5)),
                    Block(1, "walking", "training", "步行训练")
                }
            },
            ReportBlocks = new[]
            {
                Block(1, "game", "game", "拼图<一>", Metric("game_score", 12)),
                Block(2, "walking", "training", "步行训练")
            },
            BlockComparison = new[]
            {
                new IReGoBlockComparisonDto { ReportSequence = 1, Status = "unplanned_report_block" },
                new IReGoBlockComparisonDto { PlanSequence = 2, Status = "planned_without_result" },
                new IReGoBlockComparisonDto { PlanSequence = 1, ReportSequence = 2, Status = "matched_with_warning" },
                new IReGoBlockComparisonDto { PlanSequence = 2, Status = "planned_without_result" }
            }
        };

        var html = new IReGoSingleSessionReportHtmlBuilder().Build(analysis, CompletionOnlyEvaluation());
        var start = html.IndexOf("计划与实际训练对照", StringComparison.Ordinal);
        var missing = html.IndexOf("计划中未完成的训练", StringComparison.Ordinal);
        var extra = html.IndexOf("实际完成的计划外训练", StringComparison.Ordinal);
        var end = html.IndexOf("各训练项目详情", StringComparison.Ordinal);
        Assert.True(start >= 0 && start < missing && missing < extra && extra < end);
        Assert.Contains("计划项目完成率</span><strong>50%", html);
        Assert.Contains("纳入统计的计划项目共2项，其中1项与实际训练匹配", html);
        Assert.Equal(2, CountOccurrences(html[start..missing], "步行训练"));
        Assert.Equal(1, CountOccurrences(html[missing..extra], "第2项计划"));
        Assert.Contains("设置训练时长", html[missing..extra]);
        Assert.Contains("第1项训练", html[extra..end]);
        Assert.Contains("拼图&lt;一&gt;", html[extra..end]);
        Assert.DoesNotContain("训练得分", html[extra..end]);
        Assert.Contains("训练得分", html[end..]);
    }

    [Fact]
    public void Comparison_displays_actual_parameter_when_plan_contains_counterpart()
    {
        var plan = Block(1, "game", "game", "宇宙拼图",
            Metric("plan_game_mode", 3),
            Metric("plan_game_intensity", 1));
        var report = Block(1, "game", "game", "宇宙拼图",
            Metric("game_mode", 3),
            Metric("game_difficulty", 2));
        var analysis = new IReGoSessionAnalysisDto
        {
            Plan = new IReGoPlanDetailDto { Blocks = new[] { plan } },
            ReportBlocks = new[] { report },
            BlockComparison = new[]
            {
                new IReGoBlockComparisonDto
                {
                    PlanSequence = 1,
                    ReportSequence = 1,
                    Status = "matched_exact"
                }
            }
        };

        var html = new IReGoSingleSessionReportHtmlBuilder().Build(
            analysis,
            CompletionOnlyEvaluation());
        var comparisonStart = html.IndexOf(
            "计划与实际训练对照",
            StringComparison.Ordinal);
        var detailsStart = html.IndexOf(
            "各训练项目详情",
            StringComparison.Ordinal);
        var comparisonHtml = html[comparisonStart..detailsStart];

        Assert.Contains("训练难度", comparisonHtml);
        Assert.Contains(">2<", comparisonHtml);
    }

    private static int CountOccurrences(string value, string search)
    {
        var count = 0;
        var startIndex = 0;
        while ((startIndex = value.IndexOf(
                   search,
                   startIndex,
                   StringComparison.Ordinal)) >= 0)
        {
            count++;
            startIndex += search.Length;
        }

        return count;
    }

    private static IReGoContentBlockDto Block(
        int sequence,
        string content,
        string interaction,
        string name,
        params MetricFactDto[] metrics) => new()
        {
            Sequence = sequence,
            RehabContent = content,
            InteractionType = interaction,
            Name = name,
            DisplayName = name,
            Metrics = metrics
        };

    private static MetricFactDto Metric(string code, object value) => new()
    {
        MetricCode = code,
        RawValue = value,
        NormalizedValue = Convert.ToDecimal(value),
        ValueStatus = "valid",
        UnitStatus = "unverified"
    };

    private static IReGoSingleSessionAiEvaluationDto Evaluation(
        int gameSequence,
        string gameLevel) => new()
        {
            CompletionLevel = "high",
            GameEvaluations = new[]
            {
                new IReGoGamePerformanceEvaluationDto
                {
                    ReportSequence = gameSequence,
                    PerformanceLevel = gameLevel
                }
            }
        };

    private static IReGoSingleSessionAiEvaluationDto CompletionOnlyEvaluation() =>
        new()
        {
            CompletionLevel = "high"
        };
}
