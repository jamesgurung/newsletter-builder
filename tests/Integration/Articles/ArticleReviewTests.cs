using System.Net;
using NewsletterBuilder.Tests.Infrastructure;
using static NewsletterBuilder.Tests.Infrastructure.ArticleData;

namespace NewsletterBuilder.Tests.Integration.Articles;

[Trait("Category", "Integration")]
[Trait("Feature", "Articles")]
public class ArticleReviewTests(AppFactory factory)
{
  [Theory]
  [InlineData("submit", Roles.Contributor, false, false, true, false)]
  [InlineData("approve", Roles.Editor, true, false, true, true)]
  [InlineData("unapprove", Roles.Editor, true, true, true, false)]
  [InlineData("unsubmit", Roles.Editor, true, false, false, false)]
  public async Task ReviewArticle_CurrentVersion_PersistsTransitionAndReturnsNewVersion(string action, string role, bool submitted, bool approved, bool expectSubmitted, bool expectApproved)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync(submitted: submitted, approved: approved);
    using var client = await factory.ClientAsync(role, role == Roles.Editor ? "editor" : "sam");

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/{action}", new { ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var saved = await new TableService().GetArticleAsync(Key);
    Assert.Equal(expectSubmitted, saved.IsSubmitted);
    Assert.Equal(expectApproved, saved.IsApproved);
    Assert.NotEqual(article.ETag, saved.ETag);
    Assert.Equal(saved.ETag.ToString(), await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData("submit")]
  [InlineData("unsubmit")]
  [InlineData("approve")]
  [InlineData("unapprove")]
  public async Task ReviewArticle_StaleVersion_RejectsTransition(string action)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync(submitted: action != "submit", approved: action == "unapprove");
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/{action}", new { ETag = "old" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal(article.ETag, (await new TableService().GetArticleAsync(Key)).ETag);
  }

  [Theory]
  [InlineData("submit", "unassigned")]
  [InlineData("unsubmit", "alex")]
  [InlineData("approve", "alex")]
  [InlineData("unapprove", "alex")]
  public async Task ReviewArticle_ContributorWithoutPermission_LeavesStateUnchanged(string action, string username)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync(submitted: action != "submit", approved: action == "unapprove");
    using var client = await factory.ClientAsync(Roles.Contributor, username);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/{action}", new { ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    Assert.Equal(article.ETag, (await new TableService().GetArticleAsync(Key)).ETag);
  }

  [Fact]
  public async Task ApproveArticle_MissingContent_ExplainsRejection()
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync(content: null);
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/approve", new { ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("Article content is missing.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.False((await new TableService().GetArticleAsync(Key)).IsApproved);
  }

  [Theory]
  [InlineData("submit")]
  [InlineData("unsubmit")]
  [InlineData("approve")]
  [InlineData("unapprove")]
  public async Task ReviewArticle_UnknownArticle_ReturnsNotFound(string action)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/{action}", new { ETag = "old" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Equal("Article not found.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }
}
