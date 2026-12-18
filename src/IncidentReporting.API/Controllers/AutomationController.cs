using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Integrations;
using IncidentReporting.Application.Integrations.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace IncidentReporting.API.Controllers;

// Admin view of the automation: is it configured, are events getting through
[ApiController]
[Route("api/automation")]
[Authorize(Roles = "Admin")]
public class AutomationController : ControllerBase
{
    private readonly AutomationService _automation;

    public AutomationController(AutomationService automation)
    {
        _automation = automation;
    }

    [HttpGet("status")]
    public async Task<ActionResult<ApiResponse<AutomationStatusDto>>> GetStatus(CancellationToken cancellationToken)
    {
        var status = await _automation.GetStatusAsync(cancellationToken);
        return Ok(new ApiResponse<AutomationStatusDto> { Success = true, Message = "Automation status.", Data = status });
    }

    [HttpPost("events/{id:guid}/retry")]
    public async Task<ActionResult<ApiResponse<bool>>> Retry(Guid id, CancellationToken cancellationToken)
    {
        var response = await _automation.RetryAsync(id, cancellationToken);
        return response.Success ? Ok(response) : NotFound(response);
    }

    [HttpPost("test")]
    public async Task<ActionResult<ApiResponse<bool>>> SendTest(CancellationToken cancellationToken)
    {
        var response = await _automation.SendTestAsync(cancellationToken);
        return response.Success ? Ok(response) : BadRequest(response);
    }
}
