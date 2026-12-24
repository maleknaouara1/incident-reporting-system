using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Regulatory;
using IncidentReporting.Application.Regulatory.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace IncidentReporting.API.Controllers;

// NIS2 follow-up (staff). Deadlines and proofs only: nothing is sent to an authority from here.
[ApiController]
[Authorize(Roles = "Admin,Engineer")]
public class RegulatoryController : ControllerBase
{
    private readonly RegulatoryService _regulatory;

    public RegulatoryController(RegulatoryService regulatory)
    {
        _regulatory = regulatory;
    }

    [HttpGet("api/regulatory/open")]
    public async Task<ActionResult<ApiResponse<List<RegulatoryCaseDto>>>> GetOpen(CancellationToken cancellationToken) =>
        Ok(new ApiResponse<List<RegulatoryCaseDto>> { Success = true, Message = "Done.", Data = await _regulatory.GetOpenAsync(cancellationToken) });

    [HttpGet("api/incidents/{id:guid}/regulatory")]
    public async Task<ActionResult<ApiResponse<RegulatoryCaseDto>>> Get(Guid id, CancellationToken cancellationToken) =>
        Result(await _regulatory.GetAsync(id, cancellationToken));

    [HttpPost("api/incidents/{id:guid}/regulatory")]
    public async Task<ActionResult<ApiResponse<RegulatoryCaseDto>>> Declare(Guid id, DeclareRegulatoryCaseRequest request, CancellationToken cancellationToken) =>
        Result(await _regulatory.DeclareAsync(id, request, cancellationToken));

    [HttpPost("api/incidents/{id:guid}/regulatory/steps")]
    public async Task<ActionResult<ApiResponse<RegulatoryCaseDto>>> RecordStep(Guid id, RecordRegulatoryStepRequest request, CancellationToken cancellationToken) =>
        Result(await _regulatory.RecordStepAsync(id, request, cancellationToken));

    // Dropping a legal follow-up is an Admin decision
    [HttpPost("api/incidents/{id:guid}/regulatory/withdraw")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ApiResponse<RegulatoryCaseDto>>> Withdraw(Guid id, WithdrawRegulatoryCaseRequest request, CancellationToken cancellationToken) =>
        Result(await _regulatory.WithdrawAsync(id, request, cancellationToken));

    private ActionResult<ApiResponse<RegulatoryCaseDto>> Result(ApiResponse<RegulatoryCaseDto> response) =>
        response.Success ? Ok(response) : response.Message == "Incident not found." ? NotFound(response) : BadRequest(response);
}
