using Qlarissa.WebAPI.Models.Settings.Graph;

namespace Qlarissa.WebAPI.Models.Security;

public sealed class GetSecurityRequest
{
    public int Id { get; set; }

    /// <summary>
    /// Optional query override, for example SecurityGraphSettings.Bounds.StartDate=2025-01-01.
    /// If omitted, the authenticated user's stored security graph settings are used.
    /// Date bounds apply inclusively to price history; missing bounds are unbounded.
    /// </summary>
    public SecurityGraphSettings? SecurityGraphSettings { get; set; }
}
