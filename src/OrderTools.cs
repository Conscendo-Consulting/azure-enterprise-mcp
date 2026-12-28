using System.ComponentModel;
using System.Security.Claims;
using ModelContextProtocol;
using ModelContextProtocol.Server;

namespace Credits;

[McpServerToolType]
public sealed class OrderTools(CreditDesk desk, IHttpContextAccessor context, ILogger<OrderTools> log)
{
    private ClaimsPrincipal Caller => context.HttpContext!.User;
    private Guid Agent => Guid.Parse(Caller.FindFirstValue("oid")!);

    [McpServerTool(Name = "lookup_order"), Description("Check an order's delivery date, shipping fee, days late, largest eligible credit in USD cents and policy version.")]
    public Eligibility Lookup(string orderId) =>
        Explain("lookup_order", () => desk.Check(Program.Account, orderId));

    [McpServerTool(Name = "propose_credit"), Description("Request a shipping credit in USD cents. A supervisor must approve separately. The reply's status says whether it is awaiting approval.")]
    public ProposalReply Propose(string orderId, int cents) => Explain("propose_credit", () =>
    {
        var proposal = desk.Propose(Program.Account, Agent.ToString(), orderId, cents);
        log.LogInformation("Proposal {ProposalId} for {Cents} cents returned to {Caller}", proposal.Id, proposal.Cents, Agent);
        return desk.Describe(proposal);
    });

    [McpServerTool(Name = "issue_credit"), Description("Issue the approved credit once or return its existing receipt. If the status is 'confirmation pending', do not say the credit failed or succeeded. Call again later with the same proposal.")]
    public IssueReply Issue(string orderId, Guid proposalId) => Explain("issue_credit", () =>
    {
        if (desk.Issue(Program.Account, Agent.ToString(), orderId, proposalId) is not { } receipt)
        {
            log.LogWarning("Confirmation pending for proposal {ProposalId} requested by {Caller}", proposalId, Agent);
            return new IssueReply(proposalId, "confirmation pending", null, null, null);
        }
        log.LogInformation("Receipt {ReceiptId} for proposal {ProposalId} returned to {Caller}", receipt.Id, proposalId, Agent);
        return new IssueReply(proposalId, "issued", receipt.Id, receipt.Agent, receipt.Issued);
    }, proposalId);

    // The SDK hides exception text from clients. A refusal reason is fixed text written for the caller.
    private T Explain<T>(string tool, Func<T> action, Guid? proposalId = null)
    {
        try
        {
            return action();
        }
        catch (CreditDenied denied)
        {
            if (proposalId is Guid id)
                log.LogWarning("Refused {Tool} for proposal {ProposalId} by {Caller}: {Reason}", tool, id, Agent, denied.Message);
            else
                log.LogWarning("Refused {Tool} for {Caller}: {Reason}", tool, Agent, denied.Message);
            throw new McpException(denied.Message);
        }
    }
}
