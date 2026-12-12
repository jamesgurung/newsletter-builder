using System.Net;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;
using static NewsletterBuilder.Tests.Infrastructure.ArticleData;

namespace NewsletterBuilder.Tests.Integration.Articles;

[Trait("Category", "Integration")]
[Trait("Feature", "Articles")]
public class ArticlePlacementTests(AppFactory factory)
{
  private const string Destination = "2040-03-16";

  [Theory]
  [InlineData("", "music,sport")]
  [InlineData(",,,", "music,,,sport,")]
  public async Task MoveArticle_ValidOrders_RelocatesDraftAndImagesAndInvalidatesBothPublications(string sourceOrder, string destinationOrder)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    var blobs = new BlobService();
    await CreateIssueAsync(order: "music");
    await CreateIssueAsync(Destination, "sport");
    await CreateArticleAsync(Destination + "_sport");
    await CreateArticleAsync();
    var photo = new byte[] { 1, 2, 3 };
    using var stream = new MemoryStream(photo);
    await blobs.UploadImageAsync(Key, "photo.jpg", stream);
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/move", new { Destination, sourceOrder, destinationOrder }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Null(await tables.GetArticleAsync(Key));
    var moved = await tables.GetArticleAsync(Destination + "_music");
    Assert.Equal(Draft, moved.Content);
    Assert.Equal("alex,sam", moved.Contributors);
    Assert.False(await blobs.ImageExistsAsync(Key, "photo.jpg"));
    Assert.Equal(photo, await blobs.DownloadImageAsync(moved.RowKey, "photo.jpg"));
    var source = await tables.GetNewsletterAsync(Date);
    var destination = await tables.GetNewsletterAsync(Destination);
    Assert.Equal("", source.ArticleOrder);
    Assert.Equal("music,sport", destination.ArticleOrder);
    Assert.Null(source.LastPublished);
    Assert.Null(destination.LastPublished);
  }

  [Theory]
  [InlineData("2040-03-23", "", "music", "Destination does not exist.")]
  [InlineData(Destination, "music", "music", "Invalid source order.")]
  [InlineData(Destination, "", "", "Invalid destination order.")]
  public async Task MoveArticle_InvalidDestinationOrOrder_LeavesDraftInSourceIssue(string destination, string sourceOrder, string destinationOrder, string expected)
  {
    using var scope = factory.Tables();
    await CreateIssueAsync(order: "music");
    await CreateIssueAsync(Destination);
    var article = await CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync($"/api/articles/{Key}/move", new { destination, sourceOrder, destinationOrder }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(expected, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    var tables = new TableService();
    Assert.Equal(article.ETag, (await tables.GetArticleAsync(Key)).ETag);
    Assert.Null(await tables.GetArticleAsync(destination + "_music"));
    Assert.Equal(Published, (await tables.GetNewsletterAsync(Date)).LastPublished);
    Assert.Equal(Published, (await tables.GetNewsletterAsync(Destination)).LastPublished);
  }

  [Theory]
  [InlineData(Roles.Contributor, "alex", "sport")]
  [InlineData(Roles.Editor, "editor", "sport")]
  [InlineData(Roles.Editor, "editor", ",,sport,,")]
  public async Task DeleteArticle_OwnerOrEditor_RemovesArticlePhotosAndHashes(string role, string username, string order)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    var blobs = new BlobService();
    await CreateIssueAsync(order: "music,sport");
    await CreateArticleAsync();
    await CreateArticleAsync(Date + "_sport");
    using var stream = new MemoryStream([4, 5, 6]);
    await blobs.UploadImageAsync(Key, "obsolete.jpg", stream);
    await tables.UpsertImageHashAsync(new StoredImageHash { RowKey = "obsolete.jpg", Sha256 = "test-hash" });
    using var client = await factory.ClientAsync(role, username);

    var response = await client.DeleteAsync($"/api/articles/{Key}?order={order}", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Null(await tables.GetArticleAsync(Key));
    Assert.NotNull(await tables.GetArticleAsync(Date + "_sport"));
    var issue = await tables.GetNewsletterAsync(Date);
    Assert.Equal("sport", issue.ArticleOrder);
    Assert.Null(issue.LastPublished);
    Assert.False(await blobs.ImageExistsAsync(Key, "obsolete.jpg"));
    Assert.Empty(await tables.ListImageHashesAsync());
  }

  [Theory]
  [InlineData("sam", "sport", HttpStatusCode.Forbidden)]
  [InlineData("alex", "unknown", HttpStatusCode.BadRequest)]
  public async Task DeleteArticle_InvalidOwnerOrOrder_PreservesArticleAndPublication(string username, string order, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    await CreateIssueAsync(order: "music,sport");
    await CreateArticleAsync();
    await CreateArticleAsync(Date + "_sport");
    using var client = await factory.ClientAsync(Roles.Contributor, username);

    var response = await client.DeleteAsync($"/api/articles/{Key}?order={order}", TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var tables = new TableService();
    Assert.NotNull(await tables.GetArticleAsync(Key));
    var issue = await tables.GetNewsletterAsync(Date);
    Assert.Equal("music,sport", issue.ArticleOrder);
    Assert.Equal(Published, issue.LastPublished);
  }

  [Theory]
  [InlineData(false, HttpStatusCode.NotFound, "Article not found.")]
  [InlineData(true, HttpStatusCode.BadRequest, "Source does not exist.")]
  public async Task MoveArticle_MissingArticleOrSource_PreservesDestination(bool orphan, HttpStatusCode status, string message)
  {
    using var scope = factory.Tables();
    await CreateIssueAsync(Destination);
    if (orphan) await CreateArticleAsync();
    using var editor = await factory.ClientAsync(Roles.Editor);

    using var response = await editor.PostAsJsonAsync($"/api/articles/{Key}/move", new { Destination, SourceOrder = "", DestinationOrder = "music" }, TestContext.Current.CancellationToken);

    Assert.Equal(status, response.StatusCode);
    Assert.Equal(message, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    var tables = new TableService();
    Assert.Null(await tables.GetArticleAsync(Destination + "_music"));
    Assert.Equal(Published, (await tables.GetNewsletterAsync(Destination)).LastPublished);
  }
}
