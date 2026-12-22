using IncidentReporting.API.Filters;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Integrations;
using IncidentReporting.Application.Integrations.Dtos;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Insights.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace IncidentReporting.API.Controllers;

// Called by n8n with X-Integration-Key (not by users): read a digest, record what it did
[ApiController]
[Route("api/integrations")]
[AllowAnonymous]
[ServiceFilter(typeof(IntegrationApiKeyFilter))]
[EnableRateLimiting("integration")]
public class IntegrationsController : ControllerBase
{
    private readonly AutomationService _automation;
    private readonly ExternalSignalService _signals;

    public IntegrationsController(AutomationService automation, ExternalSignalService signals)
    {
        _automation = automation;
        _signals = signals;
    }

    // Provider outages and exploited vulnerabilities collected by the n8n watch workflows
    [HttpPost("external-signals")]
    public async Task<ActionResult<ApiResponse<ExternalSignalBatchResult>>> PostExternalSignals(ExternalSignalBatchRequest request, CancellationToken cancellationToken)
    {
        var response = await _signals.IngestAsync(request, cancellationToken);
        return response.Success ? Ok(response) : BadRequest(response);
    }

    [HttpGet("digest")]
    public async Task<ActionResult<ApiResponse<DigestDto>>> GetDigest([FromQuery] int hours, CancellationToken cancellationToken)
    {
        var digest = await _automation.GetDigestAsync(hours, cancellationToken);
        return Ok(new ApiResponse<DigestDto> { Success = true, Message = "Digest generated.", Data = digest });
    }

    [HttpPost("incidents/{id:guid}/activity")]
    public async Task<ActionResult<ApiResponse<bool>>> AddActivity(Guid id, AutomationNoteRequest request, CancellationToken cancellationToken)
    {
        var response = await _automation.AddNoteAsync(id, request, cancellationToken);
        if (response.Success) return Ok(response);
        return response.Message == "Incident not found." ? NotFound(response) : BadRequest(response);
    }
}
