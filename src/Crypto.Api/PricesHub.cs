using Microsoft.AspNetCore.SignalR;

namespace Crypto.Api;

public class PricesHub(PriceStore store) : Hub
{
    public override async Task OnConnectedAsync()
    {
        if (store.Latest.Length > 0)
            await Clients.Caller.SendAsync("prices", store.Latest);
        await base.OnConnectedAsync();
    }
}
