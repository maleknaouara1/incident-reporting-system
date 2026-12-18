using IncidentReporting.Application.AI.Quality;
using IncidentReporting.Application.Common.Interfaces.Repositories;
using IncidentReporting.Application.Common.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace IncidentReporting.API.Controllers;

[ApiController]
[Route("api/ai")]
[Authorize(Roles = "Admin")]
public class AiController : ControllerBase
{
    private readonly IAiDecisionLogRepository _decisions;

    public AiController(IAiDecisionLogRepository decisions)
    {
        _decisions = decisions;
    }

    // How often people keep the AI's triage, how often it falls back, suggestion feedback...
    [HttpGet("quality")]
    public async Task<ActionResult<ApiResponse<AiQualityReportDto>>> GetQuality([FromQuery] int days, CancellationToken cancellationToken)
    {
        var period = Math.Clamp(days <= 0 ? 30 : days, 1, 365);
        var report = await _decisions.GetQualityReportAsync(DateTime.UtcNow.AddDays(-period), cancellationToken);
        return Ok(new ApiResponse<AiQualityReportDto> { Success = true, Message = "AI quality report.", Data = report });
    }
}
