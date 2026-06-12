namespace SafeOps.FileSystem;

public sealed record PayloadStore(string RootPath)
{
    public string CreatePayloadPath(Guid transactionId, string originalPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalPath);

        string itemName = Path.GetFileName(originalPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(itemName))
        {
            itemName = "payload";
        }

        string transactionRoot = Path.Combine(RootPath, transactionId.ToString("N"));
        Directory.CreateDirectory(transactionRoot);
        return Path.Combine(transactionRoot, itemName);
    }
}
