using LithoSharp.Build;
using LithoSharp.Configuration;
using LithoSharp.Content;
using LithoSharp.Documentation;

namespace LithoSharp.Tests;

public sealed class ApiReferenceSymbolTests
{
    [Test]
    public async Task ExplicitAssemblyMapsResolveInheritedDocumentationAndExactOverloads()
    {
        using var workspace = new TemporaryWorkspace();
        const string baseId = "M:Base.Box`1.Get(System.Int32)";
        const string methodId = "M:Library.Box`1.Get(System.Int32)";
        const string overloadId = "M:Library.Box`1.Get(System.String)";
        const string externalId = "T:System.String";
        var baseInput = await Xml(workspace, "base", "base", """
            <doc><members><member name="M:Base.Box`1.Get(System.Int32)"><summary>Reads <see cref="T:System.String"/> at <paramref name="originalIndex"/>.</summary><param name="originalIndex">The item index.</param><returns>The selected item.</returns><remarks>Inherited details.</remarks></member></members></doc>
            """);
        var input = await Xml(workspace, "library", "library", """
            <doc><members><member name="M:Library.Box`1.Get(System.Int32)"><inheritdoc/><remarks>Local details.</remarks></member></members></doc>
            """);
        var other = await Xml(workspace, "other", "library", """
            <doc><members><member name="M:Library.Box`1.Get(System.String)"><summary>Reads by name.</summary></member></members></doc>
            """);
        other = other with { Variant = other.Variant with { InputDirectory = Path.Combine(workspace.Root, "other-assembly") } };
        var inputs = new List<(ApiReferenceInput, ApiAssemblySource?)>();
        var external = new DocumentKey("framework", "10", "en", externalId);
        inputs.Add((baseInput, new("Base", [new(baseId, "public virtual T Get(int originalIndex)", ApiVisibility.Public) { Parameters = [new("originalIndex", "int")] }], new Dictionary<string, DocumentKey> { [externalId] = external })));
        inputs.Add((input, new("Library", [new(methodId, "public override T Get(int index)", ApiVisibility.Public)
        {
            Parameters = [new("index", "int")], ReturnType = "T", GenericConstraints = ["where T : class"],
            Inheritance = [externalId], InheritDocId = baseId, SourcePath = "Box.cs"
        }], new Dictionary<string, DocumentKey> { [baseId] = new("base", "v1", "en", baseId), [externalId] = external })));
        inputs.Add((other, new("Other", [new(overloadId, "public T Get(string name)", ApiVisibility.Public)], new Dictionary<string, DocumentKey>())));
        var members = Read(inputs, external);
        var member = members[new("library", "v1", "en", methodId)];
        await Assert.That(member.AssemblyName).IsEqualTo("Library");
        await Assert.That(member.Symbol!.SourcePath).IsEqualTo("Box.cs");
        await Assert.That(member.BodyHtml).Contains("public override T Get(int index)");
        await Assert.That(member.BodyHtml).Contains("The item index.");
        await Assert.That(member.BodyHtml).Contains("The selected item.");
        await Assert.That(member.BodyHtml).Contains("at <code>index</code>");
        await Assert.That(member.BodyHtml).DoesNotContain("originalIndex");
        await Assert.That(member.BodyHtml.Split("The item index.", StringSplitOptions.None).Length).IsEqualTo(2);
        await Assert.That(member.BodyHtml).Contains("where T : class");
        await Assert.That(member.BodyHtml).Contains("https://example.test/string");
        await Assert.That(member.BodyHtml).Contains("Local details.");
        await Assert.That(member.BodyHtml).DoesNotContain("Inherited details.");
    }

    [Test]
    public async Task NestedInheritdocAndSymbolOnlyMembersKeepUnavailableInformationExplicit()
    {
        using var workspace = new TemporaryWorkspace();
        var input = await Xml(workspace, "nested", "library", """
            <doc><members><member name="T:Base"><summary>Base summary.</summary></member><member name="T:Child"><inheritdoc cref="T:Base"/><summary>Prefix <inheritdoc/></summary></member></members></doc>
            """);
        var inputs = new List<(ApiReferenceInput, ApiAssemblySource?)>();
        inputs.Add((input, new("Library", [new("T:Undocumented", "public class Undocumented", ApiVisibility.Public)], new Dictionary<string, DocumentKey>())));
        var members = Read(inputs);
        await Assert.That(members[new("library", "v1", "en", "T:Child")].Summary).IsEqualTo("Prefix Base summary.");
        await Assert.That(members[new("library", "v1", "en", "T:Base")].Symbol is null).IsTrue();
        await Assert.That(members[new("library", "v1", "en", "T:Undocumented")].Summary).IsEqualTo("");
        await Assert.That(members[new("library", "v1", "en", "T:Undocumented")].BodyHtml).Contains("public class Undocumented");
    }

