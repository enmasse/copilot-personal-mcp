using System.Text;
using System.Text.Json.Nodes;
using System.Net.Mime;

namespace PersonalMcp.Google;

internal sealed class GoogleMail(GoogleApi api)
{
    static GoogleMail()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public async Task<JsonObject> ReadAsync(string account, string messageId, CancellationToken cancellationToken)
    {
        string prefix = $"https://gmail.googleapis.com/gmail/v1/users/me/messages/{GoogleApi.EscapePathSegment(messageId)}";
        JsonObject message = await api.GetAsync(account, $"{prefix}?format=full", cancellationToken);
        JsonObject payload = message["payload"]?.AsObject() ?? throw new InvalidDataException("Gmail message is missing its payload.");
        var bodies = new JsonArray();
        await ReadPartsAsync(account, prefix, payload, bodies, cancellationToken);
        return new JsonObject
        {
            ["id"] = (string?)message["id"],
            ["threadId"] = (string?)message["threadId"],
            ["snippet"] = (string?)message["snippet"],
            ["headers"] = payload["headers"]?.DeepClone(),
            ["bodies"] = bodies,
        };
    }

    private async Task ReadPartsAsync(
        string account,
        string prefix,
        JsonObject part,
        JsonArray bodies,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string? mimeType = (string?)part["mimeType"];
        string? fileName = (string?)part["filename"];
        string? disposition = part["headers"]?.AsArray()
            .FirstOrDefault(header => string.Equals((string?)header?["name"], "Content-Disposition", StringComparison.OrdinalIgnoreCase))?["value"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(fileName)
            || (disposition is not null && new ContentDisposition(disposition).DispositionType.Equals("attachment", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        if (mimeType is "text/plain" or "text/html")
        {
            JsonObject body = part["body"] as JsonObject
                ?? throw new InvalidDataException("Gmail text body is missing.");
            string? data = (string?)body["data"];
            if (data is null && (string?)body["attachmentId"] is string attachmentId)
            {
                JsonObject attachment = await api.GetAsync(account,
                    $"{prefix}/attachments/{GoogleApi.EscapePathSegment(attachmentId)}", cancellationToken);
                data = (string?)attachment["data"] ?? throw new InvalidDataException("Gmail text body is missing data.");
            }

            if (data is null && (long?)body["size"] > 0)
            {
                throw new InvalidDataException("Gmail text body is missing data.");
            }

            if (data is not null)
            {
                string base64 = data.Replace('-', '+').Replace('_', '/');
                base64 = base64.PadRight((base64.Length + 3) / 4 * 4, '=');
                string? contentType = part["headers"]?.AsArray()
                    .FirstOrDefault(header => string.Equals((string?)header?["name"], "Content-Type", StringComparison.OrdinalIgnoreCase))?["value"]?.GetValue<string>();
                string charset = contentType is null ? "utf-8" : new ContentType(contentType).CharSet ?? "utf-8";
                Encoding encoding = Encoding.GetEncoding(charset, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
                bodies.Add(new JsonObject { ["mimeType"] = mimeType, ["text"] = encoding.GetString(Convert.FromBase64String(base64)) });
            }
        }

        foreach (JsonNode? child in part["parts"]?.AsArray() ?? [])
        {
            await ReadPartsAsync(account, prefix,
                child?.AsObject() ?? throw new InvalidDataException("Invalid Gmail message part."),
                bodies, cancellationToken);
        }
    }
}
