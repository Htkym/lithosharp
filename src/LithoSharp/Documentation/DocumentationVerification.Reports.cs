using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Globalization;
using System.Xml;
using LithoSharp.Build;
using LithoSharp.Content;
using LithoSharp.Diagnostics;
using Syntamark.Compilation;

namespace LithoSharp.Documentation;

internal static partial class DocumentationVerification
{
    internal static SnippetExecutionSummary InspectSnippetExecutionReports(string directory, int exitCode,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (exitCode is not (0 or 8))
            return new(DocumentSnippetVerificationState.Failure, $"The explicitly selected test command failed (exit {exitCode}).");
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var files = Directory.EnumerateFiles(directory, "*.trx", SearchOption.TopDirectoryOnly).Take(65).ToArray();
            if (files.Length == 0 || files.Length > 64)
                return Unavailable("TRX execution reports are missing or exceed the supported report-count limit.");
            long passed = 0;
            long skipped = 0;
            var executions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var stream = BuildInputFingerprint.OpenVerifiedContainedRead(directory, file);
                if (stream.Length > 16 * 1024 * 1024)
                    return Unavailable("TRX execution evidence exceeds its reading limit.");
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 16 * 1024 * 1024,
                    IgnoreComments = true,
                    IgnoreProcessingInstructions = true,
                });
                const string trxNamespace = "http://microsoft.com/schemas/VisualStudio/TeamTest/2010";
                reader.MoveToContent();
                if (reader.LocalName != "TestRun" || reader.NamespaceURI != trxNamespace)
                    return Unavailable("The test report is not a supported TRX execution report.");
                long records = 0, recordPassed = 0, recordSkipped = 0;
                long total = -1, executed = -1, countedPassed = -1, countedSkipped = -1;
                var counters = 0;
                var summaries = 0;
                var summaryOutcome = string.Empty;
                var section = string.Empty;
                var failed = false;
                var unknown = false;
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (reader.NodeType != XmlNodeType.Element || reader.NamespaceURI != trxNamespace)
                        continue;
                    if (reader.Depth == 1)
                        section = reader.LocalName;
                    if (reader.LocalName == "UnitTestResult")
                    {
                        if (reader.Depth != 2 || section != "Results" || reader.GetAttribute("executionId") is not { Length: > 0 } id
                            || !executions.Add(id))
                            return Unavailable("TRX execution records are nested, duplicated or lack execution identities.");
                        records++;
                        switch (reader.GetAttribute("outcome"))
                        {
                            case "Passed":
                                recordPassed++;
                                break;
                            case "NotExecuted":
                                recordSkipped++;
                                break;
                            case "Failed" or "Error" or "Timeout" or "Aborted" or "NotRunnable" or "Disconnected" or "PassedButRunAborted":
                                failed = true;
                                break;
                            default:
                                unknown = true;
                                break;
                        }
                    }
                    else if (reader.LocalName == "ResultSummary" && reader.Depth == 1)
                    {
                        summaries++;
                        summaryOutcome = reader.GetAttribute("outcome") ?? string.Empty;
                    }
                    else if (reader.LocalName == "Counters" && reader.Depth == 2)
                    {
                        if (section != "ResultSummary")
                            return Unavailable("TRX counters are outside their result summary.");
                        counters++;
                        total = Counter("total");
                        executed = Counter("executed");
                        countedPassed = Counter("passed");
                        countedSkipped = Counter("notExecuted");
                        foreach (var name in new[] { "failed", "error", "timeout", "aborted", "notRunnable", "disconnected", "passedButRunAborted" })
                        {
                            var count = OptionalCounter(name);
                            failed |= count > 0;
                            unknown |= count < 0;
                        }
                        foreach (var name in new[] { "inconclusive", "warning", "completed", "inProgress", "pending" })
                            unknown |= OptionalCounter(name) != 0;
                    }
                }
                if (failed || summaryOutcome is "Failed" or "Error" or "Timeout" or "Aborted" or "NotRunnable" or "Disconnected")
                    return new(DocumentSnippetVerificationState.Failure, "The TRX execution evidence records failed tests or an aborted run.");
                if (unknown || summaries != 1 || counters != 1 || summaryOutcome is not ("Completed" or "Passed" or "NotExecuted")
                    || summaryOutcome == "NotExecuted" && recordPassed != 0
                    || total != records || executed < 0 || executed > total || countedPassed > executed
                    || recordPassed != countedPassed || recordSkipped != countedSkipped
                    || recordPassed + recordSkipped != records || executed != recordPassed)
                    return Unavailable("TRX execution evidence is incomplete or its results and counters disagree.");
                if (records == 0)
                    return Unavailable("No selected tests were executed in a reported test run; the snippet was not verified.");
                passed = checked(passed + recordPassed);
                skipped = checked(skipped + recordSkipped);

                long Counter(string name) => long.TryParse(reader.GetAttribute(name), NumberStyles.None,
                    CultureInfo.InvariantCulture, out var value) ? value : -1;
                long OptionalCounter(string name) => reader.GetAttribute(name) is null ? 0 : Counter(name);
            }
            if (skipped > 0)
                return new(DocumentSnippetVerificationState.Skipped, passed == 0
                    ? "All explicitly selected tests were skipped; the snippet was not verified."
                    : "Some explicitly selected tests were skipped; the selection did not fully verify the snippet.");
            if (exitCode != 0)
                return Unavailable("The runner reported no executed tests; passed records alone do not verify this run.");
            return passed > 0
                ? new(DocumentSnippetVerificationState.Success, $"TRX evidence confirms {passed} explicitly selected tests passed for these exact declared inputs.")
                : Unavailable("No selected tests were executed; the snippet was not verified.");
        }
        catch (Exception exception) when (SnippetCaptureError(exception) || exception is XmlException or OverflowException)
        {
            return Unavailable("TRX execution evidence could not be verified: " + exception.Message);
        }

        static SnippetExecutionSummary Unavailable(string message) => new(DocumentSnippetVerificationState.NotRun, message);
    }

    private sealed class SnippetExecutionEvidence : IDisposable
    {
        internal string Directory { get; } = SiteFiles.CreateTemporaryDirectory("ds-");

        public void Dispose()
        {
            try
            {
                DeleteOwned(Directory);
            }
            catch (Exception exception) when (SnippetCaptureError(exception))
            {
            }
        }

        private void DeleteOwned(string path)
        {
            SiteFiles.EnsureContainedPathHasNoNameSurrogateReparsePoints(Path.GetPathRoot(Directory)!, path);
            var relative = Path.GetRelativePath(Directory, path);
            if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidOperationException("Snippet evidence cleanup escaped its owned directory.");
            foreach (var entry in System.IO.Directory.EnumerateFileSystemEntries(path))
            {
                var attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if ((attributes & FileAttributes.Directory) != 0)
                        System.IO.Directory.Delete(entry, recursive: false);
                    else
                        File.Delete(entry);
                }
                else if ((attributes & FileAttributes.Directory) != 0)
                    DeleteOwned(entry);
                else
                    File.Delete(entry);
            }
            System.IO.Directory.Delete(path, recursive: false);
        }
    }

    private static bool SnippetCaptureError(Exception exception) => exception is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or System.ComponentModel.Win32Exception;
}
