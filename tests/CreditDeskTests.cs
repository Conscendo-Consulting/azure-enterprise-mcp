using Credits;

public class CreditDeskTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private readonly Clock _clock = new();
    private readonly CreditDesk _desk;
    private readonly Proposal _request;

    public CreditDeskTests()
    {
        _desk = new(_clock, [new("42", "north", 1200, 2), new("43", "north", 800, 0)]);
        _request = _desk.Propose("north", "rep", "42", 800);
    }

    private Receipt Issue() => _desk.Issue("north", "rep", "42", _request.Id)!;
    private Proposal Approve() => _desk.Approve("north", "lead", "42", _request.Id, 800, 0);

    [Fact]
    public void RestartPreservesTheOriginalReceipt()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            Receipt Run()
            {
                using var file = new ProposalFile(path);
                var desk = new CreditDesk(_clock, [new("42", "north", 1200, 2)], file);
                var proposal = desk.Propose("north", "rep", "42", 800);
                if (proposal.Approval == null)
                    desk.Approve("north", "lead", "42", proposal.Id, 800, 0);
                return desk.Issue("north", "rep", "42", proposal.Id)!;
            }
            var first = Run();
            _clock.Now = _clock.Now.AddDays(1);
            Assert.Equal(first, Run());
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("south", 1200, 2)]
    [InlineData("north", 700, 2)]
    [InlineData("north", 1200, 0)]
    [InlineData("north", 1300, 2)]
    public void RestartRejectsChangedOrderWithoutReplacingTheSnapshot(string account, int fee, int days)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            Order original = new("42", "north", 1200, 2);
            Proposal pending;
            using (var file = new ProposalFile(path))
                pending = new CreditDesk(_clock, [original], file).Propose("north", "rep", "42", 800);

            using var reopened = new ProposalFile(path);
            Assert.Throws<InvalidDataException>(() => new CreditDesk(_clock, [new("42", account, fee, days)], reopened));
            Assert.Throws<InvalidDataException>(() => new CreditDesk(_clock, [], reopened));
            var recovered = new CreditDesk(_clock, [original], reopened);
            Assert.Equal(pending, recovered.Inspect("north", "42", pending.Id));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void LegacySnapshotCannotSilentlyInheritAnAccount()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            var legacy = new Dictionary<string, Proposal> { ["42"] = _request };
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(legacy));
            using var file = new ProposalFile(path);
            Assert.Throws<InvalidDataException>(() => new CreditDesk(_clock, [new("42", "north", 1200, 2)], file));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void FailedWriteLeavesThePreviousRevisionAvailable()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "test.ledger");
            using var file = new ProposalFile(path);
            var desk = new CreditDesk(_clock, [new("42", "north", 1200, 2)], file);
            var pending = desk.Propose("north", "rep", "42", 800);
            Directory.CreateDirectory(path + ".tmp");
            Assert.Throws<UnauthorizedAccessException>(() => desk.Approve("north", "lead", "42", pending.Id, 800, 0));
            Assert.Equal(pending, desk.Inspect("north", "42", pending.Id));
            Directory.Delete(path + ".tmp");
            Assert.Equal(1, desk.Approve("north", "lead", "42", pending.Id, 800, 0).Revision);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("south", "42", 800)]
    [InlineData("north", "42", 1201)]
    [InlineData("north", "42", 0)]
    [InlineData("north", "43", 800)]
    [InlineData("north", "42", 900)]
    public void RejectsIneligibleOrConflictingRequests(string account, string order, int cents) =>
        Assert.Throws<CreditDenied>(() => _desk.Propose(account, "rep", order, cents));

    [Fact]
    public void RequiresIndependentExactApproval()
    {
        Assert.Throws<CreditDenied>(() => Issue());
        Assert.Throws<CreditDenied>(() => _desk.Approve("north", "rep", "42", _request.Id, 800, 0));
        Assert.Throws<CreditDenied>(() => _desk.Approve("north", "lead", "42", _request.Id, 799, 0));
        Assert.Throws<CreditDenied>(() => _desk.Approve("north", "lead", "42", Guid.NewGuid(), 800, 0));
        Approve();
        Assert.Throws<CreditDenied>(() => _desk.Issue("north", "other", "42", _request.Id));
    }

    [Fact]
    public void ApprovalExpiresAtTheBoundary()
    {
        _clock.Now = Approve().Approval!.Expires;
        Assert.Throws<CreditDenied>(() => Approve());
        Assert.Throws<CreditDenied>(() => Issue());
        var current = _desk.Inspect("north", "42", _request.Id);
        _desk.Approve("north", "lead", "42", current.Id, 800, current.Revision);
        Assert.Equal("rep", Issue().Agent);
    }

    [Fact]
    public void EligibilityNamesTheLimitAndPolicyVersion()
    {
        var late = _desk.Check("north", "42");
        Assert.Equal((1200, CreditDesk.PolicyVersion), (late.MaxCreditCents, late.PolicyVersion));
        Assert.Equal(0, _desk.Check("north", "43").MaxCreditCents);
        Assert.Throws<CreditDenied>(() => _desk.Check("south", "42"));
    }

    [Fact]
    public void StatusFollowsTheApprovalAndReceipt()
    {
        Assert.Equal("awaiting approval", _desk.Describe(_request).Status);
        var approved = Approve();
        Assert.Equal("approved", _desk.Describe(approved).Status);
        _clock.Now = approved.Approval!.Expires;
        Assert.Equal("awaiting approval", _desk.Describe(approved).Status);
        _desk.Approve("north", "lead", "42", _request.Id, 800, approved.Revision);
        Issue();
        Assert.Equal("issued", _desk.Describe(_desk.Inspect("north", "42", _request.Id)).Status);
    }

    [Fact]
    public async Task ConcurrentRetriesReturnOneReceipt()
    {
        Assert.Equal(_request, _desk.Propose("north", "rep", "42", 800));
        Approve();
        var receipts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(() => _desk.Issue("north", "rep", "42", _request.Id))));
        _clock.Now = _clock.Now.AddDays(1);
        var confirmed = Assert.IsType<Receipt>(Issue());
        Assert.Contains(confirmed, receipts);
        Assert.All(receipts.OfType<Receipt>(), receipt => Assert.Equal(confirmed, receipt));
    }
}
