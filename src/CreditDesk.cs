namespace Credits;

public sealed record Order(string Id, string Account, int ShippingCents, int DaysLate);
public sealed record Approval(string Supervisor, DateTimeOffset Expires);
public sealed record Receipt(Guid Id, string Agent, DateTimeOffset Issued);
public sealed record Proposal(Guid Id, string OrderId, int Cents, string RequestedBy,
    Approval? Approval = null, Receipt? Receipt = null);

public sealed class CreditDenied(string reason) : Exception(reason);

/// <summary>One process owns the synthetic order book. All transitions share one lock.</summary>
public sealed class CreditDesk(TimeProvider clock, IEnumerable<Order> orders)
{
    private readonly Dictionary<string, Order> _orders = orders.ToDictionary(o => o.Id);
    private readonly Dictionary<string, Proposal> _proposals = [];
    private readonly Lock _gate = new();

    public Order Lookup(string account, string orderId) =>
        _orders.TryGetValue(orderId, out var order) && order.Account == account
            ? order : throw new CreditDenied("Order unavailable.");

    public Proposal Propose(string account, string agent, string orderId, int cents)
    {
        var order = Lookup(account, orderId);
        if (order.DaysLate < 1 || cents <= 0 || cents > order.ShippingCents)
            throw new CreditDenied("Credit exceeds the eligible shipping charge.");

        lock (_gate)
        {
            if (_proposals.TryGetValue(orderId, out var current))
                return current.RequestedBy == agent && current.Cents == cents
                    ? current : throw new CreditDenied("A different proposal already exists.");

            return _proposals[orderId] = new(Guid.NewGuid(), orderId, cents, agent);
        }
    }

    public Proposal Approve(string account, string supervisor, string orderId, Guid id, int cents)
    {
        lock (_gate)
        {
            var proposal = Find(account, orderId, id);
            if (proposal.Cents != cents || proposal.RequestedBy == supervisor || proposal.Receipt != null)
                throw new CreditDenied("Approval rejected.");

            var now = clock.GetUtcNow();
            if (proposal.Approval?.Expires > now)
                return proposal;

            return _proposals[orderId] = proposal with { Approval = new(supervisor, now.AddMinutes(5)) };
        }
    }

    public Receipt Issue(string account, string agent, string orderId, Guid id)
    {
        lock (_gate)
        {
            var proposal = Find(account, orderId, id);
            if (proposal.RequestedBy != agent)
                throw new CreditDenied("Requester mismatch.");

            // A retry must recover the original outcome even after approval expires.
            if (proposal.Receipt is { } previous)
                return previous;

            var now = clock.GetUtcNow();
            if (proposal.Approval is null || proposal.Approval.Expires <= now)
                throw new CreditDenied("Independent approval required.");

            var receipt = new Receipt(Guid.NewGuid(), agent, now);
            _proposals[orderId] = proposal with { Receipt = receipt };
            return receipt;
        }
    }

    private Proposal Find(string account, string orderId, Guid id)
    {
        Lookup(account, orderId);
        return _proposals.TryGetValue(orderId, out var proposal) && proposal.Id == id
            ? proposal : throw new CreditDenied("Proposal unavailable.");
    }
}
