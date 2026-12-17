namespace Crypto.Api;

public class PriceStore
{
    private volatile PriceSnapshot[] _latest = [];
    public PriceSnapshot[] Latest => _latest;
    public void Set(PriceSnapshot[] snapshot) => _latest = snapshot;
}
