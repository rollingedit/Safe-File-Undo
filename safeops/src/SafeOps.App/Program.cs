using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Operations;
using SafeOps.Storage;

if (args is ["--health"])
{
    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var healthEvents = new SqliteHealthEventRepository(database);
    var transactions = new SqliteTransactionRepository(database);
    var checker = new SafeOpsHealthChecker(database, healthEvents, transactions, Path.Combine(root, "Payloads"));
    IReadOnlyList<HealthCheckResult> results = checker.Run(DateTimeOffset.UtcNow);

    foreach (HealthCheckResult result in results)
    {
        Console.WriteLine($"{result.Status}: {result.Component}: {result.Message}");
    }

    if (results.Any(result => result.Status == HealthCheckStatus.Failed))
    {
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--repair"])
{
    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    var repair = new SafeOpsRepairService(database, Path.Combine(root, "Payloads"));
    IReadOnlyList<RepairResult> results = repair.Repair();

    foreach (RepairResult result in results)
    {
        Console.WriteLine($"{(result.Repaired ? "Repaired" : "Failed")}: {result.Component}: {result.Message}");
    }

    if (results.Any(result => !result.Repaired))
    {
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--history"])
{
    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);

    WriteHistory(transactions, Console.Out, 20);
    return;
}

if (args is ["--history", "--limit", var limitText])
{
    if (!int.TryParse(limitText, out int limit) || limit <= 0)
    {
        Console.Error.WriteLine("History limit must be a positive integer.");
        Environment.ExitCode = 1;
        return;
    }

    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);

    WriteHistory(transactions, Console.Out, limit);
    return;
}

if (args is ["--transaction", var transactionIdText])
{
    if (!Guid.TryParse(transactionIdText, out Guid transactionId))
    {
        Console.Error.WriteLine("Transaction id must be a GUID.");
        Environment.ExitCode = 1;
        return;
    }

    string root = GetLocalAppDataRoot();
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);

    if (!WriteTransactionDetail(transactions, steps, payloads, transactionId, Console.Out))
    {
        Console.Error.WriteLine($"SafeOps transaction was not found: {transactionId:D}");
        Environment.ExitCode = 1;
    }

    return;
}

if (args is ["--from-explorer", "--manifest", var manifestPath])
{
    if (!File.Exists(manifestPath))
    {
        Console.Error.WriteLine($"SafeOps Explorer manifest was not found: {manifestPath}");
        Environment.ExitCode = 1;
        return;
    }

    string[] selectedPaths = File.ReadAllLines(manifestPath)
        .Where(path => !string.IsNullOrWhiteSpace(path))
        .ToArray();

    try
    {
        File.Delete(manifestPath);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"SafeOps Explorer manifest could not be removed after reading: {ex.Message}");
        Environment.ExitCode = 1;
        return;
    }

    Console.WriteLine($"SafeOps Explorer activation: {selectedPaths.Length} selected item(s).");
    foreach (string selectedPath in selectedPaths)
    {
        Console.WriteLine(selectedPath);
    }

    return;
}

