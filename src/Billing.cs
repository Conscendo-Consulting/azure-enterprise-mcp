namespace Credits;

/// <summary>The system that moves money. A call can succeed there and still fail here.</summary>
public interface IBilling
{
    /// <summary>Credits once per account and proposal. A timeout means the outcome is unknown.</summary>
    Receipt Apply(string account, Guid proposalId, string orderId, int cents, string agent);

    /// <summary>The receipt billing holds for a proposal, or null if it has none yet.</summary>
    Receipt? Find(string account, Guid proposalId);
}

/// <summary>Synthetic in-memory ledger. It forgets everything on restart.</summary>
public sealed class FakeBilling(TimeProvider clock, bool loseFirstReply = false) : IBilling
{
    private readonly Dictionary<(string Account, Guid Proposal), (string OrderId, int Cents, Receipt Receipt)> _ledger = [];
    private readonly Lock _gate = new();
    private bool _loseReply = loseFirstReply;

    public int Credits { get { lock (_gate) return _ledger.Count; } }

    public Receipt Apply(string account, Guid proposalId, string orderId, int cents, string agent)
    {
        lock (_gate)
        {
            if (!_ledger.TryGetValue((account, proposalId), out var entry))
                _ledger[(account, proposalId)] = entry = (orderId, cents, new(Guid.NewGuid(), agent, clock.GetUtcNow()));
            else if (entry.OrderId != orderId || entry.Cents != cents)
                throw new CreditDenied("Billing holds different terms for this proposal.");

            if (_loseReply)
            {
                _loseReply = false;
                throw new TimeoutException("Billing committed the credit and the reply was lost.");
            }
            return entry.Receipt;
        }
    }

    public Receipt? Find(string account, Guid proposalId)
    {
        lock (_gate)
            return _ledger.TryGetValue((account, proposalId), out var entry) ? entry.Receipt : null;
    }
}
