using System.Text.Json;

namespace LithoSharp.Tests;

public static class CiTestProgress
{
    private static readonly Lock WriteLock = new();
    private static readonly string? Directory = Environment.GetEnvironmentVariable("LITHOSHARP_CI_TEST_PROGRESS");
    private static bool _writeFailed;

    [BeforeEvery(HookType.Test)]
    public static void Started(TestContext context) => Record(context, "started");

    [AfterEvery(HookType.Test)]
    public static void Ended(TestContext context) => Record(context, "ended");

    private static void Record(TestContext context, string phase)
    {
        if (string.IsNullOrEmpty(Directory))
            return;

        lock (WriteLock)
        {
            if (_writeFailed)
                return;

            var details = context.Metadata.TestDetails;
            var entry = JsonSerializer.Serialize(new
            {
                phase,
                id = context.Id,
                method = $"{details.ClassType.FullName}.{details.MethodName}",
                at = DateTimeOffset.UtcNow,
            });
            try
            {
                File.AppendAllText(Path.Combine(Directory, $"{Environment.ProcessId}.jsonl"), entry + "\n");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                _writeFailed = true;
                Console.Error.WriteLine($"CI test progress record failed: {exception.GetType().Name}");
            }
        }
    }
}
