using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Scv.Models.Order;

/// <summary>Plain-text details for an unsigned Provincial Court Family Desk Order review.</summary>
public sealed record DeskOrderReviewDetailsDto
{
    public string? Reasons { get; init; }
    public string? Directions { get; init; }

    [JsonProperty(NullValueHandling = NullValueHandling.Include)]
    [JsonConverter(typeof(DeskOrderTermArrayJsonConverter))]
    public string?[] OrderTerms { get; init; } = [];

    public bool IsClerkToSign { get; init; }
}

internal sealed class DeskOrderTermArrayJsonConverter : JsonConverter<string?[]>
{
    public override bool CanWrite => false;

    public override string?[] ReadJson(
        JsonReader reader, Type objectType, string?[]? existingValue, bool hasExistingValue, JsonSerializer serializer)
    {
        if (reader.TokenType != JsonToken.StartArray)
        {
            throw new JsonSerializationException("Order terms must be an array of strings.");
        }

        var array = JArray.Load(reader);
        var terms = new string?[array.Count];
        for (var index = 0; index < terms.Length; index++)
        {
            terms[index] = array[index].Type switch
            {
                JTokenType.String => array[index].Value<string>(),
                JTokenType.Null => null,
                _ => throw new JsonSerializationException($"Order term {index + 1} must be a string.")
            };
        }

        return terms;
    }

    public override void WriteJson(JsonWriter writer, string?[]? value, JsonSerializer serializer)
        => throw new NotSupportedException();
}
