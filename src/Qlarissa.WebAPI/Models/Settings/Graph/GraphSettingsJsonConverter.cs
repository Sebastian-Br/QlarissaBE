using System.Text.Json;
using System.Text.Json.Serialization;

namespace Qlarissa.WebAPI.Models.Settings.Graph;

public sealed class GraphSettingsJsonConverter : JsonConverter<GraphSettingsBase>
{
    public override GraphSettingsBase Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        // Older clients send both dataSource and DataSource, with the latter last.
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Graph settings must be an object.");

        int? dataSource = null;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.Equals("dataSource", StringComparison.OrdinalIgnoreCase))
                continue;

            if (property.Value.ValueKind != JsonValueKind.Number
                || !property.Value.TryGetInt32(out var value)
                || (dataSource.HasValue && dataSource.Value != value))
                throw new JsonException("Graph settings contain an invalid or conflicting dataSource.");
            dataSource = value;
        }

        return dataSource switch
        {
            (int)Domain.Settings.Graph.GraphDataSource.Security =>
                document.RootElement.Deserialize<SecurityGraphSettings>(options)!,
            (int)Domain.Settings.Graph.GraphDataSource.DividendPayouts =>
                document.RootElement.Deserialize<DividendPayoutGraphSettings>(options)!,
            _ => throw new JsonException("Graph settings contain an unknown or missing dataSource.")
        };
    }

    public override void Write(Utf8JsonWriter writer, GraphSettingsBase value, JsonSerializerOptions options)
    {
        switch (value)
        {
            case SecurityGraphSettings security:
                JsonSerializer.Serialize(writer, security, options);
                break;
            case DividendPayoutGraphSettings dividend:
                JsonSerializer.Serialize(writer, dividend, options);
                break;
            default:
                throw new JsonException("Unsupported graph settings type.");
        }
    }
}
