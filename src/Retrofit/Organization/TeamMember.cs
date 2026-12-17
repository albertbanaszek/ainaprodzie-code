namespace Retrofit.Organization;

/// An enabled support account of a `Team`, by its display name.
internal sealed record TeamMember(Guid Id, string Name);
