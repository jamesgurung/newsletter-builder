using System.Net;
using System.Text.Json;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;
using static NewsletterBuilder.Tests.Infrastructure.ArticleData;

namespace NewsletterBuilder.Tests.Integration.Articles;

[Trait("Category", "Integration")]
[Trait("Feature", "Articles")]
public class ArticleEditingTests(AppFactory factory)
{
  [Theory]
  [InlineData(Roles.Contributor, null, "alex")]
  [InlineData(Roles.Editor, " sam , kim ", "sam,kim")]
  public async Task CreateArticle_ValidDraft_AppendsArticleAndInvalidatesPublication(string role, string contributors, string expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await CreateIssueAsync(order: "sport");
    await CreateArticleAsync(Date + "_sport");
    await tables.CreateUserAsync(new User { RowKey = "sam" });
    await tables.CreateUserAsync(new User { RowKey = "kim" });
    using var client = await factory.ClientAsync(role);

    var response = await client.PostAsJsonAsync("/api/articles", new { RowKey = $" {Date}_MUSIC ", Title = "Music", Contributors = contributors }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var article = await tables.GetArticleAsync(Key);
    Assert.Equal("alex", article.Owner);
    Assert.Equal(expected, article.Contributors);
    Assert.False(article.IsSubmitted);
    var newsletter = await tables.GetNewsletterAsync(Date);
    Assert.Equal("sport,music", newsletter.ArticleOrder);
    Assert.Null(newsletter.LastPublished);
  }

  [Theory]
  [InlineData(null, "alex", "Invalid article key.")]
  [InlineData(Date, "alex", "Invalid article key.")]
  [InlineData(Date + "_", "alex", "Invalid article key.")]
  [InlineData("2040-02-31_music", "alex", "Invalid article date.")]
  [InlineData(Key, " ", "Contributors required.")]
  [InlineData(Key, "unknown", "User not found: unknown.")]
  public async Task CreateArticle_InvalidInput_ExplainsRejection(string key, string contributors, string expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await CreateIssueAsync();
    await tables.CreateUserAsync(new User { RowKey = "alex" });
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync("/api/articles", new { RowKey = key, Title = "Music", Contributors = contributors }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(expected, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    if (key is not null) Assert.Null(await tables.GetArticleAsync(key));
  }

  [Fact]
  public async Task CreateArticle_ExistingKey_ReturnsConflictAndPreservesNewsletter()
  {
    using var scope = factory.Tables();
    await CreateIssueAsync(order: "music");
    await CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PostAsJsonAsync("/api/articles", new { RowKey = Key, Title = "Replacement" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    var tables = new TableService();
    Assert.Equal("Music", (await tables.GetArticleAsync(Key)).Title);
    var issue = await tables.GetNewsletterAsync(Date);
    Assert.Equal("music", issue.ArticleOrder);
    Assert.Equal(Published, issue.LastPublished);
  }

  [Fact]
  public async Task UpdateMetadata_EditorWithCurrentVersion_NormalisesTitleAndContributors()
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    var article = await CreateArticleAsync();
    await tables.CreateUserAsync(new User { RowKey = "kim" });
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/metadata", new { Title = " Music  &\tDrama ", Contributors = " KIM ", ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var saved = await tables.GetArticleAsync(Key);
    Assert.Equal("Music & Drama", saved.Title);
    Assert.Equal("kim", saved.Contributors);
    Assert.NotEqual(article.ETag, saved.ETag);
    Assert.Equal(saved.ETag.ToString(), await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(null, "alex", "Invalid article title.")]
  [InlineData("Spring", null, "Contributors required.")]
  [InlineData("  ", "alex", "Invalid article title.")]
  [InlineData("Spring!", "alex", "Invalid article title.")]
  [InlineData("Spring", "alex,", "Contributors required.")]
  [InlineData("Spring", "unknown", "User not found: unknown.")]
  public async Task UpdateMetadata_InvalidInput_LeavesArticleUnchanged(string title, string contributors, string message)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/metadata", new { title, contributors, ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(message, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Equal(article.ETag, (await new TableService().GetArticleAsync(Key)).ETag);
  }

  [Theory]
  [InlineData("metadata")]
  [InlineData("content")]
  public async Task UpdateArticle_StaleVersion_ReturnsConflictWithoutWriting(string action)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/{action}", new { Title = "New", Contributors = "alex", Sections = Array.Empty<ArticleSection>(), ETag = "old" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal(article.ETag, (await new TableService().GetArticleAsync(Key)).ETag);
  }

  [Theory]
  [InlineData(Roles.Contributor, "sam", false, HttpStatusCode.OK)]
  [InlineData(Roles.Contributor, "sam", true, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Contributor, "kim", false, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Editor, "kim", true, HttpStatusCode.OK)]
  public async Task SaveContent_ArticleAccessRules_PermitOnlyEligibleWriters(string role, string username, bool submitted, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync(submitted: submitted);
    using var client = await factory.ClientAsync(role, username);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/content", new { Headline = "Encore", Sections = new[] { new { Text = "The audience applauded." } }, ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var saved = await new TableService().GetArticleAsync(Key);
    if (expected == HttpStatusCode.OK)
    {
      var content = JsonSerializer.Deserialize<ArticleContentData>(saved.Content);
      Assert.Equal("Encore", content.Headline);
      Assert.Equal("The audience applauded.", Assert.Single(content.Sections).Text);
      Assert.Equal(saved.ETag.ToString(), await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    }
    else
    {
      Assert.Equal(article.Content, saved.Content);
      Assert.Equal(article.ETag, saved.ETag);
    }
  }

  [Theory]
  [InlineData("invalid", Roles.Contributor, HttpStatusCode.Forbidden)]
  [InlineData("duplicate", Roles.Editor, HttpStatusCode.Forbidden)]
  [InlineData("invalid", Roles.Admin, HttpStatusCode.OK)]
  public async Task SaveContent_PreviouslyRejectedPhoto_RequiresAdminToClearRejection(string rejection, string role, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var previous = new ArticleContentData { Sections = [new() { IncludeImage = true, Image = "choir.jpg", Alt = rejection }] };
    var article = await CreateArticleAsync(content: JsonSerializer.Serialize(previous));
    using var client = await factory.ClientAsync(role);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/content", new { Sections = new[] { new { IncludeImage = true, Image = "choir.jpg", Alt = "Choir" } }, ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var saved = await new TableService().GetArticleAsync(Key);
    Assert.Equal(expected == HttpStatusCode.OK ? "Choir" : rejection, Assert.Single(JsonSerializer.Deserialize<ArticleContentData>(saved.Content).Sections).Alt);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("Concert")]
  public async Task SaveContent_NoHeadlineOrImage_ClearsOnlyBlankDrafts(string text)
  {
    using var scope = factory.Tables();
    var article = await CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/content", new { Sections = new[] { new ArticleSection { Text = text } }, ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var content = (await new TableService().GetArticleAsync(Key)).Content;
    if (text is null) Assert.Null(content);
    else Assert.Equal(text, Assert.Single(JsonSerializer.Deserialize<ArticleContentData>(content).Sections).Text);
  }

  [Fact]
  public async Task SaveContent_MissingSections_ReturnsValidationMessage()
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PutAsJsonAsync($"/api/articles/{Key}/content", new { Headline = "Incomplete" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("No content submitted.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(Roles.Contributor, "sam", HttpStatusCode.OK)]
  [InlineData(Roles.Contributor, "kim", HttpStatusCode.Forbidden)]
  [InlineData(Roles.Editor, "kim", HttpStatusCode.OK)]
  public async Task OpenArticle_ContributorAssignmentAndRole_ControlAccessAndApprovalButton(string role, string username, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    await CreateIssueAsync(order: "music");
    await CreateArticleAsync();
    using var client = await factory.ClientAsync(role, username, antiforgery: false);

    var response = await client.GetAsync($"/{Date}/music", TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    if (expected != HttpStatusCode.OK) return;
    var page = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
    Assert.Contains("Music</h1>", page);
    Assert.Equal(role == Roles.Editor, page.Contains("id=\"approve\"", StringComparison.Ordinal));
  }

  [Fact]
  public async Task OpenArticle_Intro_OffersNewsletterHeadline()
  {
    using var scope = factory.Tables();
    await CreateIssueAsync();
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    var page = await editor.GetStringAsync($"/{Date}/intro", TestContext.Current.CancellationToken);

    Assert.Contains("data-placeholder=\"Newsletter Headline\"", page);
  }

  [Fact]
  public async Task OpenArticle_MissingArticle_ReturnsNotFound()
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = await editor.GetAsync($"/{Date}/music", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, page.StatusCode);
    Assert.Null(await new TableService().GetArticleAsync(Key));
  }

  [Theory]
  [InlineData("metadata")]
  [InlineData("content")]
  public async Task EditArticle_MissingArticle_RejectsWrite(string action)
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);
    var token = TestContext.Current.CancellationToken;

    using var response = await editor.PutAsJsonAsync($"/api/articles/{Key}/{action}", new { Title = "Music", Contributors = "alex", Sections = Array.Empty<ArticleSection>() }, token);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Equal("Article not found.", await response.Content.ReadFromJsonAsync<string>(token));
    Assert.Null(await new TableService().GetArticleAsync(Key));
  }

  [Theory]
  [InlineData("invalid")]
  [InlineData("duplicate")]
  public async Task SaveContent_RejectedImageWithoutText_PreservesRejectionAndDraft(string rejection)
  {
    using var scope = factory.Tables();
    var draft = new ArticleContentData { Sections = [new() { Image = "choir.jpg", Alt = rejection, IncludeImage = true }] };
    var article = await CreateArticleAsync(content: JsonSerializer.Serialize(draft));
    using var client = await factory.ClientAsync(Roles.Contributor);

    using var response = await client.PutAsJsonAsync($"/api/articles/{Key}/content", new { draft.Sections, ETag = article.ETag.ToString() }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var saved = await new TableService().GetArticleAsync(Key);
    var photo = Assert.Single(JsonSerializer.Deserialize<ArticleContentData>(saved.Content).Sections);
    Assert.Equal("choir.jpg", photo.Image);
    Assert.Equal(rejection, photo.Alt);
  }

  [Fact]
  public async Task CreateArticle_FirstDraft_StartsOrderWithoutLeadingComma()
  {
    using var scope = factory.Tables();
    await CreateIssueAsync();
    using var client = await factory.ClientAsync(Roles.Contributor);

    using var response = await client.PostAsJsonAsync("/api/articles", new { RowKey = Key, Title = "Music" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("music", (await new TableService().GetNewsletterAsync(Date)).ArticleOrder);
  }

  [Fact]
  public async Task CreateArticle_MissingNewsletter_RejectsWithoutLeavingOrphan()
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor);

    using var response = await client.PostAsJsonAsync("/api/articles", new { RowKey = Key, Title = "Music" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Null(await new TableService().GetArticleAsync(Key));
  }
}
