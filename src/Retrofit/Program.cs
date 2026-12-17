using Microsoft.AspNetCore.HttpOverrides;
using Retrofit.Auth;
using Retrofit.Organization;
using Retrofit.Platform;
using Retrofit.Ticket;

var builder = WebApplication.CreateBuilder(args);
Database.Add(builder.Services, builder.Configuration);
Health.Add(builder.Services);
OpenApi.Add(builder.Services);
builder.Services.ConfigureHttpJsonOptions(Json.Configure);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<SessionStore>();
builder.Services.AddSingleton<UserRepository>();
builder.Services.AddSingleton<LoginService>();
builder.Services.AddSingleton<LanguagePreference>();
builder.Services.AddSingleton<CallerLookup>();
builder.Services.AddSingleton<OrganizationRepository>();
builder.Services.AddSingleton<OrganizationAccess>();
builder.Services.AddSingleton<TeamRepository>();
builder.Services.AddSingleton<TicketQueries>();
builder.Services.AddSingleton<TicketRepository>();
builder.Services.AddSingleton<IdempotencyKeys>(_ => new IdempotencyKeys(Json.Options));
builder.Services.AddSingleton<TicketCommands>();
builder.Services.AddHostedService<ExpiredSessionSweeper>();
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

var app = builder.Build();
app.UseForwardedHeaders();
ProblemPipeline.Use(app);
ResponseHeaders.Use(app);
app.UseMiddleware<SessionMiddleware>();
app.UseMiddleware<CsrfMiddleware>();
app.UseMiddleware<EnabledUserMiddleware>();
app.UseMiddleware<RouteMatrix>();

StaticSite.UseFiles(app);
MetaEndpoints.Map(app);
AuthEndpoints.Map(app);
OrganizationEndpoints.Map(app);
TeamEndpoints.Map(app);
TicketEndpoints.Map(app);
if (app.Environment.IsDevelopment()) app.MapOpenApi();
Health.Map(app);
StaticSite.MapFallbacks(app);
app.Run();

internal partial class Program;
