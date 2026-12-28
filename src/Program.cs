using System.Security.Claims;
using Credits;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.AspNetCore;

var demo = args is ["--demo"];
var ledger = Environment.GetEnvironmentVariable(demo ? "DEMO_LEDGER" : "CREDIT_LEDGER");
using var snapshot = string.IsNullOrWhiteSpace(ledger) ? null : new ProposalFile(ledger);
// The demo loses billing's first reply. The server's fake ledger answers normally.
var billing = new FakeBilling(TimeProvider.System, loseFirstReply: demo);
var desk = new CreditDesk(TimeProvider.System, [new("ORD-42", Program.Account, 1200, 2, new DateOnly(2026, 12, 1))], snapshot, billing);
if (demo)
{
    var request = desk.Propose(Program.Account, "rep", "ORD-42", 800);
    Console.WriteLine(request);
    if (request.Receipt is null && request.Submitted is null && (request.Approval is null || request.Approval.Expires <= DateTimeOffset.UtcNow))
        Console.WriteLine(desk.Approve(Program.Account, "lead", request.OrderId, request.Id, request.Cents, request.Revision));
    var receipt = desk.Issue(Program.Account, "rep", request.OrderId, request.Id);
    if (receipt is null)
    {
        Console.WriteLine("Confirmation pending. Asking billing again without paying again.");
        receipt = desk.Issue(Program.Account, "rep", request.OrderId, request.Id);
    }
    Console.WriteLine(receipt?.ToString() ?? "Still pending. A person has to check billing.");
    Console.WriteLine($"Credits in billing this run: {billing.Credits}");
    return;
}

var builder = WebApplication.CreateBuilder(args);
// Fail at startup so a misconfigured deployment never looks healthy.
if (!Guid.TryParse(builder.Configuration["TenantId"], out var tenant) ||
    !Guid.TryParse(builder.Configuration["Audience"], out var audience))
    throw new InvalidOperationException("Set TenantId and Audience to GUIDs.");

// One record per line, so each audit entry stays one row in Log Analytics.
builder.Logging.AddSimpleConsole(options => options.SingleLine = true);
builder.Services.AddSingleton(desk);
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    options.Authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
    options.Audience = audience.ToString();
    options.MapInboundClaims = false;
    options.TokenValidationParameters.RoleClaimType = "roles";
});
builder.Services.AddAuthorization(options =>
{
    // Approval has its own scope, which the agent's client is never granted.
    foreach (var (role, scope) in new[] { ("Representative", "Orders.Access"), ("Supervisor", "Orders.Approve") })
        options.AddPolicy(role, policy => policy.RequireAuthenticatedUser().RequireRole(role)
            .RequireAssertion(ctx => Guid.TryParse(ctx.User.FindFirstValue("oid"), out _)
                && ctx.User.FindFirstValue("scp")?.Split(' ').Contains(scope) == true));
});
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<OrderTools>();

var app = builder.Build();
app.MapMcp("/mcp").RequireAuthorization("Representative");
app.MapGet("/proposals/{orderId}/{id:guid}", (string orderId, Guid id, ClaimsPrincipal user, ILogger<Program> log) =>
{
    try
    {
        var proposal = desk.Inspect(Program.Account, orderId, id);
        return Results.Ok(new { Proposal = proposal, Order = desk.Lookup(Program.Account, orderId) });
    }
    catch (CreditDenied denied)
    {
        log.LogWarning("Refused review of proposal {ProposalId} by {Caller}: {Reason}",
            id, Guid.Parse(user.FindFirstValue("oid")!), denied.Message);
        return Results.NotFound();
    }
}).RequireAuthorization("Supervisor");

app.MapPost("/approvals", (Review review, ClaimsPrincipal user, ILogger<Program> log) =>
{
    if (string.IsNullOrWhiteSpace(review.OrderId))
        return Results.BadRequest();

    var supervisor = Guid.Parse(user.FindFirstValue("oid")!);
    try
    {
        var approved = desk.Approve(Program.Account, supervisor.ToString(),
            review.OrderId, review.ProposalId, review.Cents, review.Revision);
        log.LogInformation("Proposal {ProposalId} for {Cents} cents approved by {Caller} at revision {Revision}",
            approved.Id, approved.Cents, supervisor, approved.Revision);
        return Results.Ok(approved);
    }
    catch (CreditDenied denied)
    {
        log.LogWarning("Refused approval of proposal {ProposalId} by {Caller}: {Reason}",
            review.ProposalId, supervisor, denied.Message);
        return Results.Conflict();
    }
}).RequireAuthorization("Supervisor");
app.Run();

public sealed record Review(string OrderId, Guid ProposalId, int Cents, [property: System.Text.Json.Serialization.JsonRequired] int Revision);

public partial class Program
{
    // This API registration and its app roles are dedicated to one synthetic account.
    public const string Account = "north";
}