    [Test]
    public async Task CyclicAndUnresolvedReferencesIdentifyTheMemberAndSource()
    {
        using var workspace = new TemporaryWorkspace();
        var cases = new[]
        {
            ("<member name=\"T:A\"><inheritdoc cref=\"T:B\"/></member><member name=\"T:B\"><inheritdoc cref=\"T:A\"/></member>", "Cyclic inheritdoc"),
            ("<member name=\"T:A\"><inheritdoc cref=\"T:Missing\"/></member>", "Unresolved inheritdoc"),
            ("<member name=\"T:A\"><summary><see cref=\"T:Missing\"/></summary></member>", "Unresolved API reference"),
            ("<member name=\"T:A\"><inheritdoc/></member>", "supply an exact cref"),
            ("<member name=\"T:A\"><inheritdoc cref=\"T:B\"/><inheritdoc cref=\"T:C\"/><summary><inheritdoc/></summary></member><member name=\"T:B\"><summary>B.</summary></member><member name=\"T:C\"><summary>C.</summary></member>", "Ambiguous inheritdoc")
        };
        foreach (var (xml, expected) in cases)
        {
            var input = await Xml(workspace, "invalid", "library", "<doc><members>" + xml + "</members></doc>");
            var inputs = new List<(ApiReferenceInput, ApiAssemblySource?)>();
            inputs.Add((input, null));
            ArgumentException? failure = null;
            try
            {
                Read(inputs);
            }
            catch (ArgumentException error)
            {
                failure = error;
            }
            await Assert.That(failure is not null).IsTrue();
            await Assert.That(failure!.Message).Contains(expected);
            await Assert.That(failure.Message).Contains("T:A");
            await Assert.That(failure.Message).Contains(input.FilePath);
        }
    }

    [Test]
    public async Task DifferencesSeparateDocumentationFromSignatureVisibilityAndObsoleteInformation()
    {
        var before = new ApiMember("M:Box.Get", "Get", "Before", "<p>Before</p>")
        { Symbol = new("M:Box.Get", "public string Get()", ApiVisibility.Public) { ReturnType = "string" } };
        var documentation = before with { Summary = "After", BodyHtml = "<p>After</p>" };
        await Assert.That(ApiReferenceSite.Compare([before], [documentation]).Select(change => change.Kind)).IsEquivalentTo(new[] { "documentation" });
        var after = before with
        {
            Deprecated = true,
            Symbol = new("M:Box.Get", "protected object Get()", ApiVisibility.Protected) { ReturnType = "object", ObsoleteMessage = "Use Read." }
        };
        await Assert.That(ApiReferenceSite.Compare([before], [after]).Select(change => change.Kind)).IsEquivalentTo(new[] { "signature", "visibility", "deprecated" });
        await Assert.That(ApiReferenceSite.Compare([before], [before with { Symbol = null }]).Select(change => change.Kind)).IsEquivalentTo(new[] { "symbol-information" });
        var unreportedReturn = before with { Symbol = new("M:Box.Get", "public string Get()", ApiVisibility.Public) };
        await Assert.That(ApiReferenceSite.Compare([before], [unreportedReturn]).Select(change => change.Kind)).IsEquivalentTo(new[] { "symbol-information" });
        var originalValues = new ApiMember(before.Id, before.Title, before.Summary, before.BodyHtml, before.Deprecated);
        await Assert.That(originalValues == before).IsTrue();
        await Assert.That(originalValues.GetHashCode()).IsEqualTo(before.GetHashCode());
    }

    [Test]
    public async Task VersionedLinksDoNotProduceFalseDocumentationDifferencesAndObsoleteMessagesStaySeparate()
    {
        using var workspace = new TemporaryWorkspace();
        var input = await Xml(workspace, "versions", "library", """
            <doc><members><member name="T:Box"><summary>See <see cref="T:Item"/>.</summary><obsolete>Use Item.</obsolete></member><member name="T:Item"><summary>An item.</summary></member></members></doc>
            """);
        var inputs = new List<(ApiReferenceInput, ApiAssemblySource?)>();
        inputs.Add((input, null));
        inputs.Add((input with { Variant = input.Variant with { Version = "v2", RoutePrefix = "api/v2" } }, null));
        var members = Read(inputs);
        var before = members[new("library", "v1", "en", "T:Box")];
        var after = members[new("library", "v2", "en", "T:Box")];
        await Assert.That(ApiReferenceSite.Compare([before], [after]).Count).IsEqualTo(0);
        await File.WriteAllTextAsync(input.FilePath, (await File.ReadAllTextAsync(input.FilePath)).Replace("Use Item.", "Use NewBox.", StringComparison.Ordinal));
        members = Read(inputs);
        var changed = members[new("library", "v1", "en", "T:Box")];
        await Assert.That(ApiReferenceSite.Compare([before], [changed]).Select(change => change.Kind)).IsEquivalentTo(new[] { "obsolete" });
        var edited = before with { BodyHtml = "<p>A corrected explanation.</p>" };
        await Assert.That(ApiReferenceSite.Compare([before], [edited]).Select(change => change.Kind)).IsEquivalentTo(new[] { "documentation" });
        var originalValues = new ApiMember(before.Id, before.Title, before.Summary, before.BodyHtml, before.Deprecated);
        await Assert.That(ApiReferenceSite.Compare([before], [originalValues]).Count).IsEqualTo(0);
    }

    private static async Task<ApiReferenceInput> Xml(TemporaryWorkspace workspace, string file, string collection, string xml)
    {
        var path = Path.Combine(workspace.Root, file + ".xml");
        await File.WriteAllTextAsync(path, xml);
        return new(collection, new("v1", "en", workspace.Root, "api/" + collection), path);
    }
    private static Dictionary<DocumentKey, ApiMember> Read(
        List<(ApiReferenceInput Input, ApiAssemblySource? Source)> inputs, DocumentKey? external = null)
    {
        var reader = new ApiXmlReferenceReader(inputs.Select(item =>
            (item.Input, File.ReadAllBytes(item.Input.FilePath), item.Source)));
        return reader.Read(key => key == external ? SiteUrl.FromAbsolute("https://example.test/string")
            : reader.Entries.Any(entry => entry.Key == key) ? SiteUrl.FromAbsolute($"https://example.test/{key.Version}/") : null)
            .ToDictionary();
    }
}
