using Microsoft.AspNetCore.HttpOverrides;
using Retrofit.Platform;

var builder = WebApplication.CreateBuilder(args);
Database.Add(builder.Services, builder.Configuration);
Health.Add(builder.Services);
OpenApi.Add(builder.Services);
builder.Services.ConfigureHttpJsonOptions(Json.Configure);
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

StaticSite.UseFiles(app);
MetaEndpoints.Map(app);
if (app.Environment.IsDevelopment()) app.MapOpenApi();
Health.Map(app);
StaticSite.MapFallbacks(app);
app.Run();

internal partial class Program;
