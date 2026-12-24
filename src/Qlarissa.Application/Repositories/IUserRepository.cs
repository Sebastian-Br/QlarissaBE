using Microsoft.AspNetCore.Identity;
using Qlarissa.Domain;

namespace Qlarissa.Application.Repositories;

public interface IUserRepository
{
    /// <summary>
    /// Creates a new user with the specified password.
    /// </summary>
    /// <param name="user">The user.</param>
    /// <param name="password">The password.</param>
    /// <returns>.Succeeded is true on success.</returns>
    Task<IdentityResult> CreateAsync(QlarissaUser user, string password);

    /// <summary>
    /// Retrieves a user by name.
    /// </summary>
    /// <param name="username"></param>
    /// <returns>The user, or null if none is found.</returns>
    Task<QlarissaUser?> GetAsync(string username);

    Task<QlarissaUser?> GetByIdAsync(string userId);

    /// <summary>
    /// Checks if the specified password is correct for the given user.
    /// </summary>
    /// <param name="user"></param>
    /// <param name="password"></param>
    /// <returns>True if the password is correct. False otherwise.</returns>
    Task<bool> CheckPasswordAsync(QlarissaUser user, string password);

    /// <summary>Gets the names of the roles the user is assigned to (for example <see cref="QlarissaRoles.Reviewer"/>).</summary>
    Task<IReadOnlyList<string>> GetRolesAsync(QlarissaUser user);

    /// <summary>
    /// Gets the display name of each existing user (or the user name, if no display name is set), by user Id.
    /// Ids of users that do not exist are left out.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> GetDisplayNamesAsync(IReadOnlyCollection<string> userIds, CancellationToken cancellationToken);

    /// <summary>
    /// Checks if a username already exists in the system.
    /// </summary>
    /// <param name="username"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>True if it exists. False otherwise.</returns>
    Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken);

    /// <summary>
    /// Checks if an email already exists in the system.
    /// </summary>
    /// <param name="email"></param>
    /// <param name="cancellationToken"></param>
    /// <returns>True if it exists. False otherwise.</returns>
    Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken);
}