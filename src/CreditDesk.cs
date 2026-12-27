namespace Credits;

public sealed record Order(string Id, string Account, int ShippingCents, int DaysLate, DateOnly? Delivered = null);
public sealed record Approval(string Supervisor, DateTimeOffset Expires);
public sealed record Receipt(Guid Id, string Agent, DateTimeOffset Issued);
public sealed record Proposal(Guid Id, string OrderId, int Cents, string RequestedBy,
    int Revision = 0, Approval? Approval = null, Receipt? Receipt = null, DateTimeOffset? Submitted = null);

/// <summary>What an order can be credited, and under which version of the rule.</summary>
public sealed record Eligibility(string Id, int ShippingCents, int DaysLate, int MaxCreditCents, string PolicyVersion, DateOnly? DeliveryDate);
/// <summary>A proposal as the agent sees it. Status is worked out on each reply and never stored.</summary>
public sealed record ProposalReply(Guid Id, string OrderId, int Cents, string RequestedBy,
    int Revision, Approval? Approval, Receipt? Receipt, string Status);
/// <summary>The outcome of an issue request. The receipt fields are null while confirmation is pending.</summary>
public sealed record IssueReply(Guid ProposalId, string Status, Guid? Id, string? Agent, DateTimeOffset? Issued);

public sealed class CreditDenied(string reason) : Exception(reason);

/// <summary>One process owns the synthetic order book. All transitions share one lock.</summary>
public sealed class CreditDesk
{
    /// <summary>Change this whenever the eligibility rule changes.</summary>
    public const string PolicyVersion = "late-shipping-1";

    private readonly Dictionary<string, Order> _orders;
    private readonly TimeProvider _clock;
    private readonly ProposalFile? _snapshot;
    private readonly IBilling _billing;
    private Dictionary<string, Proposal> _proposals;
    private readonly Lock _gate = new();

    public CreditDesk(TimeProvider clock, IEnumerable<Order> orders, ProposalFile? snapshot = null, IBilling? billing = null)
    {
        _clock = clock;
        _billing = billing ?? new FakeBilling(clock);
        _orders = orders.ToDictionary(o => o.Id);
        _snapshot = snapshot;
        _proposals = snapshot?.Load(_orders) ?? [];
    }

    public Order Lookup(string account, string orderId) =>
        !string.IsNullOrWhiteSpace(orderId) && _orders.TryGetValue(orderId, out var order) && order.Account == account
            ? order : throw new CreditDenied("Order unavailable.");

    public Eligibility Check(string account, string orderId)
    {
        var order = Lookup(account, orderId);
        return new(order.Id, order.ShippingCents, order.DaysLate, MaxCredit(order), PolicyVersion, order.Delivered);
    }

    // A late shipment can be credited up to its shipping fee.
    private static int MaxCredit(Order order) => order.DaysLate < 1 ? 0 : order.ShippingCents;

    public ProposalReply Describe(Proposal proposal) => new(proposal.Id, proposal.OrderId, proposal.Cents,
        proposal.RequestedBy, proposal.Revision, proposal.Approval, proposal.Receipt,
        proposal.Receipt is not null ? "issued"
            : proposal.Submitted is not null ? "confirmation pending"
            : proposal.Approval?.Expires > _clock.GetUtcNow() ? "approved"
            : "awaiting approval");

    public Proposal Propose(string account, string agent, string orderId, int cents)
    {
        var order = Lookup(account, orderId);
        if (cents <= 0 || cents > MaxCredit(order))
            throw new CreditDenied("Credit exceeds the eligible shipping charge.");

        lock (_gate)
        {
            if (_proposals.TryGetValue(orderId, out var current))
                return current.RequestedBy == agent && current.Cents == cents
                    ? current : throw new CreditDenied("A different proposal already exists.");

            return Commit(new(Guid.NewGuid(), orderId, cents, agent));
        }
    }

    public Proposal Inspect(string account, string orderId, Guid id)
    {
        lock (_gate)
            return Find(account, orderId, id);
    }

    public Proposal Approve(string account, string supervisor, string orderId, Guid id, int cents, int revision)
    {
        lock (_gate)
        {
            var proposal = Find(account, orderId, id);
            if (proposal.Cents != cents || proposal.RequestedBy == supervisor || proposal.Receipt != null || proposal.Submitted != null)
                throw new CreditDenied("Approval rejected.");

            var now = _clock.GetUtcNow();
            // A delayed delivery must never turn an expired decision into fresh consent.
            if (proposal.Revision != revision || proposal.Approval?.Expires > now)
                throw new CreditDenied("Refresh the proposal before approving.");

            return Commit(proposal with
            {
                Revision = checked(revision + 1),
                Approval = new(supervisor, now.AddMinutes(5))
            });
        }
    }

    /// <summary>Returns the receipt, or null while billing has not confirmed the credit.</summary>
    public Receipt? Issue(string account, string agent, string orderId, Guid id)
    {
        Proposal proposal;
        bool submittedBefore;
        lock (_gate)
        {
            proposal = Find(account, orderId, id);
            if (proposal.RequestedBy != agent)
                throw new CreditDenied("Requester mismatch.");

            // A retry must recover the original outcome even after approval expires.
            if (proposal.Receipt is { } previous)
                return previous;

            submittedBefore = proposal.Submitted is not null;
            if (!submittedBefore)
            {
                var now = _clock.GetUtcNow();
                if (proposal.Approval is null || proposal.Approval.Expires <= now)
                    throw new CreditDenied("Independent approval required.");

                // Record the attempt before calling billing, so no later path can pay again.
                Commit(proposal with { Submitted = now });
            }
        }

        // No lock is held while billing is called.
        Receipt? receipt;
        try
        {
            receipt = submittedBefore
                ? _billing.Find(account, id)
                : _billing.Apply(account, id, orderId, proposal.Cents, agent);
        }
        catch (Exception error) when (error is TimeoutException or HttpRequestException)
        {
            return null;
        }
        if (receipt is null)
            return null;

        lock (_gate)
        {
            var current = Find(account, orderId, id);
            if (current.Receipt is { } recorded)
                return recorded;

            Commit(current with { Receipt = receipt });
            return receipt;
        }
    }

    private Proposal Commit(Proposal proposal)
    {
        // Publish the new state only after persistence succeeds.
        var next = new Dictionary<string, Proposal>(_proposals) { [proposal.OrderId] = proposal };
        _snapshot?.Save(next, _orders);
        _proposals = next;
        return proposal;
    }

    private Proposal Find(string account, string orderId, Guid id)
    {
        Lookup(account, orderId);
        return _proposals.TryGetValue(orderId, out var proposal) && proposal.Id == id
            ? proposal : throw new CreditDenied("Proposal unavailable.");
    }
}
