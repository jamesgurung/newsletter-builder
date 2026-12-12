using System.Net;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.AI;

[Trait("Category", "Integration")]
[Trait("Feature", "AI")]
public class AuthoringTests(AppFactory factory)
{
  [Fact]
  public async Task WriteArticle_ContributorSuppliesNotes_ReturnsStructuredDraft()
  {
    using var scope = factory.Tables();
    scope.Ai.Output.Enqueue("""{"headline":"The science fair","body":["Year 7 built robots.","Parents joined in."]}""");
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PostAsJsonAsync("/api/aiwrite", new
    {
      headline = "Science fair", content = "Robots and families", paragraphs = 2, identifier = "student-reporter"
    }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var draft = await response.Content.ReadFromJsonAsync<AIArticleResponse>(TestContext.Current.CancellationToken);
    Assert.Equal("The science fair", draft.Headline);
    Assert.Equal(["Year 7 built robots.", "Parents joined in."], draft.Body);
    var request = Assert.Single(scope.Ai.Requests);
    Assert.False(request.GetProperty("store").GetBoolean());
    var input = request.GetProperty("input")[1].GetProperty("content")[0].GetProperty("text").GetString();
    Assert.Contains("Science fair", input);
    Assert.Contains("Robots and families", input);
    Assert.Contains("exactly 2 paragraphs", input);
  }

  [Fact]
  public async Task RequestFeedback_TwoPassResponse_StreamsGrammarThenStyle()
  {
    using var scope = factory.Tables();
    scope.Ai.Streams.Enqueue(["* Spelling", " is correct."]);
    scope.Ai.Streams.Enqueue(["* Try a shorter headline."]);
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PostAsJsonAsync("/api/aifeedback", new
    {
      headline = "Science news", content = "Students built robots.", identifier = "student-reporter"
    }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/plain; charset=utf-8", response.Content.Headers.ContentType.ToString());
    Assert.Equal("* Spelling is correct.\n* Try a shorter headline.", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }
}
