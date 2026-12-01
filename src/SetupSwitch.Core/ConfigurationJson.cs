using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace SetupSwitch.Core;

public static class ConfigurationJson
{
    private static readonly JsonSerializerOptions Options = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(type =>
        {
            if (type.Kind == JsonTypeInfoKind.Object)
                foreach (var property in type.Properties) property.IsRequired = true;
        });
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = ConfigurationValidator.MaxDepth,
            WriteIndented = true,
            TypeInfoResolver = resolver
        };
        options.Converters.Add(new StrictEnumConverter<ActivationAction>());
        options.Converters.Add(new StrictEnumConverter<ProcessPriority>());
        return options;
    }

    public static Configuration Deserialize(ReadOnlyMemory<byte> data)
    {
        if (data.Length > ConfigurationValidator.MaxBytes) throw new JsonException("Configuration exceeds 1 MiB.");
        using var document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = ConfigurationValidator.MaxDepth });
        RejectDuplicates(document.RootElement);
        var configuration = JsonSerializer.Deserialize<Configuration>(data.Span, Options)
            ?? throw new JsonException("Configuration must be an object.");
        if (!ConfigurationValidator.Validate(configuration).IsValid) throw new JsonException("Invalid configuration structure.");
        return configuration;
    }

    public static byte[] Serialize(Configuration configuration)
    {
        ProfileLibrary.EnsureValid(configuration);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(configuration, Options);
        if (bytes.Length > ConfigurationValidator.MaxBytes) throw new JsonException("Configuration exceeds 1 MiB.");
        return bytes;
    }

    private sealed class StrictEnumConverter<T> : JsonConverter<T> where T : struct, Enum
    {
        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String) throw new JsonException("Expected a named enum value.");
            var name = reader.GetString();
            if (name is null || !Enum.GetNames<T>().Contains(name, StringComparer.Ordinal))
                throw new JsonException("Unknown enum value.");
            return Enum.Parse<T>(name);
        }

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    private static void RejectDuplicates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new JsonException("Duplicate JSON property.");
                RejectDuplicates(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
            foreach (var item in element.EnumerateArray()) RejectDuplicates(item);
    }
}