if (args is ["--self-test-history"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.HistorySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    DateTimeOffset now = DateTimeOffset.UtcNow;
    var available = new TransactionRecord(Guid.NewGuid(), now, now, OperationType.Move, TransactionStatus.Completed, UndoStatus.Available, """{"text":"Move available"}""");
    var expired = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(1), now.AddSeconds(1), OperationType.Delete, TransactionStatus.Expired, UndoStatus.Expired, """{"text":"Delete expired"}""");
    var nonReversible = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(2), now.AddSeconds(2), OperationType.FolderMerge, TransactionStatus.NonReversible, UndoStatus.NonReversible, """{"text":"Folder merge blocked"}""");
    var failed = new TransactionRecord(Guid.NewGuid(), now.AddSeconds(3), now.AddSeconds(3), OperationType.Replace, TransactionStatus.Failed, UndoStatus.Available, """{"text":"Replace failed"}""");
    transactions.Upsert(available);
    transactions.Upsert(expired);
    transactions.Upsert(nonReversible);
    transactions.Upsert(failed);
    steps.Add(new TransactionStepRecord(Guid.NewGuid(), failed.Id, 1, "Replace", "Failed", "from", "to", null));
    payloads.Upsert(new PayloadRecord(Guid.NewGuid(), available.Id, Path.Combine(root, "payload"), 10, now, now.AddDays(30), false, "Active"));

    using var historyWriter = new StringWriter();
    WriteHistory(transactions, historyWriter, 10);
    string history = historyWriter.ToString();
    foreach (string expected in new[] { "Available", "Expired", "NonReversible", "Failed" })
    {
        if (!history.Contains(expected, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"History output did not include {expected}.");
        }
    }

    using var detailWriter = new StringWriter();
    if (!WriteTransactionDetail(transactions, steps, payloads, failed.Id, detailWriter) ||
        !detailWriter.ToString().Contains("Step 1: Replace [Failed]", StringComparison.Ordinal))
    {
        throw new InvalidOperationException("Transaction detail output did not include failed step state.");
    }

    Console.WriteLine("SafeOps history smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-file-ops"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.Smoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string payloadRoot = Path.Combine(root, "payload-root");

    File.WriteAllText(Path.Combine(root, "delete.txt"), "delete bytes");
    var deleteService = new SafeDeleteService(new PayloadStoreManager(payloadRoot));
    SafeDeletePlan deletePlan = deleteService.Preflight(Path.Combine(root, "delete.txt"));
    deleteService.Execute(deletePlan);
    deleteService.Undo(deletePlan);

    File.WriteAllText(Path.Combine(root, "move.txt"), "move bytes");
    var moveService = new SafeMoveService();
    SafeMovePlan movePlan = moveService.Execute(moveService.Preflight(Path.Combine(root, "move.txt"), Path.Combine(root, "moved.txt")));
    moveService.Undo(movePlan);

    File.WriteAllText(Path.Combine(root, "rename.txt"), "rename bytes");
    var renameService = new SafeRenameService();
    SafeMovePlan renamePlan = renameService.Execute(renameService.Preflight(Path.Combine(root, "rename.txt"), "renamed.txt"));
    renameService.Undo(renamePlan);

    File.WriteAllText(Path.Combine(root, "copy-source.txt"), "copy bytes");
    var copyService = new SafeCopyService(new PayloadStoreManager(payloadRoot));
    SafeCopyPlan copyPlan = copyService.Execute(copyService.Preflight(Path.Combine(root, "copy-source.txt"), Path.Combine(root, "copy-destination.txt")));
    copyService.Undo(copyPlan);

    File.WriteAllText(Path.Combine(root, "replacement.txt"), "replacement bytes");
    File.WriteAllText(Path.Combine(root, "replace-destination.txt"), "original bytes");
    var replaceService = new SafeReplaceService(new PayloadStoreManager(payloadRoot));
    SafeCopyPlan replacePlan = replaceService.Execute(replaceService.Preflight(Path.Combine(root, "replacement.txt"), Path.Combine(root, "replace-destination.txt")));
    replaceService.Undo(replacePlan);

    Console.WriteLine("SafeOps file operation smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-delete"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "journaled.txt");
    File.WriteAllText(source, "journaled bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeDeleteOperationRunner(
        new SafeDeleteService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeDeleteOperationResult result = runner.Run(source);
    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled smoke did not persist both execution and undo steps.");
    }

    Console.WriteLine("SafeOps journaled delete smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-move"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledMoveSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "move-source.txt");
    string destination = Path.Combine(root, "move-destination.txt");
    File.WriteAllText(source, "journaled move bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var runner = new SafeMoveOperationRunner(
        new SafeMoveService(),
        transactions,
        steps);

    SafeMoveOperationResult result = runner.Run(source, destination);
    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled move smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled move smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled move smoke did not persist both execution and undo steps.");
    }

    Console.WriteLine("SafeOps journaled move smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-copy"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledCopySmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "copy-source.txt");
    string destination = Path.Combine(root, "copy-destination.txt");
    File.WriteAllText(source, "journaled copy bytes");
    File.WriteAllText(destination, "original destination bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeCopyOperationRunner(
        new SafeCopyService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeCopyOperationResult result = runner.Run(source, destination);
    if (File.ReadAllText(destination) != "journaled copy bytes")
    {
        throw new InvalidOperationException("Journaled copy smoke did not copy source bytes to the destination.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled copy smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled copy smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (steps.List(transaction.Id).Count != 3)
    {
        throw new InvalidOperationException("Journaled copy smoke did not persist preserve, copy, and undo steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" || File.ReadAllText(destination) != "original destination bytes")
    {
        throw new InvalidOperationException("Journaled copy smoke did not restore the overwritten destination.");
    }

    Console.WriteLine("SafeOps journaled copy smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-replace"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledReplaceSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string replacement = Path.Combine(root, "replacement.txt");
    string destination = Path.Combine(root, "replace-destination.txt");
    File.WriteAllText(replacement, "journaled replacement bytes");
    File.WriteAllText(destination, "original replace bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new SafeReplaceOperationRunner(
        new SafeReplaceService(new PayloadStoreManager(Path.Combine(root, "Payloads"))),
        transactions,
        steps,
        payloads);

    SafeReplaceOperationResult result = runner.Run(replacement, destination);
    if (File.ReadAllText(destination) != "journaled replacement bytes")
    {
        throw new InvalidOperationException("Journaled replace smoke did not replace destination bytes.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled replace smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled replace smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (transaction.OperationType != OperationType.Replace || steps.List(transaction.Id).Count != 3)
    {
        throw new InvalidOperationException("Journaled replace smoke did not persist replace transaction and steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" || File.ReadAllText(destination) != "original replace bytes")
    {
        throw new InvalidOperationException("Journaled replace smoke did not restore the original destination.");
    }

    Console.WriteLine("SafeOps journaled replace smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-rename"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledRenameSmoke", Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(root);
    string source = Path.Combine(root, "rename-source.txt");
    string destination = Path.Combine(root, "rename-destination.txt");
    File.WriteAllText(source, "journaled rename bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var runner = new SafeRenameOperationRunner(
        new SafeRenameService(),
        transactions,
        steps);

    SafeRenameOperationResult result = runner.Run(source, "rename-destination.txt");
    if (File.ReadAllText(destination) != "journaled rename bytes")
    {
        throw new InvalidOperationException("Journaled rename smoke did not rename the source.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled rename smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled rename smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (transaction.OperationType != OperationType.Rename || steps.List(transaction.Id).Count != 2)
    {
        throw new InvalidOperationException("Journaled rename smoke did not persist rename transaction and steps.");
    }

    if (File.ReadAllText(source) != "journaled rename bytes" || File.Exists(destination))
    {
        throw new InvalidOperationException("Journaled rename smoke did not restore the original source name.");
    }

    Console.WriteLine("SafeOps journaled rename smoke test passed.");
    Console.WriteLine(root);
    return;
}

if (args is ["--self-test-journaled-folder-merge"])
{
    string root = Path.Combine(Path.GetTempPath(), "SafeOps.JournaledFolderMergeSmoke", Guid.NewGuid().ToString("N"));
    string source = Path.Combine(root, "source");
    string destination = Path.Combine(root, "destination");
    Directory.CreateDirectory(Path.Combine(source, "nested"));
    Directory.CreateDirectory(destination);
    File.WriteAllText(Path.Combine(source, "nested", "new.txt"), "journaled nested bytes");
    File.WriteAllText(Path.Combine(source, "overwrite.txt"), "journaled overwrite bytes");
    File.WriteAllText(Path.Combine(destination, "overwrite.txt"), "original overwrite bytes");
    File.WriteAllText(Path.Combine(source, "same.txt"), "same bytes");
    File.WriteAllText(Path.Combine(destination, "same.txt"), "same bytes");

    var database = new SafeOpsDatabase(Path.Combine(root, StorageConstants.DatabaseFileName));
    database.Migrate();
    var transactions = new SqliteTransactionRepository(database);
    var steps = new SqliteTransactionStepRepository(database);
    var payloads = new SqlitePayloadRepository(database);
    var runner = new FolderMergeOperationRunner(
        new FolderMergePlanner(),
        new PayloadStoreManager(Path.Combine(root, "Payloads")),
        transactions,
        steps,
        payloads);

    FolderMergeOperationResult result = runner.Run(source, destination);
    if (File.ReadAllText(Path.Combine(destination, "nested", "new.txt")) != "journaled nested bytes" ||
        File.ReadAllText(Path.Combine(destination, "overwrite.txt")) != "journaled overwrite bytes")
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not execute planned changes.");
    }

    runner.Undo(result.Plan);

    TransactionRecord transaction = transactions.Get(result.Transaction.Id)
        ?? throw new InvalidOperationException("Journaled folder merge smoke transaction was not persisted.");
    if (transaction.Status != TransactionStatus.Undone || transaction.UndoStatus != UndoStatus.Undone)
    {
        throw new InvalidOperationException($"Journaled folder merge smoke ended in {transaction.Status}/{transaction.UndoStatus}.");
    }

    if (transaction.OperationType != OperationType.FolderMerge || steps.List(transaction.Id).Count != 4)
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not persist merge transaction and steps.");
    }

    PayloadRecord payload = payloads.ListByTransaction(transaction.Id).Single();
    if (payload.Status != "Restored" ||
        File.Exists(Path.Combine(destination, "nested", "new.txt")) ||
        Directory.Exists(Path.Combine(destination, "nested")) ||
        File.ReadAllText(Path.Combine(destination, "overwrite.txt")) != "original overwrite bytes")
    {
        throw new InvalidOperationException("Journaled folder merge smoke did not restore destination state.");
    }

    Console.WriteLine("SafeOps journaled folder merge smoke test passed.");
    Console.WriteLine(root);
    return;
}

Console.WriteLine("SafeOps developer build");
Console.WriteLine("Exact undo contract: SafeOps reports only owned, verified operation states.");
Console.WriteLine($"Supported operations planned: {string.Join(", ", Enum.GetNames<OperationType>())}");

static string GetLocalAppDataRoot()
{
    return Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "SafeOps");
}

static void WriteHistory(ITransactionRepository transactions, TextWriter writer, int limit)
{
    IReadOnlyList<TransactionRecord> records = transactions.ListRecent(limit);
    if (records.Count == 0)
    {
        writer.WriteLine("SafeOps history is empty.");
        return;
    }

    foreach (TransactionRecord transaction in records)
    {
        writer.WriteLine($"{transaction.Id:D} | {transaction.CreatedAtUtc:O} | {transaction.OperationType} | {transaction.Status} | Undo: {transaction.UndoStatus} | {transaction.Summary}");
    }
}

static bool WriteTransactionDetail(
    ITransactionRepository transactions,
    ITransactionStepRepository steps,
    IPayloadRepository payloads,
    Guid transactionId,
    TextWriter writer)
{
    TransactionRecord? transaction = transactions.Get(transactionId);
    if (transaction is null)
    {
        return false;
    }

    writer.WriteLine($"Transaction: {transaction.Id:D}");
    writer.WriteLine($"Created: {transaction.CreatedAtUtc:O}");
    writer.WriteLine($"Updated: {transaction.UpdatedAtUtc:O}");
    writer.WriteLine($"Operation: {transaction.OperationType}");
    writer.WriteLine($"Status: {transaction.Status}");
    writer.WriteLine($"Undo: {transaction.UndoStatus}");
    writer.WriteLine($"Summary: {transaction.Summary}");

    IReadOnlyList<TransactionStepRecord> storedSteps = steps.List(transactionId);
    writer.WriteLine($"Steps: {storedSteps.Count}");
    foreach (TransactionStepRecord step in storedSteps)
    {
        writer.WriteLine($"Step {step.StepOrder}: {step.StepType} [{step.Status}]");
        writer.WriteLine($"  From: {step.FromPath ?? ""}");
        writer.WriteLine($"  To: {step.ToPath ?? ""}");
        writer.WriteLine($"  Payload: {step.PayloadPath ?? ""}");
    }

    IReadOnlyList<PayloadRecord> storedPayloads = payloads.ListByTransaction(transactionId);
    writer.WriteLine($"Payloads: {storedPayloads.Count}");
    foreach (PayloadRecord payload in storedPayloads)
    {
        writer.WriteLine($"Payload: {payload.Status} | {payload.Bytes} bytes | {payload.Path}");
    }

    return true;
}
