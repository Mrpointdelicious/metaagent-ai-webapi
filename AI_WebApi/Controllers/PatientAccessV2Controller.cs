using System.Globalization;
using AI_WebApi.Model.Domain.IReGo;
using AI_WebApi.Model.DTOs.AITools;
using AI_WebApi.Security;
using Microsoft.AspNetCore.Mvc;

namespace AI_WebApi.Controllers;

[ApiController]
[Route("api/ai/patients/tools")]
[ApiExplorerSettings(GroupName = PatientV2RoutingConvention.GroupName)]
[ServiceFilter(typeof(PatientV2ScopeFilter))]
public sealed class PatientAccessV2Controller : ControllerBase
{
    [HttpPost("resolve_patient_identity", Name = "resolve_patient_identity")]
    public ActionResult<ToolResponseDto<PatientAccessResolutionDto>> Resolve(ResolvePatientAccessRequestDto request)
    {
        var context = (TrustedPatientContext)HttpContext.Items[PatientV2ScopeFilter.ContextItemKey]!;
        var access = context.Access!;
        var data = new PatientAccessResolutionDto
        {
            PatientRef = context.PatientRef,
            IncludedAccountCount = access.IncludedAccountCount,
            // 只给患者本人返回跨入口的记忆引用。病历和报告继续使用原有授权范围。
            PatientMemoryRef = access.ActorRole == "patient" && access.AllowsOwner(context.PatientId)
                ? access.Reference("patient_memory_v1", "project.dbuser|" + access.AnchorUserId.ToString(CultureInfo.InvariantCulture))
                : null
        };
        return Ok(ToolResponseDto<PatientAccessResolutionDto>.Create("resolve_patient_identity", HttpContext.TraceIdentifier,
            ToolStatuses.Success, data,
            null, new ToolMetaDto(), contractVersion: "2.0.0"));
    }
}
