using System.Security.Claims;
using Credits;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.AspNetCore;

var demo = args is ["--demo"];
var ledger = Environment.GetEnvironmentVariable(demo ? "DEMO_LEDGER" : "CREDIT_LEDGER");
using var snapshot = string.IsNullOrWhiteSpace(ledger) ? null : new ProposalFile(ledger);
var desk = new CreditDesk(TimeProvider.System, [new("ORD-42", Program.Account, 1200, 2)], snapshot);
if (demo)
{
    var request = desk.Propose(Program.Account, "rep", "ORD-42", 800);
    Console.WriteLine(request);
    if (request.Receipt is null && (request.Approval is null || request.Approval.Expires <= DateTimeOffset.UtcNow))
        Console.WriteLine(desk.Approve(Program.Account, "lead", request.OrderId, request.Id, request.Cents, request.Revision));
    Console.WriteLine(desk.Issue(Program.Account, "rep", request.OrderId, request.Id));
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton(desk);
builder.Services.AddHttpContextAccessor();
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
{
    var tenant = Guid.Parse(builder.Configuration["TenantId"] ?? "");
    var audience = Guid.Parse(builder.Configuration["Audience"] ?? "");
    options.Authority = $"https://login.microsoftonline.com/{tenant}/v2.0";
    options.Audience = audience.ToString();
    options.MapInboundClaims = false;
    options.TokenValidationParameters.RoleClaimType = "roles";
});
builder.Services.AddAuthorization(options =>
{
    foreach (var role in new[] { "Representative", "Supervisor" })
        options.AddPolicy(role, policy => policy.RequireAuthenticatedUser().RequireRole(role)
            .RequireAssertion(ctx => Guid.TryParse(ctx.User.FindFirstValue("oid"), out _)
                && ctx.User.FindFirstValue("scp")?.Split(' ').Contains("Orders.Access") == true));
});
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<OrderTools>();

var app = builder.Build();
app.MapMcp("/mcp").RequireAuthorization("Representative");
app.MapGet("/proposals/{orderId}/{id:guid}", (string orderId, Guid id) =>
{
    try
    {
        var proposal = desk.Inspect(Program.Account, orderId, id);
        return Results.Ok(new { Proposal = proposal, Order = desk.Lookup(Program.Account, orderId) });
    }
    catch (CreditDenied)
    {
        return Results.NotFound();
    }
}).RequireAuthorization("Supervisor");

app.MapPost("/approvals", (Review review, ClaimsPrincipal user, ILogger<Program> log) =>
{
    if (string.IsNullOrWhiteSpace(review.OrderId))
        return Results.BadRequest();

    try
    {
        var approved = desk.Approve(Program.Account, Guid.Parse(user.FindFirstValue("oid")!).ToString(),
            review.OrderId, review.ProposalId, review.Cents, review.Revision);
        log.LogInformation("Approved proposal {ProposalId}", approved.Id);
        return Results.Ok(approved);
    }
    catch (CreditDenied)
    {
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
