using System.Text.Json;
using SafeOps.Core;

namespace SafeOps.Desktop;

public sealed record TransactionRow(Guid Id, string Created, string Operation, string Status, string Undo, string Summary)
{
    public static TransactionRow FromRecord(TransactionRecord record) =>
        new(
            record.Id,
            record.CreatedAtUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss"),
            record.OperationType.ToString(),
            record.Status.ToString(),
            record.UndoStatus.ToString(),
            SummaryText(record.Summary));

    public static string SummaryText(string summary)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(summary);
            if (document.RootElement.TryGetProperty("text", out JsonElement text))
            {
                return text.GetString() ?? summary;
            }
        }
        catch (JsonException)
        {
        }

        return summary;
    }
}
