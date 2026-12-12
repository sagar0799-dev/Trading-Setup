using Microsoft.AspNetCore.SignalR;

namespace ATOS.Infrastructure.SignalR;

public class TradingHub : Hub
{
    public async Task JoinDashboard()
    {
        await Groups.AddToGroupAsync(Context.ConnectionId, "atos-terminal");
    }
}
