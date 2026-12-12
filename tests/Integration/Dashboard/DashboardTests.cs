using AngleSharp.Html.Parser;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Dashboard;

[Trait("Category", "Integration")]
[Trait("Feature", "Dashboard")]
public class DashboardTests(AppFactory factory)
{
  [Theory]
  [InlineData(Roles.Editor, true, true)]
  [InlineData(Roles.Contributor, false, false)]
  public async Task OpenDashboard_DeadlinePassed_ShowsActionsAllowedForRole(string role, bool canAdd, bool canEditOthers)
  {
    using var scope = factory.Tables();
    const string date = "2090-05-19";
    var tables = new TableService();
    await tables.CreateNewsletterAsync(new Newsletter { RowKey = date, Deadline = "2001-05-01", ArticleOrder = "music" });
    await tables.CreateArticleAsync(new Article { RowKey = date + "_music", Title = "Concert", Owner = "sam", Contributors = "sam", IsSubmitted = true });
    await tables.CreateArticleAsync(new Article { RowKey = date + "_intro", Title = "Introduction", Owner = "alex", Contributors = "alex" });
    using var client = await factory.ClientAsync(role, antiforgery: false);

    using var page = await new HtmlParser().ParseDocumentAsync(await client.GetStringAsync("/", TestContext.Current.CancellationToken));

    var issue = page.QuerySelector($"#newsletters > li[data-key='{date}']");
    Assert.NotNull(issue);
    Assert.Equal(canAdd, bool.Parse(issue.GetAttribute("data-enableadd")));
    Assert.Equal(["Introduction", "Concert"], issue.QuerySelectorAll(":scope > ul > li b").Select(o => o.TextContent));
    Assert.NotNull(issue.QuerySelector($"a[href='/{date}/intro']"));
    Assert.Equal(canEditOthers, issue.QuerySelector($"a[href='/{date}/music']") != null);
    Assert.NotNull(issue.QuerySelector("li[data-key$='_music'] .submitted"));
  }

  [Fact]
  public async Task OpenDashboard_EditorWithSentAndUnsentIssues_SeparatesAndOrdersEachList()
  {
    using var scope = factory.Tables();
    var today = DateOnly.FromDateTime(DateTime.Today);
    var tables = new TableService();
    foreach (var offset in new[] { 14, -7, -120, 7, -14 })
    {
      var date = today.AddDays(offset).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
      await tables.CreateNewsletterAsync(new Newsletter { RowKey = date, Deadline = date, IsSent = offset < 0 });
    }
    using var client = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = await new HtmlParser().ParseDocumentAsync(await client.GetStringAsync("/", TestContext.Current.CancellationToken));

    var upcoming = page.QuerySelectorAll("#newsletters > [data-key]").Select(o => DateOnly.ParseExact(o.GetAttribute("data-key"), "yyyy-MM-dd"));
    var recent = page.QuerySelectorAll("#recent-newsletters > [data-key]").Select(o => DateOnly.ParseExact(o.GetAttribute("data-key"), "yyyy-MM-dd"));
    Assert.Equal([today.AddDays(7), today.AddDays(14)], upcoming);
    Assert.Equal([today.AddDays(-7), today.AddDays(-14)], recent);
  }

  [Theory]
  [InlineData(Roles.Editor, true)]
  [InlineData(Roles.Contributor, false)]
  public async Task OpenDashboard_UpcomingEvents_RestrictsApprovalAndDeletionByRoleAndOwner(string role, bool editor)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2090-05-19_2090-05-19_Concert", Owner = "sam" });
    await tables.CreateEventAsync(new CalendarEvent { RowKey = "2090-05-20_2090-05-20_Fair", Owner = "alex", IsApproved = true });
    using var client = await factory.ClientAsync(role, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await client.GetStringAsync("/", TestContext.Current.CancellationToken));

    var pending = page.QuerySelector("#events .pendingapproval");
    Assert.Contains("19 May - Concert", pending.TextContent);
    Assert.Equal(editor, pending.QuerySelector(".approve") is not null);
    Assert.Equal(editor, pending.QuerySelector(".delete") is not null);
    Assert.Equal(!editor, pending.TextContent.Contains("Pending Approval", StringComparison.Ordinal));
    var own = page.QuerySelector("#events li[data-key$='_Fair']");
    Assert.False(own.ClassList.Contains("pendingapproval"));
    Assert.Null(own.QuerySelector(".approve"));
    Assert.NotNull(own.QuerySelector(".delete"));
  }

  [Theory]
  [InlineData("2090-05-15", true)]
  [InlineData("2001-05-15", false)]
  public async Task OpenDashboard_OwnArticles_OnlyAllowsDeletingUnapprovedWorkBeforeDeadline(string deadline, bool canDelete)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateNewsletterAsync(new Newsletter { RowKey = "2090-05-19", Deadline = deadline });
    await ArticleData.CreateArticleAsync("2090-05-19_music");
    await ArticleData.CreateArticleAsync("2090-05-19_sport", submitted: true, approved: true);
    using var client = await factory.ClientAsync(Roles.Contributor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await client.GetStringAsync("/", TestContext.Current.CancellationToken));

    var draft = page.QuerySelector("li[data-key$='_music']");
    Assert.NotNull(draft.QuerySelector(".inprogress"));
    Assert.Equal(canDelete, draft.QuerySelector(".deletearticle") is not null);
    var approved = page.QuerySelector("li[data-key$='_sport']");
    Assert.NotNull(approved.QuerySelector(".approved"));
    Assert.Null(approved.QuerySelector(".deletearticle"));
  }

  [Fact]
  public async Task OpenDashboard_OverdueUnsentIssue_DoesNotSuggestPastPublicationDate()
  {
    using var scope = factory.Tables();
    var today = DateOnly.FromDateTime(DateTime.Today);
    var overdue = today.AddDays(-21).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    await ArticleData.CreateIssueAsync(overdue);
    using var editor = await factory.ClientAsync(Roles.Editor, antiforgery: false);

    using var page = new HtmlParser().ParseDocument(await editor.GetStringAsync("/", TestContext.Current.CancellationToken));

    Assert.NotNull(page.QuerySelector($"#newsletters li[data-key='{overdue}']"));
    var suggested = DateOnly.ParseExact(page.QuerySelector("#newsletterdate").GetAttribute("value"), "yyyy-MM-dd");
    Assert.InRange(suggested, today, DateOnly.FromDateTime(DateTime.Today));
  }
}
