using Microsoft.AspNetCore.Authorization;
using Qlarissa.Domain;

namespace Qlarissa.WebAPI.Authentication;

/// <summary>The named authorization policies of the API. Use them with [Authorize(Policy = ...)].</summary>
public static class QlarissaAuthorizationPolicies
{
    /// <summary>Requires the Reviewer role (see <see cref="QlarissaRoles.Reviewer"/>), for example to approve or reject data correction requests.</summary>
    public const string Reviewer = "Reviewer";

    public static IServiceCollection AddQlarissaAuthorization(this IServiceCollection services) =>
        services.AddAuthorization(options => AddPolicies(options));

    /// <summary>Adds the named policies. Separate from the service registration so tests can use the same policies.</summary>
    public static void AddPolicies(AuthorizationOptions options) =>
        options.AddPolicy(Reviewer, policy => policy.RequireAuthenticatedUser().RequireRole(QlarissaRoles.Reviewer));
}
