using LithoSharp.Build;

namespace LithoSharp.Tests;

public sealed class BuildInputTests
{
    [Test]
    public async Task Identifiers_AreNormalizedAndUseOrdinalEquality()
    {
        var composedNode = new BuildNodeId("caf\u00e9");
        var decomposedNode = new BuildNodeId("cafe\u0301");
        var lowerArtifact = new BuildArtifactId("artifact");
        var upperArtifact = new BuildArtifactId("Artifact");

        await Assert.That(composedNode.Equals(decomposedNode)).IsTrue();
        await Assert.That(lowerArtifact.Equals(upperArtifact)).IsFalse();
        await Assert.That(() => new BuildNodeId(" node"))
            .Throws<ArgumentException>();
        await Assert.That(() => new BuildArtifactId(""))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task Values_PreserveCodePoints()
    {
        const string decomposed = "e\u0301";
        const string composed = "\u00E9";
        var decomposedInput = BuildInput.FromValue("title", decomposed);
        var composedInput = BuildInput.FromValue("title", composed);
        var decomposedConfiguration = BuildInput.FromConfiguration("title", decomposed);
        var composedConfiguration = BuildInput.FromConfiguration("title", composed);

        await Assert.That(decomposedInput.Value).IsEqualTo(decomposed);
        await Assert.That(composedInput.Value).IsEqualTo(composed);
        await Assert.That(decomposedInput.Value).IsNotEqualTo(composedInput.Value);
        await Assert.That(decomposedConfiguration.Value).IsEqualTo(decomposed);
        await Assert.That(composedConfiguration.Value).IsEqualTo(composed);
    }

    [Test]
    public async Task FingerprintedFileAndCollectionInputs_PreservePayload()
    {
        const string before = "\0e\u0301\r\n";
        var file = BuildInput.FromFile("content/post.md", before);
        var collection = BuildInput.FromCollection("posts", before);
        await Assert.That(file.Value).IsEqualTo(before);
        await Assert.That(collection.Value).IsEqualTo(before);
        await Assert.That(() => BuildInput.FromFile("content/post.md", ""))
            .Throws<ArgumentException>();
        await Assert.That(() => BuildInput.FromCollection("posts", ""))
            .Throws<ArgumentException>();
    }

    [Test]
    public async Task ConstructorCopiesInputsAndDependencies()
    {
        var dependencies = new List<BuildNodeId> { new("dependency") };
        var inputs = new List<BuildInput> { BuildInput.FromValue("body", "before") };
        var node = new BuildNode(new BuildNodeId("owner"), inputs, dependencies);
        inputs.Clear();
        dependencies.Clear();
        await Assert.That(node.Inputs.Single().Value).IsEqualTo("before");
        await Assert.That(node.Dependencies.Single().Value).IsEqualTo("dependency");
    }
}
