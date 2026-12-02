using System;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FleetLedger.Web.Services;

/// <summary>
/// A lenient string-enum JSON converter factory that parses known enum names (case-insensitively)
/// and gracefully falls back to "Other", "Custom", or the default enum value when a user-defined
/// custom lookup code is submitted from Configuration tables.
/// </summary>
public sealed class LenientEnumJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        var underlying = Nullable.GetUnderlyingType(typeToConvert) ?? typeToConvert;
        return underlying.IsEnum;
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        var nullableUnderlying = Nullable.GetUnderlyingType(typeToConvert);
        if (nullableUnderlying != null)
        {
            var converterType = typeof(NullableLenientEnumConverter<>).MakeGenericType(nullableUnderlying);
            return (JsonConverter)Activator.CreateInstance(converterType)!;
        }
        else
        {
            var converterType = typeof(LenientEnumConverter<>).MakeGenericType(typeToConvert);
            return (JsonConverter)Activator.CreateInstance(converterType)!;
        }
    }

    private static TEnum ParseOrFallback<TEnum>(string? rawValue) where TEnum : struct, Enum
    {
        if (!string.IsNullOrWhiteSpace(rawValue))
        {
            var trimmed = rawValue.Trim();
            if (Enum.TryParse<TEnum>(trimmed, ignoreCase: true, out var parsed))
                return parsed;

            // Try stripping spaces, hyphens, slashes, and underscores (e.g. "Full Day" -> "FullDay")
            var normalized = trimmed.Replace(" ", "").Replace("-", "").Replace("_", "").Replace("/", "");
            if (Enum.TryParse<TEnum>(normalized, ignoreCase: true, out var parsedNormalized))
                return parsedNormalized;

            // Common synonym mappings
            if (typeof(TEnum).Name == "ShiftType" && normalized.Equals("Afternoon", StringComparison.OrdinalIgnoreCase))
            {
                if (Enum.TryParse<TEnum>("Evening", ignoreCase: true, out var eveningVal))
                    return eveningVal;
            }
        }

        if (Enum.TryParse<TEnum>("Other", ignoreCase: true, out var otherFallback))
            return otherFallback;

        if (Enum.TryParse<TEnum>("Custom", ignoreCase: true, out var customFallback))
            return customFallback;

        if (Enum.TryParse<TEnum>("FullDay", ignoreCase: true, out var fullDayFallback))
            return fullDayFallback;

        var values = Enum.GetValues<TEnum>();
        return values.Length > 0 ? values[0] : default;
    }

    private sealed class LenientEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String)
            {
                return ParseOrFallback<TEnum>(reader.GetString());
            }
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int intVal))
            {
                return (TEnum)Enum.ToObject(typeof(TEnum), intVal);
            }
            return ParseOrFallback<TEnum>(null);
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToString());
        }
    }

    private sealed class NullableLenientEnumConverter<TEnum> : JsonConverter<TEnum?> where TEnum : struct, Enum
    {
        public override TEnum? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
                return null;
            if (reader.TokenType == JsonTokenType.String)
            {
                var str = reader.GetString();
                if (string.IsNullOrWhiteSpace(str))
                    return null;
                return ParseOrFallback<TEnum>(str);
            }
            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int intVal))
            {
                return (TEnum)Enum.ToObject(typeof(TEnum), intVal);
            }
            return null;
        }

        public override void Write(Utf8JsonWriter writer, TEnum? value, JsonSerializerOptions options)
        {
            if (value.HasValue)
                writer.WriteStringValue(value.Value.ToString());
            else
                writer.WriteNullValue();
        }
    }
}

