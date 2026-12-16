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
    private static WebApplicationFactory<Program> CreateHost() =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddAuthentication("Fixture")
                .AddScheme<AuthenticationSchemeOptions, FixtureIdentity>("Fixture", _ => { })));

    [Theory]
    [InlineData("Other", "11111111-1111-1111-1111-111111111111")]
    [InlineData("Orders.Access", "invalid")]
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

        var result = await client.CallToolAsync("propose_credit",
            new Dictionary<string, object?> { ["orderId"] = "ORD-42", ["cents"] = 800 });
        var text = Assert.IsType<TextContentBlock>(result.Content.Single()).Text;
        var proposal = JsonSerializer.Deserialize<Proposal>(text, JsonSerializerOptions.Web)!;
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
        Assert.True((await client.CallToolAsync("issue_credit", arguments)).IsError);
        Assert.Equal(HttpStatusCode.Forbidden, (await agent.PostAsJsonAsync("/approvals", review)).StatusCode);
        (await supervisor.PostAsJsonAsync("/approvals", review)).EnsureSuccessStatusCode();
        Assert.False((await client.CallToolAsync("issue_credit", arguments)).IsError == true);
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
            var scope = Request.Headers["Test-Scope"].FirstOrDefault() ?? "Orders.Access";
            List<Claim> claims = [new("oid", subject)];
            if (scope != "missing")
                claims.Add(new("scp", scope));
            claims.AddRange(role.Split(',').Select(value => new Claim(ClaimTypes.Role, value)));
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new(principal, Scheme.Name)));
        }
    }
}
