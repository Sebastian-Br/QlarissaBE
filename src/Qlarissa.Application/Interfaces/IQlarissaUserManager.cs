using FluentResults;
using Qlarissa.Domain;
using Qlarissa.Application.Models;
using System.Security.Claims;

namespace Qlarissa.Application.Interfaces;

public interface IQlarissaUserManager
{
    Task<Result<AuthenticationSession>> LoginAsync(string username, string password);

    Task<Result<AuthenticationSession>> RefreshAsync(string refreshToken);

    Task RevokeRefreshTokenAsync(string refreshToken);

    /// <summary>Fails with <see cref="UnauthenticatedError"/> when the principal does not identify a known user.</summary>
    Task<Result<QlarissaUser>> GetAsync(ClaimsPrincipal user);

    Task<Result> RegisterAsync(string username, string email, int displayCurrencyId, string password);

    /// <summary>
    /// Checks if the given username exists in the system.
    /// </summary>
    /// <param name="username"></param>
    /// <returns>True if the username exists, false otherwise.</returns>
    Task<bool> UsernameExistsAsync(string username, CancellationToken cancellationToken);

    /// <summary>
    /// Checks if the given email exists in the system.
    /// </summary>
    /// <param name="email"></param>
    /// <returns>True if the email exists, false otherwise.</returns>
    Task<bool> EmailExistsAsync(string email, CancellationToken cancellationToken);
}