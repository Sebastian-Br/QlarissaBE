using System.Text.Json;
using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models;

/// <summary>
/// Writes and reads an enum as a camelCase string (for example "approvedWithChanges"); numbers are rejected. Apply it per
/// property with [JsonConverter], so other enums of the API keep their numeric format.
/// </summary>
public sealed class CamelCaseEnumConverter<TEnum>() : JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
    where TEnum : struct, Enum;
