using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Insights;
using IncidentReporting.Application.Insights.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace IncidentReporting.API.Controllers;

[ApiController]
[Route("api/insights")]
[Authorize(Roles = "Admin,Engineer")]
public class InsightsController : ControllerBase
{
    private readonly InsightsService _insights;
    private readonly ExternalSignalService _signals;

    public InsightsController(InsightsService insights, ExternalSignalService signals)
    {
        _insights = insights;
        _signals = signals;
    }

    [HttpGet("trends")]
    public async Task<ActionResult<ApiResponse<TrendsDto>>> GetTrends([FromQuery] int days, CancellationToken cancellationToken)
    {
        var trends = await _insights.GetTrendsAsync(days, cancellationToken);
        return Ok(new ApiResponse<TrendsDto> { Success = true, Message = "Trends computed.", Data = trends });
    }

    // Provider outages and exploited vulnerabilities pushed by n8n
    [HttpGet("watch")]
    public async Task<ActionResult<ApiResponse<WatchDto>>> GetWatch(CancellationToken cancellationToken)
    {
        var watch = await _signals.GetWatchAsync(cancellationToken);
        return Ok(new ApiResponse<WatchDto> { Success = true, Message = "Watch list.", Data = watch });
    }
}
