using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Graph.Models;
using Microsoft.Kiota.Serialization.Json;

namespace Elsa.Integrations.Connectors.Microsoft365;

internal static class GraphPayloads
{
    public static List<Recipient> Recipients(string? value, string inputName)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var trimmed = value.Trim();
        if (trimmed.StartsWith('['))
        {
            JsonNode? parsed;
            try
            {
                parsed = JsonNode.Parse(trimmed);
            }
            catch (JsonException)
            {
                throw new Microsoft365ApiException(
                    Microsoft365ErrorCodes.InvalidInput,
                    $"{inputName} must be a JSON array of email addresses.");
            }

            if (parsed is not JsonArray array)
            {
                throw new Microsoft365ApiException(
                    Microsoft365ErrorCodes.InvalidInput,
                    $"{inputName} must be a JSON array of email addresses.");
            }

            var recipients = new List<Recipient>();
            foreach (var node in array)
            {
                var address = node switch
                {
                    JsonValue scalar when scalar.TryGetValue<string>(out var text) => text,
                    JsonObject obj => NodeString(obj["address"]) ?? NodeString(obj["email"]),
                    _ => null
                };
                if (string.IsNullOrWhiteSpace(address))
                    continue;
                recipients.Add(Recipient(address));
            }

            return recipients;
        }

        var result = new List<Recipient>();
        foreach (var part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            result.Add(Recipient(part));
        return result;
    }

