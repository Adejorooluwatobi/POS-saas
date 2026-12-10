using System;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace POS.Api.Serialization;

/// <summary>
/// Deserializes incoming <see cref="DateTimeOffset"/> values directly as UTC when no offset is supplied
/// (e.g. HTML date inputs like "2027-04-30"), and normalizes values with explicit offsets to UTC.
/// </summary>
public sealed class UtcDateTimeOffsetJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => NullableUtcDateTimeOffsetJsonConverter.ReadOptional(ref reader) ?? default;

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }
}

/// <summary>
/// Nullable counterpart of <see cref="UtcDateTimeOffsetJsonConverter"/>.
/// </summary>
public sealed class NullableUtcDateTimeOffsetJsonConverter : JsonConverter<DateTimeOffset?>
{
    internal static DateTimeOffset? ReadOptional(ref Utf8JsonReader reader)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        var str = reader.GetString();
        if (string.IsNullOrWhiteSpace(str))
        {
            return null;
        }

        return DateTimeOffset.Parse(
            str,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    }

    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => ReadOptional(ref reader);

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (!value.HasValue)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteStringValue(value.Value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
    }
}
