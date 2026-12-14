using FluentResults;

namespace Qlarissa.Application.Settings;

/// <summary>Storing the changes would exceed the per-user display settings quota; nothing was saved.</summary>
public sealed class DisplaySettingsQuotaExceededError(int maxRowsPerUser) : Error(
    $"Display settings quota exceeded. A user may store at most {maxRowsPerUser} settings across all device profiles.");
