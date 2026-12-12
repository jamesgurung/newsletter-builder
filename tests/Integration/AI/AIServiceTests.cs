using System.Text.Json;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.AI;

[Collection(StandaloneStorageCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Infrastructure", "InProcess")]
[Trait("Feature", "AI")]
public sealed class AIServiceTests : IDisposable
{
  private static readonly string[] ExpectedChunks = ["* Check", " spelling.", "\n", "* Shorten the title."];

  private readonly AiSandbox ai = new();
  private readonly IDisposable install;

  public AIServiceTests() => install = AiSandbox.Install(ai);
  public void Dispose() => install.Dispose();

  [Theory]
  [InlineData("people", "Student with robot.", "Student with robot")]
  [InlineData("student work", "A model robot", "A model robot")]
  [InlineData("other", "A logo.", "invalid")]
  public async Task DescribePhoto_ClassifiedSubject_ReturnsCaptionOrRejectsImage(string subject, string altText, string expected)
  {
    ai.Output.Enqueue(JsonSerializer.Serialize(new { subject, altText }));

    var caption = await AIService.DescribePhotoAsync(new Uri("https://photos.example.test/photo.jpg"), "Science fair", "student-reporter");

    Assert.Equal(expected, caption);
    var input = Assert.Single(ai.Requests).GetProperty("input")[1].GetProperty("content");
    Assert.Equal("https://photos.example.test/photo.jpg", input[1].GetProperty("image_url").GetString());
  }

  [Fact]
  public async Task WriteArticle_MalformedProviderContent_RaisesJsonError()
  {
    ai.Output.Enqueue("unstructured draft");

    await Assert.ThrowsAsync<JsonException>(() => AIService.WriteArticleAsync("Fair", "Robots", 2, "student-reporter"));
  }

  [Fact]
  public async Task RequestFeedback_GrammarArrivesInChunks_PassesCompleteGrammarFeedbackToStyleReview()
  {
    ai.Streams.Enqueue(["* Check", "", " spelling."]);
    ai.Streams.Enqueue(["", "* Shorten the title."]);

    var chunks = await AIService.RequestArticleFeedbackAsync("Fair", "Robots", "student-reporter")
      .ToListAsync(TestContext.Current.CancellationToken);

    Assert.Equal(ExpectedChunks, chunks);
    var followup = ai.Requests[1].GetProperty("input");
    Assert.Equal("assistant", followup[2].GetProperty("role").GetString());
    Assert.Contains("* Check spelling.", followup[2].GetRawText());
  }
}
