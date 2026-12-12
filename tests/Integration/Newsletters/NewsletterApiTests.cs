using System.Net;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Newsletters;

[Trait("Category", "Integration")]
[Trait("Feature", "Newsletters")]
public class NewsletterApiTests(AppFactory factory)
{
  [Theory]
  [InlineData("2040-03-01")]
  [InlineData(ArticleData.Date)]
  public async Task Create_ValidDeadline_CreatesNewsletterAndEditorsIntro(string deadline)
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);
    var response = await editor.PostAsJsonAsync("/api/newsletters", new { RowKey = ArticleData.Date, Deadline = deadline }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var tables = new TableService();
    Assert.Equal(deadline, (await tables.GetNewsletterAsync(ArticleData.Date)).Deadline);
    var intro = Assert.Single(await tables.ListArticlesAsync(ArticleData.Date));
    Assert.Equal("intro", intro.ShortName);
    Assert.Equal("Intro", intro.Title);
    Assert.Equal("alex", intro.Owner);
    Assert.Equal("alex", Assert.Single(intro.ContributorList));
  }

  [Theory]
  [InlineData(null, "2040-03-01", "Invalid newsletter date.")]
  [InlineData("2040-02-30", "2040-03-01", "Invalid newsletter date.")]
  [InlineData(ArticleData.Date, "01/03/2040", "Invalid deadline.")]
  [InlineData(ArticleData.Date, null, "Invalid deadline.")]
  public async Task Create_InvalidDate_ReturnsBadRequestWithoutCreatingNewsletter(string date, string deadline, string expected)
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync("/api/newsletters", new { RowKey = date, Deadline = deadline }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(expected, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Empty(await new TableService().ListNewslettersAsync(DateOnly.MinValue));
  }

  [Fact]
  public async Task Create_DeadlineAfterPublication_RejectsNewsletter()
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync("/api/newsletters", new { RowKey = ArticleData.Date, Deadline = "2040-03-10" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Null(await new TableService().GetNewsletterAsync(ArticleData.Date));
  }

  [Fact]
  public async Task Create_ExistingDate_PreservesOriginalDeadlineAndIntro()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync("/api/newsletters", new { RowKey = ArticleData.Date, Deadline = "2040-03-01" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal(ArticleData.Date, (await new TableService().GetNewsletterAsync(ArticleData.Date)).Deadline);
    Assert.Equal("editor", Assert.Single(await new TableService().ListArticlesAsync(ArticleData.Date)).Owner);
  }

  [Theory]
  [InlineData(false, HttpStatusCode.OK)]
  [InlineData(true, HttpStatusCode.Conflict)]
  public async Task Delete_NewsletterWithOrWithoutContent_DeletesOnlyIntroOnlyIssue(bool hasArticle, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    if (hasArticle) await ArticleData.CreateArticleAsync();
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.DeleteAsync($"/api/newsletters/{ArticleData.Date}", TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var tables = new TableService();
    Assert.Equal(hasArticle, await tables.GetNewsletterAsync(ArticleData.Date) is not null);
    Assert.Equal(hasArticle ? 2 : 0, (await tables.ListArticlesAsync(ArticleData.Date)).Count);
  }

  [Theory]
  [InlineData("choir,music", HttpStatusCode.OK)]
  [InlineData(",choir,,, music,,", HttpStatusCode.OK)]
  [InlineData(null, HttpStatusCode.BadRequest)]
  [InlineData("music", HttpStatusCode.BadRequest)]
  [InlineData("choir,music,intro", HttpStatusCode.BadRequest)]
  [InlineData("choir,music,other", HttpStatusCode.BadRequest)]
  public async Task SetOrder_SubmittedArticleNames_PersistsOnlyACompleteOrder(string order, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync(order: "music,choir");
    await ArticleData.CreateArticleAsync();
    await ArticleData.CreateArticleAsync(ArticleData.Date + "_choir");
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PutAsJsonAsync($"/api/newsletters/{ArticleData.Date}/order", new { Order = order }, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var saved = await new TableService().GetNewsletterAsync(ArticleData.Date);
    Assert.Equal(expected == HttpStatusCode.OK ? "choir,music" : "music,choir", saved.ArticleOrder);
    Assert.Equal(expected == HttpStatusCode.OK, saved.LastPublished is null);
  }

  [Fact]
  public async Task SetOrder_DuplicateArticle_RejectsOrder()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync(order: "music");
    await ArticleData.CreateArticleAsync();
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PutAsJsonAsync($"/api/newsletters/{ArticleData.Date}/order", new { Order = "music,music" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("music", (await new TableService().GetNewsletterAsync(ArticleData.Date)).ArticleOrder);
  }

  [Theory]
  [InlineData(false, false, HttpStatusCode.NotFound)]
  [InlineData(true, false, HttpStatusCode.BadRequest)]
  [InlineData(true, true, HttpStatusCode.OK)]
  public async Task SetCover_SelectedPhoto_PersistsOnlyExistingImage(bool hasIssue, bool hasImage, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    if (hasIssue) await ArticleData.CreateIssueAsync();
    if (hasImage) await new BlobService().UploadImageAsync(ArticleData.Key, "photo.jpg", new MemoryStream([1, 2, 3]));
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PutAsJsonAsync($"/api/newsletters/{ArticleData.Date}/coverphoto", new { ArticleKey = ArticleData.Key, ImageName = "photo.jpg" }, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    if (hasIssue)
    {
      var issue = await new TableService().GetNewsletterAsync(ArticleData.Date);
      Assert.Equal(hasImage ? "photo.jpg" : null, issue.CoverPhoto);
      Assert.Equal(hasImage, issue.LastPublished is null);
    }
  }

  [Fact]
  public async Task ListImages_ArticlePhotos_ReturnsRenderableNamesAndReadOnlyUrls()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync();
    await ArticleData.CreateArticleAsync(content: """
      {"sections":[{"image":"a.png","includeImage":true},{"text":"break"},{"image":"b.jpg","includeImage":true}]}
      """);
    using var editor = await factory.ClientAsync(Roles.Editor);

    var images = await editor.GetFromJsonAsync<ArticleImageData[]>($"/api/newsletters/{ArticleData.Date}/images", TestContext.Current.CancellationToken);

    Assert.Equal(["music1.png", "music2.jpg"], images.Select(i => i.FileName));
    Assert.Equal(["a.png", "b.jpg"], images.Select(i => new Uri(i.Url).Segments.Last()));
    Assert.All(images, i =>
    {
      var uri = new Uri(i.Url);
      Assert.Contains($"/{ArticleData.Key}/", uri.AbsolutePath);
      Assert.Equal("r", System.Web.HttpUtility.ParseQueryString(uri.Query)["sp"]);
    });
  }
}
