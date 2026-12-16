using System.Security.Claims;
using Credits;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.AspNetCore;

var desk = new CreditDesk(TimeProvider.System, [new("ORD-42", Program.Account, 1200, 2)]);
if (args is ["--demo"])
{
    var request = desk.Propose(Program.Account, "rep", "ORD-42", 800);
    Console.WriteLine(request);
    Console.WriteLine(desk.Approve(Program.Account, "lead", request.OrderId, request.Id, request.Cents));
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
app.MapPost("/approvals", (Review review, ClaimsPrincipal user, ILogger<Program> log) =>
{
    try
    {
        var approved = desk.Approve(Program.Account, user.FindFirstValue("oid")!,
            review.OrderId, review.ProposalId, review.Cents);
        log.LogInformation("Approved proposal {ProposalId}", approved.Id);
        return Results.Ok(approved);
    }
    catch (CreditDenied)
    {
        return Results.Conflict();
    }
}).RequireAuthorization("Supervisor");
app.Run();

public sealed record Review(string OrderId, Guid ProposalId, int Cents);

public partial class Program
{
    // This API registration and its app roles are dedicated to one synthetic account.
    public const string Account = "north";
}
