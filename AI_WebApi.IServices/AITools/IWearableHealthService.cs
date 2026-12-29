using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;

namespace AI_WebApi.IServices.AITools;

public interface IWearableHealthService
{
    Task<ToolResponseDto<WearableHealthDto>> StatusAsync(TrustedPatientContext context, WearableStatusRequest request, string requestId, CancellationToken ct);
    Task<ToolResponseDto<WearableHealthDto>> SummaryAsync(TrustedPatientContext context, WearableSummaryRequest request, string requestId, CancellationToken ct);
    Task<ToolResponseDto<WearableHealthDto>> MetricsAsync(TrustedPatientContext context, WearableMetricsRequest request, string requestId, CancellationToken ct);
}
