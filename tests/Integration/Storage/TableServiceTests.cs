using Azure;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Storage;

[Trait("Category", "Integration")]
[Trait("Infrastructure", "InProcess")]
[Trait("Feature", "Storage")]
public sealed class TableServiceTests : TableServiceTest
{
  [Theory]
  [InlineData(0)]
  [InlineData(100)]
  [InlineData(101)]
  [InlineData(205)]
  public async Task ReplaceRecipients_BatchSizeBoundary_ReplacesEntireList(int count)
  {
    await Tables.ReplaceRecipientsAsync(["obsolete@example.test"]);
    var input = Enumerable.Range(0, count).Select(n => $"user{n:D3}@example.test").ToArray();

    await Tables.ReplaceRecipientsAsync(input);

    Assert.Equal(input, await Tables.ListRecipientsAsync());
    Assert.Equal(count, await Tables.CountRecipientsAsync());
  }

  [Fact]
  public async Task ReplaceRecipients_MixedCaseDuplicatesAndInvalidEntries_StoresNormalizedAddresses()
  {
    await Tables.ReplaceRecipientsAsync(["original@example.test", "keep@example.test"]);

    await Tables.ReplaceRecipientsAsync([" keep@EXAMPLE.test ", " New@Example.Test", "new@example.test", "", "no-address"]);

    Assert.Equal(["keep@example.test", "new@example.test"], await Tables.ListRecipientsAsync());
  }

  [Fact]
  public async Task ReplaceUsers_DirectoryChanges_PreservesExistingRolesAndAddsNewContributors()
  {
    await Tables.CreateUserAsync(new User { RowKey = "lea", FirstName = "Lea", DisplayName = "L. Lee", IsEditor = true, IsAdmin = true });
    await Tables.CreateUserAsync(new User { RowKey = "former", FirstName = "Former", DisplayName = "F. User" });
    await Tables.CreateUserAsync(new User { RowKey = "kim", FirstName = "Kim", DisplayName = "Old name", IsEditor = true, IsAdmin = true });
    await Tables.CreateUserAsync(new User { RowKey = "SAM", FirstName = "Sam", DisplayName = "S. Cole", IsEditor = true });

    var replaced = await Tables.TryReplaceUsersAsync(new(StringComparer.Ordinal)
    {
      ["lea"] = ("Lea", "L. Lee"),
      ["new"] = ("Ari", "A. Green"),
      ["kim"] = ("Kim", "K. Ellis"),
      ["sam"] = ("Sam", "S. Cole")
    });

    Assert.True(replaced);
    var users = await Tables.ListUsersAsync();
    Assert.Equal(["kim", "lea", "new", "sam"], users.Select(user => user.RowKey));
    var lea = await Tables.GetUserAsync("lea");
    Assert.True(lea.IsAdmin);
    Assert.True(lea.IsEditor);
    var kim = await Tables.GetUserAsync("kim");
    Assert.Equal("K. Ellis", kim.DisplayName);
    Assert.True(kim.IsEditor && kim.IsAdmin);
    Assert.True((await Tables.GetUserAsync("sam")).IsEditor);
    var added = await Tables.GetUserAsync("new");
    Assert.Equal("Ari", added.FirstName);
    Assert.False(added.IsAdmin);
    Assert.False(added.IsEditor);
  }

  [Fact]
  public async Task ListNewsletters_EffectiveDateAndMultiplePartitions_ReturnsOnlyCurrentPartitionFromCutoff()
  {
    foreach (var date in new[] { "2028-02-28", "2028-02-29", "2028-03-01" })
      await Tables.CreateNewsletterAsync(new Newsletter { RowKey = date });
    await Store.GetTableClient("newsletters").AddEntityAsync(new Newsletter { PartitionKey = "another-domain", RowKey = "2028-03-02" }, TestContext.Current.CancellationToken);

    var result = await Tables.ListNewslettersAsync(new DateOnly(2028, 2, 29));

    Assert.Equal(["2028-02-29", "2028-03-01"], result.Select(issue => issue.RowKey));
  }

  [Theory]
  [InlineData(null, "2028-02-29_intro,2028-02-29_news,2028-03-01_intro")]
  [InlineData("2028-02-29", "2028-02-29_intro,2028-02-29_news")]
  [InlineData("2028-03-02", "")]
  public async Task ListArticles_DateSelection_ReturnsOnlyMatchingIssues(string issue, string expected)
  {
    foreach (var key in new[] { "2028-02-28_intro", "2028-02-29_intro", "2028-02-29_news", "2028-03-01_intro" })
      await Tables.CreateArticleAsync(new Article { RowKey = key });

    var result = await Tables.ListArticlesAsync(issue, new DateOnly(2028, 2, 29));

    Assert.Equal(expected, string.Join(',', result.Select(article => article.RowKey)));
  }

  [Fact]
  public async Task UpdateArticle_StaleETag_PreservesWinningEdit()
  {
    await Tables.CreateArticleAsync(new Article { RowKey = "2028-02-29_news", Title = "Original" });
    var first = await Tables.GetArticleAsync("2028-02-29_news");
    var stale = await Tables.GetArticleAsync("2028-02-29_news");
    first.Title = "Accepted";
    stale.Title = "Overwritten";

    await Tables.UpdateArticleAsync(first);
    var error = await Assert.ThrowsAsync<RequestFailedException>(() => Tables.UpdateArticleAsync(stale));

    Assert.Equal(412, error.Status);
    Assert.NotEqual(stale.ETag, first.ETag);
    Assert.Equal("Accepted", (await Tables.GetArticleAsync(first.RowKey)).Title);
  }

