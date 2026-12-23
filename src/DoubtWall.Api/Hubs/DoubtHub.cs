using Microsoft.AspNetCore.SignalR;

namespace DoubtWall.Api.Hubs;

public class DoubtHub : Hub
{
    public Task JoinSession(int sessionId)
        => Groups.AddToGroupAsync(Context.ConnectionId, $"session-{sessionId}");

    public Task LeaveSession(int sessionId)
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, $"session-{sessionId}");

    public Task JoinDashboard()
        => Groups.AddToGroupAsync(Context.ConnectionId, "dashboard");

    public Task LeaveDashboard()
        => Groups.RemoveFromGroupAsync(Context.ConnectionId, "dashboard");
}
