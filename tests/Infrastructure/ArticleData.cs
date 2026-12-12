using NewsletterBuilder.Entities;

namespace NewsletterBuilder.Tests.Infrastructure;

internal static class ArticleData
{
  public const string Date = "2040-03-09";
  public const string Key = Date + "_music";
  public const string Draft = """{"headline":"Concert","sections":[{"text":"The choir performed."}]}""";
  public static readonly DateTime Published = new(2040, 3, 8, 12, 0, 0, DateTimeKind.Utc);

  public static async Task CreateIssueAsync(string date = Date, string order = null, TableService tables = null)
  {
    tables ??= new TableService();
    await tables.CreateNewsletterAsync(new Newsletter { RowKey = date, Deadline = date, ArticleOrder = order, LastPublished = Published });
    await tables.CreateArticleAsync(new Article { RowKey = date + "_intro", Title = "Intro", Owner = "editor", Contributors = "editor" });
  }

  public static async Task<Article> CreateArticleAsync(string key = Key, string content = Draft, bool submitted = false, bool approved = false)
  {
    var tables = new TableService();
    await tables.CreateArticleAsync(new Article
    {
      RowKey = key,
      Title = "Music",
      Owner = "alex",
      Contributors = "alex,sam",
      Content = content,
      IsSubmitted = submitted,
      IsApproved = approved
    });
    return await tables.GetArticleAsync(key);
  }
}
