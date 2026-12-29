using AI_WebApi.IServices.AITools;
using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Security;
using Microsoft.AspNetCore.Mvc;

namespace AI_WebApi.Controllers;

[ApiController]
[Route("api/ai/patients/tools")]
[ApiExplorerSettings(GroupName = PatientV2RoutingConvention.GroupName)]
[Produces("application/json")]
public sealed class WearableHealthToolsController : ControllerBase
{
    private readonly IWearableHealthService _service;
    private readonly ILogger<WearableHealthToolsController> _logger;

    public WearableHealthToolsController(IWearableHealthService service, ILogger<WearableHealthToolsController> logger)
    {
        _service = service;
        _logger = logger;
    }

    [HttpPost("get_wearable_health_summary", Name = "get_wearable_health_summary")]
    public Task<ActionResult<ToolResponseDto<WearableHealthDto>>> Summary(WearableSummaryRequest request, CancellationToken ct) =>
        Execute("get_wearable_health_summary", context => _service.SummaryAsync(context, request, HttpContext.TraceIdentifier, ct));

    [HttpPost("get_wearable_health_metrics", Name = "get_wearable_health_metrics")]
    public Task<ActionResult<ToolResponseDto<WearableHealthDto>>> Metrics(WearableMetricsRequest request, CancellationToken ct) =>
        Execute("get_wearable_health_metrics", context => _service.MetricsAsync(context, request, HttpContext.TraceIdentifier, ct));

    [HttpPost("get_wearable_health_status", Name = "get_wearable_health_status")]
    public Task<ActionResult<ToolResponseDto<WearableHealthDto>>> Status(WearableStatusRequest request, CancellationToken ct) =>
        Execute("get_wearable_health_status", context => _service.StatusAsync(context, request, HttpContext.TraceIdentifier, ct));

    private async Task<ActionResult<ToolResponseDto<WearableHealthDto>>> Execute(string tool,
        Func<TrustedPatientContext, Task<ToolResponseDto<WearableHealthDto>>> read)
    {
        ObjectResult Fail(int status, string code, string message) => StatusCode(status,
            ToolResponseDto<WearableHealthDto>.Create(tool, HttpContext.TraceIdentifier, ToolStatuses.Unavailable,
                null, new[] { code }, new ToolMetaDto(), message, "2.0.0"));

        if (HttpContext.Items[PatientV2ScopeFilter.ContextItemKey] is not TrustedPatientContext context ||
            context.Access is not { ActorRole: "patient" } access || !access.AllowsOwner(context.PatientId))
            return Fail(403, "PATIENT_SELF_REQUIRED", "仅支持患者本人查看。");

        try { return Ok(await read(context)); }
        catch (OperationCanceledException) when (HttpContext.RequestAborted.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.LogError("Wearable query failed. Tool={Tool} RequestId={RequestId} ErrorType={ErrorType}",
                tool, HttpContext.TraceIdentifier, ex.GetType().Name);
            return Fail(503, "WEARABLE_QUERY_FAILED", "暂时无法查询设备数据。");
        }
    }
}
