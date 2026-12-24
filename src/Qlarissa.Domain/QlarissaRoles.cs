namespace Qlarissa.Domain;

/// <summary>
/// The names of the user roles. Roles are stored in the ASP.NET Identity role tables (AspNetRoles, AspNetUserRoles)
/// and included as role claims in the user's access token.
/// </summary>
public static class QlarissaRoles
{
    /// <summary>Reviewers decide on data correction requests (flag a fix candidate, approve, reject).</summary>
    public const string Reviewer = "Reviewer";
}
