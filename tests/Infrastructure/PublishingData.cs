using NewsletterBuilder.Entities;

namespace NewsletterBuilder.Tests.Infrastructure;

internal static class PublishingData
{
  public const string Date = "2099-03-14";
  public const string Intro = """
    {"headline":"School News","sections":[{"text":"A brilliant week."}]}
    """;

  public static async Task CreateAsync(string date = Date, bool cover = true, bool approved = true,
    DateTime? published = null, bool sent = false, string order = "", string introTitle = "Intro")
  {
    var tables = new TableService();
    await tables.CreateNewsletterAsync(new Newsletter
    {
      RowKey = date, Deadline = date, ArticleOrder = order, CoverPhoto = cover ? "cover.png" : null,
      LastPublished = published, IsSent = sent
    });
    await tables.CreateArticleAsync(new Article
    {
      RowKey = date + "_intro", Title = introTitle, Contributors = "editor", Owner = "editor", Content = Intro,
      IsSubmitted = approved, IsApproved = approved
    });
  }
}
