using System.Globalization;
using Azure;
using Azure.Data.Tables;
using NewsletterBuilder.Entities;

namespace NewsletterBuilder;

public class TableService
{
  internal sealed record Settings(TableServiceClient Client, string PartitionKey);

  internal static Settings Defaults { get; set; }

  public static void Configure(string connectionString, string partitionKey) =>
    Defaults = new Settings(new TableServiceClient(connectionString), partitionKey);

  private readonly Settings settings;
  private TableServiceClient Client => (settings ?? Defaults).Client;
  internal string StoragePartitionKey => (settings ?? Defaults).PartitionKey;

  public TableService() { }

  internal TableService(TableServiceClient client, string partitionKey) =>
    settings = new Settings(client, partitionKey);

  private static readonly string[] selectPartitionKey = ["PartitionKey"];
  private static readonly string[] selectRowKey = ["RowKey"];

  internal static bool IsValidRowKey(string key) =>
    key.Length is > 0 and <= 1024 && !key.Any(c => char.IsControl(c) || c is '/' or '\\' or '#' or '?');

  // Reduces cold start latency by several seconds
  public static async Task WarmUpAsync()
  {
    var client = Defaults.Client;
    var nonExistentKey = "warmup";
    var tasks = new[]
    {
      client.GetTableClient("newsletters").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync(),
      client.GetTableClient("articles").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync(),
      client.GetTableClient("events").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync(),
      client.GetTableClient("users").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync(),
      client.GetTableClient("recipients").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync(),
      client.GetTableClient("imagehashes").QueryAsync<TableEntity>(o => o.PartitionKey == nonExistentKey).ToListAsync()
    };
    await Task.WhenAll(tasks);
  }

  public async Task<User> GetUserAsync(string username)
  {
    var table = Client.GetTableClient("users");
    var result = await table.GetEntityIfExistsAsync<User>(StoragePartitionKey, username);
    return result.HasValue ? result.Value : null;
  }

  public async Task<List<User>> ListUsersAsync()
  {
    var table = Client.GetTableClient("users");
    return await table.QueryAsync<User>(o => o.PartitionKey == StoragePartitionKey).ToListAsync();
  }

  public async Task CreateUserAsync(User user)
  {
    ArgumentNullException.ThrowIfNull(user);
    user.PartitionKey = StoragePartitionKey;
    var table = Client.GetTableClient("users");
    await table.AddEntityAsync(user);
  }

  public async Task DeleteUserAsync(string username)
  {
    var table = Client.GetTableClient("users");
    await table.DeleteEntityAsync(StoragePartitionKey, username);
  }

  public async Task<Newsletter> GetNewsletterAsync(string date)
  {
    var table = Client.GetTableClient("newsletters");
    var result = await table.GetEntityIfExistsAsync<Newsletter>(StoragePartitionKey, date);
    return result.HasValue ? result.Value : null;
  }

