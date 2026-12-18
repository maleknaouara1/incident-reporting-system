using IncidentReporting.API.Filters;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Integrations;
using IncidentReporting.Application.Integrations.Dtos;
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

    public IntegrationsController(AutomationService automation)
    {
        _automation = automation;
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
