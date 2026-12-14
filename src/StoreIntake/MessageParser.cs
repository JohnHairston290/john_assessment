using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoreIntake;

public static partial class MessageParser
{
    public static (OrderMessage? Message, string[] Errors) Parse(string json, CapacityRules rules)
    {
        OrderMessage? message;
        try
        {
            message = JsonSerializer.Deserialize<OrderMessage>(json, JsonDefaults.Options);
        }
        catch (JsonException)
        {
            return (null, ["Message is not a valid order envelope; check field types and dates."]);
        }
        if (message is null)
            return (null, ["Message must be an object."]);

        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(message.MessageId)) errors.Add("messageId is required.");
        if (string.IsNullOrWhiteSpace(message.OrderId)) errors.Add("orderId is required.");
        if (message.Version < 1) errors.Add("version must be positive.");
        if (message.Type is not ("OrderCreated" or "OrderUpdated")) errors.Add("Unsupported message type.");
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("sentAt", out var sentAt)
            || sentAt.ValueKind != JsonValueKind.String
            || !OffsetSuffix().IsMatch(sentAt.GetString() ?? "") || message.SentAt == default)
            errors.Add("sentAt must include Z or an explicit UTC offset.");

        var payload = message.Payload;
        if (payload is null)
        {
            errors.Add("payload is required.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(payload.StoreId) || !rules.HasStore(payload.StoreId))
                errors.Add($"Unknown store: {payload.StoreId}.");
            if (string.IsNullOrWhiteSpace(payload.Carrier)) errors.Add("carrier is required.");
            if (payload.ShipDate == default) errors.Add("shipDate is required.");
            if (payload.Items is null || payload.Items.Length == 0)
                errors.Add("items must contain at least one item.");
            else
                for (var i = 0; i < payload.Items.Length; i++)
                {
                    var item = payload.Items[i];
                    if (item is null || string.IsNullOrWhiteSpace(item.Sku))
                        errors.Add($"items[{i}].sku is required.");
                    if (item is null || item.Qty <= 0)
                        errors.Add($"items[{i}].qty must be positive.");
                }
        }
        return (message, errors.ToArray());
    }

    [GeneratedRegex(@"(?:Z|[+-]\d{2}:\d{2})$", RegexOptions.IgnoreCase)]
    private static partial Regex OffsetSuffix();
}
