namespace Retrofit.Organization;

internal sealed record Organization(Guid Id, string Name, int FirstResponseSlaMinutes);
