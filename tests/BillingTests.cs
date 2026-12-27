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
}