  public async Task<List<Newsletter>> ListNewslettersAsync(DateOnly? effectiveDate = null)
  {
    var table = Client.GetTableClient("newsletters");
    var today = (effectiveDate ?? DateOnly.FromDateTime(DateTime.Today)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    return await table.QueryAsync<Newsletter>(o => o.PartitionKey == StoragePartitionKey && o.RowKey.CompareTo(today) >= 0).ToListAsync();
  }

  public async Task CreateNewsletterAsync(Newsletter newsletter)
  {
    ArgumentNullException.ThrowIfNull(newsletter);
    newsletter.PartitionKey = StoragePartitionKey;
    var table = Client.GetTableClient("newsletters");
    await table.AddEntityAsync(newsletter);
  }

  public async Task DeleteNewsletterAsync(string date)
  {
    var table = Client.GetTableClient("newsletters");
    await table.DeleteEntityAsync(StoragePartitionKey, date);
  }

  public async Task UpdateNewsletterAsync(Newsletter newsletter)
  {
    var table = Client.GetTableClient("newsletters");
    await table.UpdateEntityAsync(newsletter, ETag.All, TableUpdateMode.Replace);
  }

  public async Task<Article> GetArticleAsync(string key)
  {
    var table = Client.GetTableClient("articles");
    var result = await table.GetEntityIfExistsAsync<Article>(StoragePartitionKey, key);
    return result.HasValue ? result.Value : null;
  }

  public async Task<List<Article>> ListArticlesAsync(string date = null, DateOnly? effectiveDate = null)
  {
    var table = Client.GetTableClient("articles");

    if (date is null)
    {
      var today = (effectiveDate ?? DateOnly.FromDateTime(DateTime.Today)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
      return await table.QueryAsync<Article>(o => o.PartitionKey == StoragePartitionKey && o.RowKey.CompareTo(today) >= 0).ToListAsync();
    }
    var nextDay = DateOnly.ParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    return await table.QueryAsync<Article>(o => o.PartitionKey == StoragePartitionKey && o.RowKey.CompareTo(date) >= 0 && o.RowKey.CompareTo(nextDay) < 0).ToListAsync();
  }

  public async Task CreateArticleAsync(Article article)
  {
    ArgumentNullException.ThrowIfNull(article);
    article.PartitionKey = StoragePartitionKey;
    var table = Client.GetTableClient("articles");
    var response = await table.AddEntityAsync(article);
    // Keep the exact table ETag, including any quotes, for conditional deletion.
    article.ETag = response.Headers.TryGetValue("ETag", out var tag) ? new ETag(tag) : default;
  }

  internal async Task<bool> TryCreateAndAppendArticleAsync(Article article, Newsletter newsletter)
  {
    await CreateArticleAsync(article);
    var table = Client.GetTableClient("newsletters");
    const int maxAttempts = 3;
    for (var attempt = 0; newsletter is not null; attempt++)
    {
      var order = newsletter.ArticleOrder?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
      var listed = order.Contains(article.ShortName);
      if (attempt == maxAttempts)
      {
        if (listed) return true;
        break;
      }

      var updatedOrder = string.Join(',', listed ? order : order.Append(article.ShortName));
      if (newsletter.ArticleOrder == updatedOrder && newsletter.LastPublished is null) return true;
      newsletter.ArticleOrder = updatedOrder;
      newsletter.LastPublished = null;
      try
      {
        await table.UpdateEntityAsync(newsletter, newsletter.ETag, TableUpdateMode.Replace);
        return true;
      }
      catch (RequestFailedException ex) when (ex.Status is 404 or 412)
      {
        newsletter = await GetNewsletterAsync(article.Date);
      }
    }

    // The two tables cannot share a transaction. Only undo our own unchanged insert after a definite conflict.
    if (article.ETag != default)
    {
      try
      {
        await Client.GetTableClient("articles").DeleteEntityAsync(StoragePartitionKey, article.RowKey, article.ETag);
      }
      catch (RequestFailedException ex) when (ex.Status is 404 or 412)
      {
        // Another writer has already removed or changed the draft.
      }
    }
    return false;
  }

  public async Task DeleteArticleAsync(string key)
  {
    var table = Client.GetTableClient("articles");
    await table.DeleteEntityAsync(StoragePartitionKey, key);
  }

  public async Task UpdateArticleAsync(Article article)
  {
    ArgumentNullException.ThrowIfNull(article);
    var table = Client.GetTableClient("articles");
    var resp = await table.UpdateEntityAsync(article, article.ETag, TableUpdateMode.Replace);
    article.ETag = resp.Headers.ETag.Value;
  }

  public async Task<List<StoredImageHash>> ListImageHashesAsync()
  {
    var table = Client.GetTableClient("imagehashes");
    return await table.QueryAsync<StoredImageHash>(o => o.PartitionKey == StoragePartitionKey, select: ["RowKey", "Sha256", "PerceptualHash"]).ToListAsync();
  }

  public async Task UpsertImageHashAsync(StoredImageHash imageHash)
  {
    ArgumentNullException.ThrowIfNull(imageHash);
    imageHash.PartitionKey = StoragePartitionKey;
    var table = Client.GetTableClient("imagehashes");
    await table.UpsertEntityAsync(imageHash, TableUpdateMode.Replace);
  }

  public async Task DeleteImageHashAsync(string imageName)
  {
    var table = Client.GetTableClient("imagehashes");
    try
    {
      await table.DeleteEntityAsync(StoragePartitionKey, imageName, ETag.All);
    }
    catch (RequestFailedException ex) when (ex.Status == 404)
    {
    }
  }

  public async Task<CalendarEvent> GetEventAsync(string key)
  {
    var table = Client.GetTableClient("events");
    var result = await table.GetEntityIfExistsAsync<CalendarEvent>(StoragePartitionKey, key);
    return result.HasValue ? result.Value : null;
  }

  public async Task<List<CalendarEvent>> ListEventsAsync(DateOnly? effectiveDate = null)
  {
    var table = Client.GetTableClient("events");
    var todayDate = effectiveDate ?? DateOnly.FromDateTime(DateTime.Today);
    var twoWeeksAgo = todayDate.AddDays(-14).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    var today = todayDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    return (await table.QueryAsync<CalendarEvent>(o => o.PartitionKey == StoragePartitionKey && o.RowKey.CompareTo(twoWeeksAgo) >= 0).ToListAsync())
      .Where(o => string.CompareOrdinal(o.EndDate, today) > 0).ToList();
  }

  public async Task CreateEventAsync(CalendarEvent ev)
  {
    ArgumentNullException.ThrowIfNull(ev);
    ev.PartitionKey = StoragePartitionKey;
    var table = Client.GetTableClient("events");
    await table.AddEntityAsync(ev);
  }

  public async Task ApproveEventAsync(string key)
  {
    var table = Client.GetTableClient("events");
    await table.UpdateEntityAsync(new CalendarEvent { PartitionKey = StoragePartitionKey, RowKey = key, IsApproved = true }, ETag.All, TableUpdateMode.Merge);
  }

  public async Task DeleteEventAsync(string key)
  {
    var table = Client.GetTableClient("events");
    await table.DeleteEntityAsync(StoragePartitionKey, key);
  }

  public async Task MoveArticleAsync(string originalArticleKey, Article newArticle, Newsletter source, Newsletter dest)
  {
    ArgumentNullException.ThrowIfNull(newArticle);
    var articlesTable = Client.GetTableClient("articles");
    newArticle.PartitionKey = StoragePartitionKey;
    var articlesBatch = new List<TableTransactionAction>() {
      new(TableTransactionActionType.Add, newArticle),
      new(TableTransactionActionType.Delete, new Article { PartitionKey = StoragePartitionKey, RowKey = originalArticleKey }, ETag.All)
    };
    await articlesTable.SubmitTransactionAsync(articlesBatch);

    var newslettersTable = Client.GetTableClient("newsletters");
    var newslettersBatch = new List<TableTransactionAction>() {
      new(TableTransactionActionType.UpdateReplace, source, ETag.All),
      new(TableTransactionActionType.UpdateReplace, dest, ETag.All)
    };
    await newslettersTable.SubmitTransactionAsync(newslettersBatch);
  }

  public async Task<int> CountRecipientsAsync()
  {
    var table = Client.GetTableClient("recipients");
    return await table.QueryAsync<Recipient>(o => o.PartitionKey == StoragePartitionKey, select: selectPartitionKey).CountAsync();
  }

  public async Task<IList<string>> ListRecipientsAsync()
  {
    var table = Client.GetTableClient("recipients");
    var result = await table.QueryAsync<Recipient>(o => o.PartitionKey == StoragePartitionKey, select: selectRowKey).ToListAsync();
    return result.Select(o => o.RowKey).ToList();
  }

  public async Task ReplaceRecipientsAsync(IList<string> recipients)
  {
    ArgumentNullException.ThrowIfNull(recipients);
    recipients = recipients.Select(o => o.Trim().ToLowerInvariant()).Where(o => o.Contains('@', StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
    var table = Client.GetTableClient("recipients");
    var existing = await table.QueryAsync<Recipient>(o => o.PartitionKey == StoragePartitionKey).ToListAsync();
    var existingHashSet = new HashSet<string>(existing.Select(o => o.RowKey), StringComparer.OrdinalIgnoreCase);
    var newHashSet = new HashSet<string>(recipients, StringComparer.OrdinalIgnoreCase);

    var allOperations = new List<TableTransactionAction>();
    foreach (var newRecipient in recipients.Where(o => !existingHashSet.Contains(o)))
    {
      allOperations.Add(new TableTransactionAction(TableTransactionActionType.Add, new Recipient { PartitionKey = StoragePartitionKey, RowKey = newRecipient }));
    }
    foreach (var existingRecipient in existing.Where(o => !newHashSet.Contains(o.RowKey)))
    {
      allOperations.Add(new TableTransactionAction(TableTransactionActionType.Delete, new Recipient { PartitionKey = StoragePartitionKey, RowKey = existingRecipient.RowKey }, ETag.All));
    }

    var batches = allOperations.Select((o, i) => new { Index = i, Value = o }).GroupBy(o => o.Index / 100).Select(o => o.Select(v => v.Value).ToList()).ToList();

    foreach (var batch in batches)
    {
      await table.SubmitTransactionAsync(batch);
    }
  }

  internal async Task<bool> TryReplaceUsersAsync(Dictionary<string, (string FirstName, string DisplayName)> users)
  {
    var existing = await ListUsersAsync();
    var byUsername = existing.ToLookup(o => o.RowKey.Trim(), StringComparer.OrdinalIgnoreCase);
    var operations = new List<TableTransactionAction>();
    foreach (var (username, names) in users)
    {
      var matches = byUsername[username];
      var user = matches.FirstOrDefault(o => o.RowKey == username) ?? matches.FirstOrDefault();
      if (matches.Any(o => o.IsEditor != user.IsEditor || o.IsAdmin != user.IsAdmin)) return false;
      if (user?.RowKey == username)
      {
        if (user.FirstName == names.FirstName && user.DisplayName == names.DisplayName) continue;
        user.FirstName = names.FirstName;
        user.DisplayName = names.DisplayName;
        operations.Add(new(TableTransactionActionType.UpdateMerge, user, user.ETag));
        continue;
      }

      // An older import may have used a mixed-case row key. Migrate its roles to the sign-in key.
      operations.Add(new(TableTransactionActionType.Add, new User
      {
        PartitionKey = StoragePartitionKey,
        RowKey = username,
        FirstName = names.FirstName,
        DisplayName = names.DisplayName,
        IsEditor = user?.IsEditor ?? false,
        IsAdmin = user?.IsAdmin ?? false
      }));
    }

    foreach (var user in existing.Where(o => !users.ContainsKey(o.RowKey)))
      operations.Add(new(TableTransactionActionType.Delete, user, user.ETag));

    var table = Client.GetTableClient("users");
    foreach (var batch in operations.Chunk(100))
    {
      await table.SubmitTransactionAsync(batch);
    }
    return true;
  }
}

public static class QueryExtensions
{
  public static async Task<List<T>> ToListAsync<T>(this AsyncPageable<T> query)
  {
    ArgumentNullException.ThrowIfNull(query);
    var list = new List<T>();
    await foreach (var item in query)
    {
      list.Add(item);
    }
    return list;
  }

  public static async Task<int> CountAsync<T>(this AsyncPageable<T> query)
  {
    ArgumentNullException.ThrowIfNull(query);
    var count = 0;
    await foreach (var item in query)
    {
      count++;
    }
    return count;
  }
}
