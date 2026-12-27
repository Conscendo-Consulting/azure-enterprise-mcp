using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Credits;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

public class TransportTests
{
    private readonly List<string> _log = [];

    private WebApplicationFactory<Program> CreateHost(string tenant = "22222222-2222-2222-2222-222222222222") =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("TenantId", tenant);
            builder.UseSetting("Audience", "33333333-3333-3333-3333-333333333333");
            builder.ConfigureTestServices(services => services.AddLogging(logging => logging.AddProvider(new CapturedLog(_log))));
            builder.ConfigureTestServices(services => services.AddAuthentication("Fixture")
                .AddScheme<AuthenticationSchemeOptions, FixtureIdentity>("Fixture", _ => { }));
        });

    [Theory]
    [InlineData("")]
    [InlineData("contoso.example")]
    public void MissingIdentitySettingsStopStartup(string tenant)
    {
        using var host = CreateHost(tenant);
        var error = Assert.ThrowsAny<Exception>(() => host.CreateClient());
        Assert.Contains("TenantId", error.ToString());
    }

    [Fact]
    public async Task AgentPermissionCannotApprove()
    {
        await using var host = CreateHost();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Test-Role", "Supervisor");
        client.DefaultRequestHeaders.Add("Test-Scope", "Orders.Access");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/proposals/ORD-42/{Guid.NewGuid()}")).StatusCode);
        var review = new Review("ORD-42", Guid.NewGuid(), 800, 0);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/approvals", review)).StatusCode);
    }

    [Theory]
    [InlineData("Other", "11111111-1111-1111-1111-111111111111")]
    [InlineData("Orders.Approve", "invalid")]
    [InlineData("missing", "11111111-1111-1111-1111-111111111111")]
    public async Task InvalidClaimsPreventReview(string scope, string id)
    {
        await using var host = CreateHost();
        using var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("Test-Role", "Supervisor");
        client.DefaultRequestHeaders.Add("Test-Scope", scope);
        client.DefaultRequestHeaders.Add("Test-Id", id);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/proposals/ORD-42/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task AgentCannotApproveItsOwnToolCall()
    {
        await using var host = CreateHost();
        using var agent = host.CreateClient();
        using var supervisor = host.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await agent.PostAsync("/mcp", null)).StatusCode);
        agent.DefaultRequestHeaders.Add("Test-Role", "Representative");
        supervisor.DefaultRequestHeaders.Add("Test-Role", "Supervisor");
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.PostAsync("/mcp", null)).StatusCode);

        var transport = new HttpClientTransport(new() { Endpoint = new("http://localhost/mcp") }, agent);
        await using var client = await McpClient.CreateAsync(transport);
        var tools = await client.ListToolsAsync();
        Assert.Equal(["issue_credit", "lookup_order", "propose_credit"], tools.Select(t => t.Name).Order());

        var checkedOrder = await client.CallToolAsync("lookup_order",
            new Dictionary<string, object?> { ["orderId"] = "ORD-42" });
        var eligibility = JsonSerializer.Deserialize<Eligibility>(
            Assert.IsType<TextContentBlock>(checkedOrder.Content.Single()).Text, JsonSerializerOptions.Web)!;
        Assert.Equal((1200, CreditDesk.PolicyVersion), (eligibility.MaxCreditCents, eligibility.PolicyVersion));

        var result = await client.CallToolAsync("propose_credit",
            new Dictionary<string, object?> { ["orderId"] = "ORD-42", ["cents"] = 800 });
        var text = Assert.IsType<TextContentBlock>(result.Content.Single()).Text;
        var proposal = JsonSerializer.Deserialize<Proposal>(text, JsonSerializerOptions.Web)!;
        Assert.Equal("awaiting approval",
            JsonSerializer.Deserialize<ProposalReply>(text, JsonSerializerOptions.Web)!.Status);
        var conflict = await client.CallToolAsync("propose_credit",
            new Dictionary<string, object?> { ["orderId"] = "ORD-42", ["cents"] = 900 });
        Assert.True(conflict.IsError);
        Assert.Contains("A different proposal already exists.", Assert.IsType<TextContentBlock>(conflict.Content.Single()).Text);
        var path = $"/proposals/{proposal.OrderId}/{proposal.Id}";
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.GetAsync(path)).StatusCode);
        var summary = await supervisor.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(1200, summary.GetProperty("order").GetProperty("shippingCents").GetInt32());
        var pending = summary.GetProperty("proposal").Deserialize<Proposal>(JsonSerializerOptions.Web)!;
        Assert.Equal(proposal, pending);
        var review = new Review(pending.OrderId, pending.Id, pending.Cents, pending.Revision);
        using var dual = host.CreateClient();
        dual.DefaultRequestHeaders.Add("Test-Role", "Representative,Supervisor");
        dual.DefaultRequestHeaders.Add("Test-Id", proposal.RequestedBy);
        Assert.Equal(HttpStatusCode.Conflict, (await dual.PostAsJsonAsync("/approvals", review)).StatusCode);
        var missingRevision = new { pending.OrderId, ProposalId = pending.Id, pending.Cents };
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.PostAsJsonAsync("/approvals", missingRevision)).StatusCode);
        var missingOrder = review with { OrderId = null! };
        Assert.Equal(HttpStatusCode.BadRequest, (await supervisor.PostAsJsonAsync("/approvals", missingOrder)).StatusCode);
        var arguments = new Dictionary<string, object?> { ["orderId"] = proposal.OrderId, ["proposalId"] = proposal.Id };
        var early = await client.CallToolAsync("issue_credit", arguments);
        Assert.True(early.IsError);
        Assert.Contains("Independent approval required.", Assert.IsType<TextContentBlock>(early.Content.Single()).Text);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync("/approvals", review)).StatusCode);
        (await supervisor.PostAsJsonAsync("/approvals", review)).EnsureSuccessStatusCode();
        var issued = await client.CallToolAsync("issue_credit", arguments);
        Assert.False(issued.IsError == true);
        var receipt = JsonSerializer.Deserialize<Receipt>(
            Assert.IsType<TextContentBlock>(issued.Content.Single()).Text, JsonSerializerOptions.Web)!;
        // The receipt keeps its old fields, so a client that reads only those still works.
        Assert.Contains("\"status\":\"issued\"", Assert.IsType<TextContentBlock>(issued.Content.Single()).Text);

        string[] audit;
        lock (_log)
            audit = _log.ToArray();
        var agentId = Guid.Empty.ToString();
        var supervisorId = "11111111-1111-1111-1111-111111111111";
        Assert.Contains($"Proposal {proposal.Id} for 800 cents returned to {agentId}", audit);
        Assert.Contains($"Proposal {proposal.Id} for 800 cents approved by {supervisorId} at revision 1", audit);
        Assert.Contains($"Receipt {receipt.Id} for proposal {proposal.Id} returned to {agentId}", audit);
        Assert.Contains($"Refused issue_credit for proposal {proposal.Id} by {agentId}: Independent approval required.", audit);
        Assert.Contains($"Refused propose_credit for {agentId}: A different proposal already exists.", audit);
        Assert.Contains($"Refused approval of proposal {proposal.Id} by {proposal.RequestedBy}: Approval rejected.", audit);
    }

    private sealed class CapturedLog(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (lines)
                lines.Add(formatter(state, exception));
        }
        public void Dispose() { }
    }

    private sealed class FixtureIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["Test-Role"].ToString();
            if (role.Length == 0)
                return Task.FromResult(AuthenticateResult.NoResult());

            var id = role == "Representative" ? Guid.Empty : new Guid("11111111-1111-1111-1111-111111111111");
            var subject = Request.Headers["Test-Id"].FirstOrDefault() ?? id.ToString();
            var scope = Request.Headers["Test-Scope"].FirstOrDefault() ?? role switch
            {
                "Representative" => "Orders.Access",
                "Supervisor" => "Orders.Approve",
                _ => "Orders.Access Orders.Approve"
            };
            List<Claim> claims = [new("oid", subject)];
            if (scope != "missing")
                claims.Add(new("scp", scope));
            claims.AddRange(role.Split(',').Select(value => new Claim(ClaimTypes.Role, value)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new(principal, Scheme.Name)));
        }
    }
}
