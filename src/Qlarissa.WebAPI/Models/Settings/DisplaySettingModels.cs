using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;
using Qlarissa.Application.Settings;

namespace Qlarissa.WebAPI.Models.Settings;

public sealed record DisplaySettingItem(string Key, string Value);

public sealed record DisplaySettingsSnapshot(
    int SyncDebounceMilliseconds,
    int MaxChangedKeysPerRequest,
    IReadOnlyList<DisplaySettingItem> Settings);

public sealed record DisplaySettingChange(string Key, string? Value)
{
    public Domain.Settings.DisplaySettingChange ToDomainEntity() => new(Key, Value);
}

/// <summary>
/// Request-shape rules only. Key/value limits, duplicate keys and the per-user quota are enforced by the settings manager
/// and repository, because they protect what is stored.
/// </summary>
public sealed record SyncDisplaySettingsRequest(
    Domain.Settings.DeviceProfile DeviceProfile,
    IReadOnlyList<DisplaySettingChange> Changes) : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!Enum.IsDefined(DeviceProfile))
            yield return new ValidationResult("Unknown device profile.", [nameof(DeviceProfile)]);

        if (Changes is null)
            yield break;

        var maxChanges = validationContext.GetRequiredService<IOptions<DisplaySettingsOptions>>().Value.MaxChangedKeysPerRequest;
        if (Changes.Count > maxChanges)
            yield return new ValidationResult($"A display settings request may change at most {maxChanges} keys.", [nameof(Changes)]);

        if (Changes.Any(change => change is null))
            yield return new ValidationResult("Every change must contain a key.", [nameof(Changes)]);
    }
}
