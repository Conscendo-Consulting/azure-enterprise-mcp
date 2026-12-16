using System.ComponentModel;
using System.Security.Claims;
using ModelContextProtocol.Server;

namespace Credits;

[McpServerToolType]
public sealed class OrderTools(CreditDesk desk, IHttpContextAccessor context)
{
    private ClaimsPrincipal Caller => context.HttpContext!.User;
    private string Agent => Guid.Parse(Caller.FindFirstValue("oid")!).ToString();

    [McpServerTool(Name = "lookup_order"), Description("Read shipping cost in USD cents and days late.")]
    public Order Lookup(string orderId) => desk.Lookup(Program.Account, orderId);

    [McpServerTool(Name = "propose_credit"), Description("Request a shipping credit in USD cents. A supervisor must approve separately.")]
    public Proposal Propose(string orderId, int cents) =>
        desk.Propose(Program.Account, Agent, orderId, cents);

    [McpServerTool(Name = "issue_credit"), Description("Issue the approved credit once or return its existing receipt.")]
    public Receipt Issue(string orderId, Guid proposalId) =>
        desk.Issue(Program.Account, Agent, orderId, proposalId);
}
