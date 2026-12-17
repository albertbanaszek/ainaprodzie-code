using Dapper;
using Npgsql;

namespace Retrofit.Auth;

/// Deletes expired `user_session` rows every ten minutes. Expired rows are already refused by the lookup; this only
/// keeps the table small. A failed sweep is logged and retried at the next tick.
internal sealed class ExpiredSessionSweeper(
    NpgsqlDataSource dataSource, TimeProvider clock, ILogger<ExpiredSessionSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10), clock);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await Sweep(stoppingToken);
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    logger.LogWarning(e, "Expired session sweep failed; retrying at the next tick");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping.
        }
    }

    internal async Task<int> Sweep(CancellationToken ct = default)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await connection.ExecuteAsync(new CommandDefinition(
            "DELETE FROM user_session WHERE expires_at < now()", cancellationToken: ct));
    }
}
