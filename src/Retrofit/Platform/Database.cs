using Dapper;
using Npgsql;

namespace Retrofit.Platform;

internal static class Database
{
    public static void Add(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "The database connection string is missing: set ConnectionStrings__Default (Npgsql keyword format).");
        }

        SqlMapper.AddTypeHandler(new DateTimeOffsetHandler());
        services.AddSingleton(NpgsqlDataSource.Create(connectionString));
    }

    // Npgsql returns timestamptz as a DateTime of Kind Utc; code holds instants as offset-zero DateTimeOffset.
    private sealed class DateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override DateTimeOffset Parse(object value) => value switch
        {
            DateTime dateTime => new DateTimeOffset(DateTime.SpecifyKind(dateTime, DateTimeKind.Utc)),
            DateTimeOffset offset => offset.ToUniversalTime(),
            _ => throw new InvalidCastException($"Cannot read {value.GetType()} as an instant."),
        };

        public override void SetValue(System.Data.IDbDataParameter parameter, DateTimeOffset value)
        {
            parameter.Value = value.UtcDateTime;
        }
    }
}
