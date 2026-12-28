using Credits;

public class BillingTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Billing that is unreachable before it can commit anything.</summary>
    private sealed class Unreachable : IBilling
    {
        public int Attempts { get; private set; }
        public Receipt Apply(string account, Guid proposalId, string orderId, int cents, string agent)
        {
            Attempts++;
            throw new HttpRequestException("No route to billing.");
        }
        public Receipt? Find(string account, Guid proposalId) => null;
    }

    private readonly Clock _clock = new();

    private (CreditDesk Desk, Proposal Request) Approved(IBilling billing, ProposalFile? file = null)
    {
        var desk = new CreditDesk(_clock, [new("42", "north", 1200, 2)], file, billing);
        var request = desk.Propose("north", "rep", "42", 800);
        desk.Approve("north", "lead", "42", request.Id, 800, 0);
        return (desk, request);
    }

    [Fact]
    public void ALostReplyIsPendingAndThenReconciledToOneCredit()
    {
        var billing = new FakeBilling(_clock, loseFirstReply: true);
        var (desk, request) = Approved(billing);

        Assert.Null(desk.Issue("north", "rep", "42", request.Id));
        Assert.Equal("confirmation pending", desk.Describe(desk.Propose("north", "rep", "42", 800)).Status);

        // The approval has expired by the time anyone asks again. The credit already happened.
        _clock.Now = _clock.Now.AddHours(1);
        var receipt = desk.Issue("north", "rep", "42", request.Id);
        Assert.NotNull(receipt);
        Assert.Equal(receipt, desk.Issue("north", "rep", "42", request.Id));
        Assert.Equal(1, billing.Credits);
        Assert.Equal("issued", desk.Describe(desk.Inspect("north", "42", request.Id)).Status);
    }

    [Fact]
    public void AnUnknownOutcomeIsNeverPaidAgain()
    {
        var billing = new Unreachable();
        var (desk, request) = Approved(billing);

        Assert.Null(desk.Issue("north", "rep", "42", request.Id));
        _clock.Now = _clock.Now.AddHours(1);
        Assert.Null(desk.Issue("north", "rep", "42", request.Id));
        Assert.Equal(1, billing.Attempts);
        Assert.Throws<CreditDenied>(() => desk.Approve("north", "lead", "42", request.Id, 800, 1));
    }

    [Fact]
    public void ARestartKeepsThePendingAttempt()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            var billing = new FakeBilling(_clock, loseFirstReply: true);
            Guid id;
            using (var file = new ProposalFile(path))
            {
                var (desk, request) = Approved(billing, file);
                id = request.Id;
                Assert.Null(desk.Issue("north", "rep", "42", id));
            }
            using var reopened = new ProposalFile(path);
            var restarted = new CreditDesk(_clock, [new("42", "north", 1200, 2)], reopened, billing);
            Assert.NotNull(restarted.Issue("north", "rep", "42", id));
            Assert.Equal(1, billing.Credits);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void BillingRefusesDifferentTermsUnderOneProposal()
    {
        var billing = new FakeBilling(_clock);
        var id = Guid.NewGuid();
        var first = billing.Apply("north", id, "42", 800, "rep");
        Assert.Equal(first, billing.Apply("north", id, "42", 800, "rep"));
        Assert.Throws<CreditDenied>(() => billing.Apply("north", id, "42", 900, "rep"));
    }

    [Fact]
    public void LookupReturnsTheDeliveryDateAndAnOlderSnapshotStillLoads()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            using (var file = new ProposalFile(path))
                new CreditDesk(_clock, [new("42", "north", 1200, 2)], file).Propose("north", "rep", "42", 800);
            using var reopened = new ProposalFile(path);
            var delivered = new DateOnly(2026, 12, 1);
            var desk = new CreditDesk(_clock, [new("42", "north", 1200, 2, delivered)], reopened);
            Assert.Equal(delivered, desk.Check("north", "42").DeliveryDate);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class PausedBilling(TimeProvider clock) : IBilling
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly FakeBilling _inner = new(clock);
        public int Attempts { get; private set; }

        public Receipt Apply(string account, Guid proposalId, string orderId, int cents, string agent)
        {
            Attempts++;
            Started.TrySetResult();
            Resume.Task.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            return _inner.Apply(account, proposalId, orderId, cents, agent);
        }

        public Receipt? Find(string account, Guid proposalId) => _inner.Find(account, proposalId);
    }

    [Fact]
    public async Task InFlightRetryIsPendingUntilBillingConfirms()
    {
        var billing = new PausedBilling(_clock);
        var (desk, request) = Approved(billing);
        Receipt? Issue() => desk.Issue("north", "rep", "42", request.Id);
        var first = Task.Run(Issue);
        try
        {
            await billing.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Null(Issue());
            Assert.Equal("confirmation pending", desk.Describe(desk.Inspect("north", "42", request.Id)).Status);
        }
        finally
        {
            billing.Resume.TrySetResult();
        }
        var receipt = await first;
        Assert.NotNull(receipt);
        Assert.Equal(receipt, Issue());
        Assert.Equal(1, billing.Attempts);
    }

    [Fact]
    public void RestartWithEmptyBillingNeverResubmitsAnExpiredAttempt()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "pending.ledger");
            Guid id;
            using (var file = new ProposalFile(path))
            {
                var (desk, request) = Approved(new FakeBilling(_clock, loseFirstReply: true), file);
                id = request.Id;
                Assert.Null(desk.Issue("north", "rep", "42", id));
            }
            _clock.Now = _clock.Now.AddDays(1);
            using var reopened = new ProposalFile(path);
            var billing = new FakeBilling(_clock);
            var restarted = new CreditDesk(_clock, [new("42", "north", 1200, 2)], reopened, billing);
            Assert.Null(restarted.Issue("north", "rep", "42", id));
            var pending = restarted.Inspect("north", "42", id);
            Assert.Equal("confirmation pending", restarted.Describe(pending).Status);
            Assert.Throws<CreditDenied>(() => restarted.Approve("north", "lead", "42", id, 800, pending.Revision));
            Assert.Equal(0, billing.Credits);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void RestartRejectsChangedKnownDeliveryDate()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var file = new ProposalFile(Path.Combine(directory.FullName, "dated.ledger"));
            var order = new Order("42", "north", 1200, 2, new DateOnly(2026, 12, 1));
            new CreditDesk(_clock, [order], file).Propose("north", "rep", "42", 800);
            var changed = order with { Delivered = new DateOnly(2026, 12, 2) };
            Assert.Throws<InvalidDataException>(() => new CreditDesk(_clock, [changed], file));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
