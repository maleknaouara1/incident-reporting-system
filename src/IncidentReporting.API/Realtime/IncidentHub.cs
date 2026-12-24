using IncidentReporting.Application.Common.Interfaces;
using IncidentReporting.Domain.Enums;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;

namespace IncidentReporting.API.Realtime;

// Server-to-browser only: clients cannot call anything
[Authorize]
public class IncidentHub : Hub
{
    // Under /api so the reverse proxy forwards it like the rest
    public const string Path = "/api/hubs/incidents";
    public const string IncidentChanged = "incidentChanged";
    public const string StaffGroup = "staff";

    public static string UserGroup(string userId) => $"user:{userId}";

    public override async Task OnConnectedAsync()
    {
        var role = Context.User?.FindFirstValue(ClaimTypes.Role);
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);

        // Staff hear about every incident, Reporters only about their own (one group each: no duplicates)
        if (role is nameof(UserRole.Admin) or nameof(UserRole.Engineer))
            await Groups.AddToGroupAsync(Context.ConnectionId, StaffGroup);
        else if (userId is not null)
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(userId));

        await base.OnConnectedAsync();
    }
}

public class SignalRIncidentNotifier : IIncidentChangeNotifier
{
    private readonly IHubContext<IncidentHub> _hub;

    public SignalRIncidentNotifier(IHubContext<IncidentHub> hub)
    {
        _hub = hub;
    }

    public async Task IncidentsChangedAsync(IReadOnlyCollection<IncidentChange> changes, CancellationToken cancellationToken = default)
    {
        foreach (var change in changes)
        {
            await _hub.Clients
                .Groups(IncidentHub.StaffGroup, IncidentHub.UserGroup(change.CreatedByUserId.ToString()))
                .SendAsync(IncidentHub.IncidentChanged, new { id = change.IncidentId, isNew = change.IsNew }, cancellationToken);
        }
    }
}
