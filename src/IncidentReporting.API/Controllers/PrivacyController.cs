using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Application.Common.Models;
using IncidentReporting.Application.Privacy;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace IncidentReporting.API.Controllers;

public class EraseUserRequest
{
    // The account's email, typed again to confirm
    public string ConfirmEmail { get; set; } = string.Empty;
}

[ApiController]
[Route("api/privacy")]
[Authorize]
public class PrivacyController : ControllerBase
{
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly IPrivacyService _privacy;
    private readonly ICurrentUserService _currentUser;

    public PrivacyController(IPrivacyService privacy, ICurrentUserService currentUser)
    {
        _privacy = privacy;
        _currentUser = currentUser;
    }

    // Anyone can download what the application holds about them
    [HttpGet("me/export")]
    public Task<IActionResult> ExportMine(CancellationToken cancellationToken) => Export(_currentUser.UserId, cancellationToken);

    [HttpGet("users/{id:guid}/export")]
    [Authorize(Roles = "Admin")]
    public Task<IActionResult> ExportUser(Guid id, CancellationToken cancellationToken) => Export(id, cancellationToken);

    [HttpPost("users/{id:guid}/erase")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ApiResponse<ErasureResult>>> Erase(Guid id, EraseUserRequest request, CancellationToken cancellationToken)
    {
        var response = await _privacy.EraseAsync(id, request.ConfirmEmail, _currentUser.UserId, cancellationToken);
        return response.Success ? Ok(response) : response.Message == "User not found." ? NotFound(response) : BadRequest(response);
    }

    // What the retention policy would mask now, without touching anything
    [HttpGet("retention")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ApiResponse<RetentionReport>>> Retention([FromQuery, Range(1, 240)] int? months, CancellationToken cancellationToken) =>
        Ok(new ApiResponse<RetentionReport> { Success = true, Message = "Done.", Data = await _privacy.PreviewRetentionAsync(months, cancellationToken) });

    private async Task<IActionResult> Export(Guid userId, CancellationToken cancellationToken)
    {
        var export = await _privacy.ExportAsync(userId, cancellationToken);
        if (export is null)
            return NotFound(new ApiResponse<object> { Success = false, Message = "User not found." });

        Response.Headers.CacheControl = "no-store";
        return File(JsonSerializer.SerializeToUtf8Bytes(export, ExportJson), "application/json", "personal-data.json");
    }
}
