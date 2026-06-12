using Microsoft.Data.Sqlite;
using SafeOps.Core;

namespace SafeOps.Storage;

public sealed class SqliteTransactionItemRepository : ITransactionItemRepository
{
    private readonly SafeOpsDatabase _database;

    public SqliteTransactionItemRepository(SafeOpsDatabase database)
    {
        _database = database;
    }

    public void Add(TransactionItemRecord item)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO transaction_items (
                id, transaction_id, item_kind, source_path, destination_path, original_path, current_path, payload_path,
                source_existed_before, destination_existed_before, size_before, size_after, created_utc_before,
                modified_utc_before, modified_utc_after, attributes_before, volume_id_before, file_id_before,
                hash_before, hash_after, status, reason
            )
            VALUES (
                $id, $transactionId, $itemKind, $sourcePath, $destinationPath, $originalPath, $currentPath, $payloadPath,
                $sourceExistedBefore, $destinationExistedBefore, $sizeBefore, $sizeAfter, $createdUtcBefore,
                $modifiedUtcBefore, $modifiedUtcAfter, $attributesBefore, $volumeIdBefore, $fileIdBefore,
                $hashBefore, $hashAfter, $status, $reason
            );
            """;
        command.Parameters.AddWithValue("$id", item.Id.ToString("D"));
        command.Parameters.AddWithValue("$transactionId", item.TransactionId.ToString("D"));
        command.Parameters.AddWithValue("$itemKind", item.ItemKind);
        command.Parameters.AddWithValue("$sourcePath", (object?)item.SourcePath ?? DBNull.Value);
        command.Parameters.AddWithValue("$destinationPath", (object?)item.DestinationPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$originalPath", (object?)item.OriginalPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$currentPath", (object?)item.CurrentPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$payloadPath", (object?)item.PayloadPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$sourceExistedBefore", item.SourceExistedBefore ? 1 : 0);
        command.Parameters.AddWithValue("$destinationExistedBefore", item.DestinationExistedBefore ? 1 : 0);
        command.Parameters.AddWithValue("$sizeBefore", (object?)item.SizeBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$sizeAfter", (object?)item.SizeAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$createdUtcBefore", item.CreatedUtcBefore?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$modifiedUtcBefore", item.ModifiedUtcBefore?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$modifiedUtcAfter", item.ModifiedUtcAfter?.ToString("O") ?? (object)DBNull.Value);
        command.Parameters.AddWithValue("$attributesBefore", (object?)item.AttributesBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$volumeIdBefore", (object?)item.VolumeIdBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$fileIdBefore", (object?)item.FileIdBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$hashBefore", (object?)item.HashBefore ?? DBNull.Value);
        command.Parameters.AddWithValue("$hashAfter", (object?)item.HashAfter ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", item.Status);
        command.Parameters.AddWithValue("$reason", (object?)item.Reason ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<TransactionItemRecord> List(Guid transactionId)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, transaction_id, item_kind, source_path, destination_path, original_path, current_path, payload_path,
                source_existed_before, destination_existed_before, size_before, size_after, created_utc_before,
                modified_utc_before, modified_utc_after, attributes_before, volume_id_before, file_id_before,
                hash_before, hash_after, status, reason
            FROM transaction_items
            WHERE transaction_id = $transactionId
            ORDER BY rowid;
            """;
        command.Parameters.AddWithValue("$transactionId", transactionId.ToString("D"));

        var items = new List<TransactionItemRecord>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            items.Add(new TransactionItemRecord(
                Guid.Parse(reader.GetString(0)),
                Guid.Parse(reader.GetString(1)),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetInt32(8) != 0,
                reader.GetInt32(9) != 0,
                reader.IsDBNull(10) ? null : reader.GetInt64(10),
                reader.IsDBNull(11) ? null : reader.GetInt64(11),
                reader.IsDBNull(12) ? null : DateTimeOffset.Parse(reader.GetString(12), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.IsDBNull(13) ? null : DateTimeOffset.Parse(reader.GetString(13), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.IsDBNull(14) ? null : DateTimeOffset.Parse(reader.GetString(14), null, System.Globalization.DateTimeStyles.RoundtripKind),
                reader.IsDBNull(15) ? null : reader.GetInt32(15),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                reader.IsDBNull(17) ? null : reader.GetString(17),
                reader.IsDBNull(18) ? null : reader.GetString(18),
                reader.IsDBNull(19) ? null : reader.GetString(19),
                reader.GetString(20),
                reader.IsDBNull(21) ? null : reader.GetString(21)));
        }

        return items;
    }
}
