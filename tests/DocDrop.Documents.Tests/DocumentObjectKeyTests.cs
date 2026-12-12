using DocDrop.Documents;

namespace DocDrop.Documents.Tests;

public class DocumentObjectKeyTests
{
    [Test]
    public void Format_places_the_document_under_the_owner_prefix()
    {
        var id = Guid.Parse("8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22");

        Assert.That(DocumentObjectKey.Format("user-1", id), Is.EqualTo("uploads/user-1/8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22"));
    }

    [Test]
    public void Format_and_TryParse_round_trip()
    {
        var id = Guid.NewGuid();

        var parsed = DocumentObjectKey.TryParse(DocumentObjectKey.Format("owner", id), out var owner, out var documentId);

        Assert.Multiple(() =>
        {
            Assert.That(parsed, Is.True);
            Assert.That(owner, Is.EqualTo("owner"));
            Assert.That(documentId, Is.EqualTo(id));
        });
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("other/user/8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22")]
    [TestCase("uploads/8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22")]
    [TestCase("uploads/user/not-a-guid")]
    [TestCase("uploads/user/extra/8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22")]
    [TestCase("uploads//8a3c1d9e-4b6f-4d66-8b52-1e1f9c4a9b22")]
    public void TryParse_rejects_keys_outside_the_contract(string? key)
    {
        Assert.That(DocumentObjectKey.TryParse(key, out _, out _), Is.False);
    }

    [Test]
    public void Format_rejects_owner_ids_that_would_escape_the_prefix()
    {
        Assert.Throws<ArgumentException>(() => DocumentObjectKey.Format("a/b", Guid.NewGuid()));
    }
}
