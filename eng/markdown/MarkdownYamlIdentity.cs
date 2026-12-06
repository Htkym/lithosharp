using System;
using Syntamark.Compilation;

namespace Syntamark.Hosting;

// The sealed pair hash identifies the compiled native YAML implementation too.
internal static class MarkdownYamlIdentity
{
    internal const string ProfileId = "native-yaml/1";
    internal const string ParserVersion = "1/c6ffb49e460f994f09393424c605fbd075cd3d3ded13e6964a51144f0c2365dd";

    internal static void RequirePinned() => Require(ProfileId);
    internal static void Require(string expectedProfile)
    {
        if (!string.Equals(expectedProfile, ProfileId, StringComparison.Ordinal)
            || !string.Equals(MdParserVersion.Value, ParserVersion, StringComparison.Ordinal))
            throw new InvalidOperationException("Native Markdown YAML does not match the pinned profile and parser identity.");
    }
}
