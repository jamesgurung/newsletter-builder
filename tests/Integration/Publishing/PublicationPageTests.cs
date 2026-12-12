using System.Net;
using AngleSharp.Html.Parser;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Publishing;

[Trait("Category", "Integration")]
[Trait("Feature", "Publishing")]
public class PublicationPageTests(AppFactory factory)
{
  [Theory]
  [InlineData("", Roles.Contributor, HttpStatusCode.Forbidden)]
  [InlineData("/publish", Roles.Contributor, HttpStatusCode.Forbidden)]
  [InlineData("", Roles.Editor, HttpStatusCode.NotFound)]
  [InlineData("/publish", Roles.Editor, HttpStatusCode.NotFound)]
  public async Task Open_MissingIssueOrInsufficientRole_ReturnsExpectedStatus(string suffix, string role, HttpStatusCode status)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(role, antiforgery: false);

    var response = await client.GetAsync($"/{PublishingData.Date}{suffix}", TestContext.Current.CancellationToken);

    Assert.Equal(status, response.StatusCode);
  }

  [Fact]
  public async Task OpenPublish_NewlyCreatedIssue_ShowsIncompleteChecklist()
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);
    var created = await editor.PostAsJsonAsync("/api/newsletters", new { RowKey = PublishingData.Date, Deadline = PublishingData.Date }, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, created.StatusCode);

    HttpResponseMessage response = null;
    var error = await Record.ExceptionAsync(async () => { response = await editor.GetAsync($"/{PublishingData.Date}/publish", TestContext.Current.CancellationToken); });

    Assert.Null(error);
    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Contains("Incomplete", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(false, false, false, false)]
  [InlineData(false, true, false, false)]
  [InlineData(true, true, false, true)]
  [InlineData(true, true, true, false)]
  public async Task OpenPublish_ApprovalCoverAndPublicationState_ShowsAvailableActions(bool approved, bool cover, bool published, bool showPublish)
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(cover: cover, approved: approved, published: published ? ArticleData.Published : null);
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync($"/{PublishingData.Date}/publish", TestContext.Current.CancellationToken));

    Assert.Equal(showPublish, page.QuerySelector("#publish") is not null);
    Assert.Equal(published, page.QuerySelector("[data-to=preview]") is not null);
    Assert.Equal(published, page.QuerySelector("[data-to=qa]") is not null);
    Assert.Null(page.QuerySelector("[data-to=all]"));
    if (published) Assert.Contains("too early", page.QuerySelector("#send-box").TextContent);
  }

  [Theory]
  [InlineData("", "Intro", "")]
  [InlineData("music", "Intro", "Music")]
  [InlineData("music", "Welcome", "Welcome and Music")]
  [InlineData("choir,music", "Welcome", "Welcome, Choir, and Music")]
  public async Task OpenPublish_OrderedArticleTitles_SuggestsIssueDescription(string order, string intro, string description)
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(order: order, introTitle: intro);
    var tables = new TableService();
    foreach (var name in order.Split(',', StringSplitOptions.RemoveEmptyEntries))
      await tables.CreateArticleAsync(new Article { RowKey = PublishingData.Date + "_" + name, Title = char.ToUpperInvariant(name[0]) + name[1..] });
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    var html = await editor.GetStringAsync($"/{PublishingData.Date}/publish", TestContext.Current.CancellationToken);

    Assert.Contains($"const description = '{description}';", html);
  }

  [Fact]
  public async Task Render_ArticlesPhotosAndEvents_ShowsPublicContentInPublicationOrder()
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(order: "science,music");
    var tables = new TableService();
    await ArticleData.CreateArticleAsync(PublishingData.Date + "_music", content: """{"sections":[{"text":"Choir practice."}]}""");
    await tables.CreateUserAsync(new User { RowKey = "alex", DisplayName = "Alex Jones" });
    await tables.CreateArticleAsync(new Article
    {
      RowKey = PublishingData.Date + "_science", Contributors = "alex", Title = "Lab",
      Content = """
        {"headline":"Science fair","sections":[{"text":"Our **experiment**.","includeImage":true,"image":"other.jpg","alt":"Team"},
        {"text":"Finished.","includeImage":true,"image":"cover.png","alt":"Results"}]}
        """
    });
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2099-05-14_2099-05-14_Fair", IsApproved = true });
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2099-05-15_2099-05-15_Too late", IsApproved = true });
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2099-03-10_2099-03-14_Ended", IsApproved = true });
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2099-03-15_2099-03-15_Pending" });
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync($"/{PublishingData.Date}", TestContext.Current.CancellationToken));

    Assert.Equal("School News", page.QuerySelector("h1").TextContent);
    Assert.Equal("A brilliant week.", page.QuerySelector("#intro").TextContent);
    Assert.Equal(["Science fair", "Music"], page.QuerySelectorAll("h2").Take(2).Select(o => o.TextContent));
    Assert.Equal("experiment", page.QuerySelector("p strong").TextContent);
    Assert.Equal("Alex Jones", page.QuerySelector("p i").TextContent);
    Assert.EndsWith($"/{PublishingData.Date}/science2.png", page.QuerySelector("[property='og:image']").GetAttribute("content"));
    Assert.Equal(["Team", "Results"], page.QuerySelectorAll("img.photo").Select(i => i.GetAttribute("alt")));
    Assert.EndsWith("Fair", Assert.Single(page.QuerySelectorAll(".events li")).TextContent);
  }

  [Theory]
  [InlineData(false)]
  [InlineData(true)]
  public async Task OpenPublish_PastPublication_OffersBroadcastOnlyUntilSent(bool sent)
  {
    const string date = "2000-03-14";
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(date, published: ArticleData.Published, sent: sent);
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync($"/{date}/publish", TestContext.Current.CancellationToken));

    var send = page.QuerySelector("#send-box");
    Assert.Equal(!sent, send.QuerySelector("[data-to=all]") is not null);
    Assert.Equal(sent, send.TextContent.Trim() == "Done");
  }

  [Fact]
  public async Task Render_DraftIssueWithoutCover_UsesFirstPhotoAndPlaceholderForUnstartedIntro()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateIssueAsync(order: "music");
    await ArticleData.CreateArticleAsync(content: """{"sections":[{"text":"Concert","includeImage":true,"image":"choir.jpg"}]}""");
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync($"/{ArticleData.Date}", TestContext.Current.CancellationToken));

    Assert.Equal("X", page.QuerySelector("#intro").TextContent);
    var photo = page.QuerySelector("img.photo").GetAttribute("src");
    Assert.EndsWith("/music.jpg", photo);
    Assert.Equal(photo, page.QuerySelector("[property='og:image']").GetAttribute("content"));
  }

  [Fact]
  public async Task OpenPublish_ArticleUpdatedSincePublication_RequiresRepublicationBeforeSending()
  {
    using var scope = factory.Tables();
    await PublishingData.CreateAsync(published: DateTime.UnixEpoch);
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync($"/{PublishingData.Date}/publish", TestContext.Current.CancellationToken));

    Assert.NotNull(page.QuerySelector("#publish"));
    Assert.Null(page.QuerySelector("#send-box .send"));
  }
}
