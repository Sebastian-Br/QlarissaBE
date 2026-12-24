using Qlarissa.Domain;

namespace Qlarissa.Application.Interfaces.Authorization;

public interface IJwtService
{
    /// <summary>Creates a signed access token for the user that contains one role claim per role name.</summary>
    string GenerateToken(QlarissaUser user, IReadOnlyList<string> roles);
}