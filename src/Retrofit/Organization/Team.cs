namespace Retrofit.Organization;

/// `Member` is true when this is the signed-in user's team; `Members` are the team's enabled support staff, sorted by
/// name ignoring case.
internal sealed record Team(Guid Id, string Name, string Description, bool Member, IReadOnlyList<TeamMember> Members);
