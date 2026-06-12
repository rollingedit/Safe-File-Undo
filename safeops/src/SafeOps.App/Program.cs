using SafeOps.Core;

if (args is ["--health"])
{
    Console.WriteLine("SafeOps health: managed core loaded.");
    return;
}

Console.WriteLine("SafeOps developer build");
Console.WriteLine("Exact undo contract: SafeOps never guesses what undo will do.");
Console.WriteLine($"Supported operations planned: {string.Join(", ", Enum.GetNames<OperationType>())}");
