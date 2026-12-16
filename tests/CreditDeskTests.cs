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

    private Receipt Issue() => _desk.Issue("north", "rep", "42", _request.Id);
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
                return desk.Issue("north", "rep", "42", proposal.Id);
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
    public async Task ConcurrentRetriesReturnOneReceipt()
    {
        Assert.Equal(_request, _desk.Propose("north", "rep", "42", 800));
        Approve();
        var receipts = await Task.WhenAll(Enumerable.Range(0, 32).Select(_ => Task.Run(Issue)));
        _clock.Now = _clock.Now.AddDays(1);
        Assert.All(receipts, receipt => Assert.Equal(Issue(), receipt));
    }
}
