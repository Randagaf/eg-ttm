using EgDashboard.OctoMesh;

namespace EgDashboard.OctoMesh.Tests;

public class GraphQlDocumentGuardTests
{
    [Theory]
    [InlineData("query { runtime { energyCommunityConsumer(first: 1) { totalCount } } }")]
    [InlineData("query Named($a: OctoObjectId!) { streamData { coverageFor(rtId: $a) { status } } }")]
    [InlineData("{ runtime { energyCommunityConsumer(first: 1) { totalCount } } }")]
    [InlineData("fragment F on X { a } query { x { ...F } }")]
    [InlineData("# mutation in a comment\nquery { a }")]
    [InlineData("query { a(filter: \"mutation { b }\") }")]
    [InlineData("query { a(text: \"\"\"subscription\nmutation\"\"\") }")]
    [InlineData("query { mutation subscription }")] // field names inside a selection set
    [InlineData("query { a(s: \"escaped \\\" mutation\") }")]
    public void Read_only_documents_are_allowed(string document)
    {
        GraphQlDocumentGuard.EnsureReadOnly(document);
    }

    [Theory]
    [InlineData("mutation { a }")]
    [InlineData("mutation Delete($id: ID!) { delete(id: $id) }")]
    [InlineData("subscription { changes }")]
    [InlineData("query A { a } mutation B { b }")]
    [InlineData("  \n# comment\n mutation { a }")]
    public void Write_and_subscription_documents_are_refused(string document)
    {
        var ex = Assert.Throws<OctoMeshException>(() => GraphQlDocumentGuard.EnsureReadOnly(document));

        Assert.Equal(OctoMeshErrorKind.Rejected, ex.Kind);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Empty_documents_are_refused(string document)
    {
        Assert.Throws<OctoMeshException>(() => GraphQlDocumentGuard.EnsureReadOnly(document));
    }
}
