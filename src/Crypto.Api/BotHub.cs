using Microsoft.AspNetCore.SignalR;

namespace Crypto.Api;

public class BotHub(BotRunner runner) : Hub
{
    public override async Task OnConnectedAsync()
    {
        await Clients.Caller.SendAsync("status", runner.Status());
        await base.OnConnectedAsync();
    }
}
