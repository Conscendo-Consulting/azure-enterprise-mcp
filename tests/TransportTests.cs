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
    [Fact]
    public async Task AgentCannotApproveItsOwnToolCall()
    {
        await using var host = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddAuthentication("Fixture")
                .AddScheme<AuthenticationSchemeOptions, FixtureIdentity>("Fixture", _ => { })));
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
        var review = new Review(proposal.OrderId, proposal.Id, proposal.Cents);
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
            Claim[] claims = [new("oid", id.ToString()), new("scp", "Orders.Access"), new(ClaimTypes.Role, role)];
            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme.Name));
            return Task.FromResult(AuthenticateResult.Success(new(principal, Scheme.Name)));
        }
    }
}
