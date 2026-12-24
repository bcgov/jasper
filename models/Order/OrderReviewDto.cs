using Newtonsoft.Json;
using Scv.Models.Helpers;

namespace Scv.Models.Order;

[JsonConverter(typeof(OrderReviewJsonConverter))]
public class OrderReviewDto
{
    public OrderStatus Status { get; set; } = OrderStatus.Unapproved;
    public bool Signed { get; set; } = false;
    public string Comments { get; set; }
    public string DocumentData { get; set; }
    public string SupportingDocumentData { get; set; }
    public bool? IsAppendedPageDirty { get; set; }
    public DeskOrderReviewDetailsDto? DeskOrderDetails { get; set; }
}

internal sealed class OrderReviewJsonConverter : FlexibleNamingJsonConverter<OrderReviewDto>
{
    public override object? ReadJson(JsonReader reader, Type objectType, object? existingValue, JsonSerializer serializer)
    {
        // Keep ISO date-like judicial text as entered, rather than parsing it as a timestamp.
        var dateParseHandling = reader.DateParseHandling;
        try
        {
            reader.DateParseHandling = DateParseHandling.None;
            return base.ReadJson(reader, objectType, existingValue, serializer);
        }
        finally
        {
            reader.DateParseHandling = dateParseHandling;
        }
    }
}