  [Theory]
  [InlineData("art,sport", "art,sport,music")]
  [InlineData("art,music,sport", "art,music,sport")]
  [InlineData("art,,, sport,", "art,sport,music")]
  [InlineData("art,, music ,sport", "art,music,sport")]
  public async Task CreateArticle_ConcurrentNewsletterEdit_PreservesCoverAndIncludesArticleOnce(string order, string expected)
  {
    await ArticleData.CreateIssueAsync(order: "sport,art", tables: Tables);
    var stale = await Tables.GetNewsletterAsync(ArticleData.Date);
    var edited = await Tables.GetNewsletterAsync(ArticleData.Date);
    edited.CoverPhoto = "new.jpg";
    edited.ArticleOrder = order;
    edited.LastPublished = null;
    await Tables.UpdateNewsletterAsync(edited);

    var created = await Tables.TryCreateAndAppendArticleAsync(new Article { RowKey = ArticleData.Key }, stale);

    Assert.True(created);
    var saved = await Tables.GetNewsletterAsync(ArticleData.Date);
    Assert.Equal(expected, saved.ArticleOrder);
    Assert.Equal("new.jpg", saved.CoverPhoto);
    Assert.Null(saved.LastPublished);
    Assert.NotNull(await Tables.GetArticleAsync(ArticleData.Key));
  }

  [Fact]
  public async Task CreateArticle_ConcurrentlyDeletedNewsletter_RemovesUnlinkedDraft()
  {
    await ArticleData.CreateIssueAsync(tables: Tables);
    var stale = await Tables.GetNewsletterAsync(ArticleData.Date);
    await Tables.DeleteNewsletterAsync(ArticleData.Date);

    var created = await Tables.TryCreateAndAppendArticleAsync(new Article { RowKey = ArticleData.Key }, stale);

    Assert.False(created);
    Assert.Null(await Tables.GetArticleAsync(ArticleData.Key));
  }

  [Fact]
  public async Task MoveArticle_DestinationAlreadyContainsName_PreservesOriginalArticleAndOrders()
  {
    var original = new Article { RowKey = "2028-02-29_news", Title = "Original" };
    var existing = new Article { RowKey = "2028-03-01_news", Title = "Existing" };
    await Tables.CreateArticleAsync(original);
    await Tables.CreateArticleAsync(existing);
    var source = new Newsletter { RowKey = "2028-02-29", ArticleOrder = "news" };
    var destination = new Newsletter { RowKey = "2028-03-01", ArticleOrder = "news" };
    await Tables.CreateNewsletterAsync(source);
    await Tables.CreateNewsletterAsync(destination);
    source.ArticleOrder = "";
    original.RowKey = existing.RowKey;

    var error = await Assert.ThrowsAsync<RequestFailedException>(() => Tables.MoveArticleAsync("2028-02-29_news", original, source, destination));

    Assert.Equal(409, error.Status);
    Assert.Equal("Original", (await Tables.GetArticleAsync("2028-02-29_news")).Title);
    Assert.Equal("Existing", (await Tables.GetArticleAsync("2028-03-01_news")).Title);
    Assert.Equal("news", (await Tables.GetNewsletterAsync(source.RowKey)).ArticleOrder);
    Assert.Equal("news", (await Tables.GetNewsletterAsync(destination.RowKey)).ArticleOrder);
  }

  [Fact]
  public async Task ApproveEvent_PendingEvent_MergesApprovalWithoutRemovingOwner()
  {
    var key = "2028-02-29_2028-03-01_Concert";
    await Tables.CreateEventAsync(new CalendarEvent { RowKey = key, Owner = "lea" });

    await Tables.ApproveEventAsync(key);

    var approved = await Tables.GetEventAsync(key);
    Assert.True(approved.IsApproved);
    Assert.Equal("lea", approved.Owner);
  }

  [Theory]
  [InlineData("2028-02-14", "2028-02-28", false)]
  [InlineData("2028-02-15", "2028-03-01", true)]
  [InlineData("2028-02-29", "2028-03-01", true)]
  [InlineData("2028-03-01", "2028-03-01", true)]
  [InlineData("2028-02-26", "2028-02-28", false)]
  [InlineData("2028-02-26", "2028-02-29", false)]
  public async Task ListEvents_EffectiveDate_ReturnsRecentOrFutureEventsEndingAfterCutoff(string start, string end, bool expected)
  {
    var key = $"{start}_{end}_Concert";
    await Tables.CreateEventAsync(new CalendarEvent { RowKey = key });

    var events = await Tables.ListEventsAsync(new DateOnly(2028, 2, 29));

    Assert.Equal(expected, events.Any(ev => ev.RowKey == key));
  }

  [Fact]
  public async Task ListIssuesAndArticles_DefaultCutoff_ExcludesPastPublications()
  {
    await ArticleData.CreateIssueAsync("2000-01-01", tables: Tables);
    await ArticleData.CreateIssueAsync("2099-01-01", tables: Tables);

    var newsletters = await Tables.ListNewslettersAsync();
    var articles = await Tables.ListArticlesAsync();

    Assert.Equal("2099-01-01", Assert.Single(newsletters).RowKey);
    Assert.Equal("2099-01-01_intro", Assert.Single(articles).RowKey);
  }
}
