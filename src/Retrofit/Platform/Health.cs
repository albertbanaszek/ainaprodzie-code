using System.Text;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace Retrofit.Platform;

/// The actuator health paths: the base path checks the database, liveness and readiness run no check. The body and
/// content type are those of Spring Boot's actuator.
internal static class Health
{
    private const string ContentType = "application/vnd.spring-boot.actuator.v3+json";
    private const string DatabaseTag = "db";

    public static void Add(IServiceCollection services) =>
        services.AddHealthChecks().AddCheck<DatabaseCheck>("db", tags: [DatabaseTag]);

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapHealthChecks("/actuator/health", Options(check => check.Tags.Contains(DatabaseTag), withGroups: true));
        routes.MapHealthChecks("/actuator/health/liveness", Options(_ => false, withGroups: false));
        routes.MapHealthChecks("/actuator/health/readiness", Options(_ => false, withGroups: false));
    }

    private static Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions Options(
        Func<HealthCheckRegistration, bool> predicate, bool withGroups) => new()
    {
        Predicate = predicate,
        ResponseWriter = (context, report) =>
        {
            var status = report.Status == HealthStatus.Healthy ? "UP" : "DOWN";
            var body = withGroups
                ? $$"""{"groups":["liveness","readiness"],"status":"{{status}}"}"""
                : $$"""{"status":"{{status}}"}""";
            context.Response.ContentType = ContentType;
            return context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(body)).AsTask();
        },
    };

    private sealed class DatabaseCheck(NpgsqlDataSource dataSource) : IHealthCheck
    {
        public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await using var command = dataSource.CreateCommand("SELECT 1");
                await command.ExecuteScalarAsync(cancellationToken);
                return HealthCheckResult.Healthy();
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                return HealthCheckResult.Unhealthy("The database does not answer.", error);
            }
        }
    }
}
