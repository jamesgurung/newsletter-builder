using System.Net;
using System.Text.Json;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Publishing;

[Trait("Category", "Integration")]
[Trait("Feature", "Publishing")]
public class PublicationApiTests(AppFactory factory)
{
  private const string Path = "/api/newsletters/" + PublishingData.Date;

  [Theory]
  [InlineData("publish")]
  [InlineData("send")]
  public async Task PostPublicationAction_Contributor_DeniesActionWithoutChangingIssue(string action)
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync();
    using var contributor = await factory.ClientAsync(Roles.Contributor);

    var response = await contributor.PostAsJsonAsync(Path + "/" + action, new { html = "HTML", description = "News", to = "qa" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    var issue = await new TableService().GetNewsletterAsync(PublishingData.Date);
    Assert.Null(issue.LastPublished);
    Assert.False(issue.IsSent);
    Assert.Empty(scope.Mail.Messages);
  }

  [Theory]
  [InlineData("", "Highlights", true, true, true, HttpStatusCode.BadRequest, "Missing HTML content.")]
  [InlineData("HTML", null, true, true, true, HttpStatusCode.BadRequest, "Missing newsletter description.")]
  [InlineData("HTML", "Highlights", false, true, true, HttpStatusCode.NotFound, "Newsletter not found.")]
  [InlineData("HTML", "Highlights", true, false, true, HttpStatusCode.BadRequest, "Missing cover photo.")]
  [InlineData("HTML", "Highlights", true, true, false, HttpStatusCode.BadRequest, "Not all articles are approved.")]
  public async Task Publish_MissingPrerequisite_DoesNotListOrMarkIssuePublished(string html, string description,
    bool issueExists, bool hasCover, bool approved, HttpStatusCode expected, string message)
  {
    using var scope = factory.Tables();
    if (issueExists) await PublishingData.CreateAsync(cover: hasCover, approved: approved);
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync(Path + "/publish", new { html, description }, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    Assert.Equal(message, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Equal("[]", scope.Blob.ReadText("$web", "list.json"));
    Assert.Null((await new TableService().GetNewsletterAsync(PublishingData.Date))?.LastPublished);
  }

  [Fact]
  public async Task Publish_RenderedIssue_WritesPublicListingAndThreeFormats()
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync();
    using var editor = await factory.ClientAsync(Roles.Editor);
    var html = await editor.GetStringAsync("/" + PublishingData.Date, TestContext.Current.CancellationToken);

    var response = await editor.PostAsJsonAsync(Path + "/publish", new { html, description = "Highlights" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var issue = await new TableService().GetNewsletterAsync(PublishingData.Date);
    Assert.NotNull(issue.LastPublished);
    Assert.Equal("Highlights", issue.Description);
    var listed = Assert.Single(JsonSerializer.Deserialize<NewsletterListItem[]>(scope.Blob.ReadText("$web", "list.json")));
    Assert.Equal(PublishingData.Date, listed.Date);
    Assert.Equal("Highlights", listed.Description);
    var blobs = new BlobService();
    Assert.Contains("<title>School News</title>", await blobs.ReadTextAsync(PublishingData.Date, "index.html"));
    Assert.Contains("Unsubscribe", await blobs.ReadTextAsync(PublishingData.Date, "email.html"));
    Assert.Contains("A brilliant week.", await blobs.ReadTextAsync(PublishingData.Date, "email.txt"));
  }

  [Theory]
  [InlineData(false, false, false, false, HttpStatusCode.NotFound, "Newsletter not found.")]
  [InlineData(true, false, false, false, HttpStatusCode.BadRequest, "Newsletter has not been published.")]
  [InlineData(true, true, true, false, HttpStatusCode.BadRequest, "Newsletter has already been sent.")]
  [InlineData(true, true, false, true, HttpStatusCode.BadRequest, "Newsletter has been updated since last publish.")]
  public async Task Send_MissingOrStalePublication_RejectsDelivery(bool exists, bool published, bool sent, bool stale,
    HttpStatusCode status, string message)
  {
    using var scope = factory.Tables();
    if (exists)
      await PublishingData.CreateAsync(published: stale ? DateTime.UnixEpoch : published ? ArticleData.Published : null, sent: sent);
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync(Path + "/send", new { to = "all" }, TestContext.Current.CancellationToken);

    Assert.Equal(status, response.StatusCode);
    Assert.Equal(message, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Empty(scope.Mail.Messages);
  }

  [Theory]
  [InlineData("all", "It is too early to send this newsletter.")]
  [InlineData("other", "Invalid recipient.")]
  public async Task Send_FutureIssueOrUnknownAudience_LeavesDeliveryPending(string target, string message)
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(published: ArticleData.Published);
    await new BlobService().PublishNewsletterAsync(PublishingData.Date, "Web", "HTML", "Text");
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync(Path + "/send", new { to = target }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(message, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.False((await new TableService().GetNewsletterAsync(PublishingData.Date)).IsSent);
    Assert.Empty(scope.Mail.Messages);
  }

  [Theory]
  [InlineData("preview", "Preview: School News")]
  [InlineData("qa", "Please QA: School News")]
  public async Task Send_PreviewOrQa_DeliversPublishedCopyWithoutCompletingBroadcast(string target, string subject)
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(published: ArticleData.Published);
    await new BlobService().PublishNewsletterAsync(PublishingData.Date, "Web", "<p>HTML</p>", "Plain");
    using var editor = await factory.ClientAsync(Roles.Editor);

    scope.Mail.ExpectBatch(1);
    var response = await editor.PostAsJsonAsync(Path + "/send", new { to = target }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var mail = Assert.Single(scope.Mail.Messages);
    Assert.Equal(target == "qa" ? "qa@example.test" : "alex@example.test", mail.GetProperty("To").GetString());
    Assert.Equal(subject, mail.GetProperty("Subject").GetString());
    Assert.Equal("<p>HTML</p>", mail.GetProperty("HtmlBody").GetString());
    Assert.Equal("Plain", mail.GetProperty("TextBody").GetString());
    Assert.False((await new TableService().GetNewsletterAsync(PublishingData.Date)).IsSent);
  }

  [Fact]
  public async Task Send_EligibleIssueWithSuppressedRecipient_StreamsBatchProgressAndMarksIssueSent()
  {
    const string date = "2000-03-14";
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(date: date, published: ArticleData.Published);
    await new BlobService().PublishNewsletterAsync(date, "Web", "HTML", "Text");
    var recipients = Enumerable.Range(0, 101).Select(i => $"reader{i:D3}@example.test").ToList();
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync([.. recipients, "blocked@example.test"]);
    scope.Mail.ExpectSuppressions("BLOCKED@example.test");
    scope.Mail.ExpectBatch(100);
    scope.Mail.ExpectBatch(1);
    scope.Mail.ExpectBatch(1);
    using var editor = await factory.ClientAsync(Roles.Editor);

    var response = await editor.PostAsJsonAsync($"/api/newsletters/{date}/send", new { to = "all" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("99\n100\n", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    var broadcast = scope.Mail.Messages.Where(m => m.GetProperty("MessageStream").GetString() == "broadcast").ToList();
    Assert.Equal(recipients, broadcast.Select(m => m.GetProperty("To").GetString()).Order(StringComparer.Ordinal));
    Assert.All(broadcast, m => Assert.Equal("School News", m.GetProperty("Subject").GetString()));
    var social = Assert.Single(scope.Mail.Messages, m => m.GetProperty("MessageStream").GetString() == "outbound");
    Assert.Equal("social@example.test", social.GetProperty("To").GetString());
    Assert.Equal("Newsletter", social.GetProperty("Subject").GetString());
    Assert.True((await tables.GetNewsletterAsync(date)).IsSent);
  }

  [Fact]
  public async Task ListImages_MissingIssue_ReturnsNotFound()
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var response = await editor.GetAsync(Path + "/images", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Equal("Newsletter not found.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }
}