    public static List<Attendee> Attendees(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        var trimmed = value.Trim();
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(trimmed);
        }
        catch (JsonException)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Attendees must be a JSON array of email addresses or attendee objects.");
        }

        if (parsed is not JsonArray array)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Attendees must be a JSON array of email addresses or attendee objects.");
        }

        var attendees = new List<Attendee>();
        foreach (var node in array)
        {
            if (node is JsonValue scalar && scalar.TryGetValue<string>(out var email) && !string.IsNullOrWhiteSpace(email))
            {
                attendees.Add(new Attendee
                {
                    EmailAddress = new EmailAddress { Address = email },
                    Type = AttendeeType.Required
                });
                continue;
            }

            if (node is JsonObject obj)
            {
                var address = NodeString(obj["address"]) ?? NodeString(obj["email"]);
                if (string.IsNullOrWhiteSpace(address))
                    continue;
                if (!Enum.TryParse<AttendeeType>(NodeString(obj["type"]) ?? "required", true, out var type) || !Enum.IsDefined(type))
                    throw new Microsoft365ApiException(Microsoft365ErrorCodes.InvalidInput, "Invalid attendee type.");
                attendees.Add(new Attendee
                {
                    EmailAddress = new EmailAddress { Address = address, Name = NodeString(obj["name"]) },
                    Type = type
                });
            }
        }

        return attendees;
    }

    public static BodyType ParseBodyType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Equals("text", StringComparison.OrdinalIgnoreCase))
            return BodyType.Text;
        if (value.Trim().Equals("html", StringComparison.OrdinalIgnoreCase))
            return BodyType.Html;
        throw new Microsoft365ApiException(Microsoft365ErrorCodes.InvalidInput, "Content type must be text or html.");
    }

    public static string ConflictBehavior(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "rename";
        var trimmed = value.Trim();
        if (trimmed.Equals("rename", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("replace", StringComparison.OrdinalIgnoreCase)
            || trimmed.Equals("fail", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed.ToLowerInvariant();
        }

        throw new Microsoft365ApiException(
            Microsoft365ErrorCodes.InvalidInput,
            "Conflict behavior must be rename, replace, or fail.");
    }

    public static string ResolveTimeZone(string? timeZone) =>
        string.IsNullOrWhiteSpace(timeZone) ? "UTC" : timeZone.Trim();

    public static string FormatInZone(DateTimeOffset value, string? timeZone)
    {
        var zoneName = ResolveTimeZone(timeZone);
        return ClockInZone(value, zoneName).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
    }

    public static DateTimeTimeZone DateTime(DateTimeOffset value, string? timeZone)
    {
        var zoneName = ResolveTimeZone(timeZone);
        return new DateTimeTimeZone
        {
            DateTime = FormatInZone(value, zoneName),
            TimeZone = zoneName
        };
    }

    public static List<ChatMessageAttachment> TeamsAttachments(string? attachments, string content, BodyType contentType)
    {
        if (string.IsNullOrWhiteSpace(attachments))
            return [];

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(attachments);
        }
        catch (JsonException)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Attachments must be a JSON array.");
        }

        if (parsed is not JsonArray array)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Attachments must be a JSON array.");
        }

        if (array.Count == 0)
            return [];

        if (contentType != BodyType.Html)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Attachments require Content type html and a matching <attachment id=\"...\"></attachment> tag in Content for each attachment.");
        }

        var result = new List<ChatMessageAttachment>();
        foreach (var node in array)
        {
            var id = node is JsonObject obj ? NodeString(obj["id"]) : null;
            if (string.IsNullOrWhiteSpace(id))
            {
                throw new Microsoft365ApiException(
                    Microsoft365ErrorCodes.InvalidInput,
                    "Each attachment must have an id.");
            }

            var tag = "<attachment id=\"" + id + "\"></attachment>";
            if (!content.Contains(tag, StringComparison.Ordinal))
            {
                throw new Microsoft365ApiException(
                    Microsoft365ErrorCodes.InvalidInput,
                    "Content must include " + tag + " for each attachment.");
            }

            var parsedAttachment = new JsonParseNode(JsonSerializer.SerializeToElement(node))
                .GetObjectValue(ChatMessageAttachment.CreateFromDiscriminatorValue);
            if (parsedAttachment is null)
                throw new Microsoft365ApiException(Microsoft365ErrorCodes.InvalidInput, "Invalid attachment.");
            result.Add(parsedAttachment);
        }

        return result;
    }

    private static DateTime ClockInZone(DateTimeOffset value, string timeZone)
    {
        if (timeZone.Equals("UTC", StringComparison.OrdinalIgnoreCase)
            || timeZone.Equals("Etc/UTC", StringComparison.OrdinalIgnoreCase)
            || timeZone.Equals("Etc/GMT", StringComparison.OrdinalIgnoreCase))
        {
            return value.UtcDateTime;
        }

        TimeZoneInfo zone;
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(timeZone);
        }
        catch (Exception exception) when (exception is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            throw new Microsoft365ApiException(
                Microsoft365ErrorCodes.InvalidInput,
                "Time zone must be a Windows or IANA id.");
        }

        return TimeZoneInfo.ConvertTime(value, zone).DateTime;
    }

    public static GraphMessage ReadMessage(Message message) => new()
    {
        Id = message.Id,
        Subject = message.Subject,
        BodyPreview = message.BodyPreview,
        ReceivedDateTime = message.ReceivedDateTime,
        IsRead = message.IsRead ?? false,
        From = message.From?.EmailAddress is { } from
            ? new GraphRecipient { Address = from.Address, Name = from.Name }
            : null
    };

    public static GraphEvent ReadEvent(Event item) => new()
    {
        Id = item.Id,
        Subject = item.Subject,
        Start = ReadDateTime(item.Start),
        End = ReadDateTime(item.End),
        TimeZone = item.Start?.TimeZone ?? item.End?.TimeZone,
        Location = item.Location?.DisplayName,
        WebLink = item.WebLink
    };

    public static GraphUser ReadUser(User user) => new()
    {
        Id = user.Id,
        DisplayName = user.DisplayName,
        Mail = user.Mail,
        UserPrincipalName = user.UserPrincipalName
    };

    public static GraphDriveItem ReadDriveItem(DriveItem? item) => new()
    {
        Id = item?.Id,
        Name = item?.Name,
        Size = item?.Size,
        WebUrl = item?.WebUrl
    };

    private static string? NodeString(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static Recipient Recipient(string address) =>
        new() { EmailAddress = new EmailAddress { Address = address } };

    private static DateTimeOffset? ReadDateTime(DateTimeTimeZone? value) =>
        DateTimeOffset.TryParse(value?.DateTime, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed : null;
}
