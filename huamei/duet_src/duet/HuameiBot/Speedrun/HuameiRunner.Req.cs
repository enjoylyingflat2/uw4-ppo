using Uw4.Data;

namespace Uw4.Bot.Speedrun;

// claude line: guild requests as money. Overseas delivery requests pay D x (...) (GuildRequestRules.Reward), e.g.
// East Asia -> North Sea goods ~575k. HM_REQ=1: at every guild port with no active request, accept the best of
// kinds HM_REQ_KINDS (default 0,7 = document / treasure, which complete just by entering the target guild).
public sealed partial class HuameiRunner
{
    private static readonly int ReqOn = EnvInt("HM_REQ", 0);
    private static readonly string ReqKinds = Environment.GetEnvironmentVariable("HM_REQ_KINDS") ?? "0,7";
    private string _reqLast = "";

    private void ReqHousekeeping(int town, List<PortOrder> orders)
    {
        if (ReqOn != 1) return;
        ReqWatch();
        if (!R.Requests.HasActive && HasFacility(town, FGuild))
            orders.Add(NewOrder(town, OrderKind.AcceptRequest, $"req:{ReqKinds} accept"));
    }

    private void ReqWatch()
    {
        if (ReqOn != 1 || _inTitle) return;
        var a = R.Requests.Active;
        string now = R.Requests.HasActive ? $"k{a.Kind} issuer T{a.IssuerTownId} target T{a.TargetTownId} item {a.ItemId} c{a.CommodityId}x{a.Crates} reward {R.Requests.Reward(a):N0} achieved={R.Requests.Achieved}" : "none";
        if (now != _reqLast)
        {
            Note($"[REQ-STATE] d{_bs.ElapsedDays} gold {_bs.Gold:N0} active: {now}");
            _reqLast = now;
        }
    }
}
