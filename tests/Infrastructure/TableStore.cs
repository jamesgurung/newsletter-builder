using System.Linq.Expressions;
using Azure;
using Azure.Core;
using Azure.Data.Tables;

namespace NewsletterBuilder.Tests.Infrastructure;

// Standalone services receive an isolated client directly. The HTTP host resolves
// the current test's store at the SDK boundary.
public sealed class TableStore : TableServiceClient
{
  private readonly Dictionary<string, MemoryTable> tables = [];

  public override TableClient GetTableClient(string name)
  {
    lock (tables)
    {
      if (!tables.TryGetValue(name, out var table))
        tables.Add(name, table = new MemoryTable());
      return table;
    }
  }

  public void DelayNextQuery(string name, Task delay) => ((MemoryTable)GetTableClient(name)).NextQueryDelay = delay;
  public void FailNextLookup(string name, RequestFailedException failure) => ((MemoryTable)GetTableClient(name)).NextLookupFailure = failure;

  private sealed class DelayedQuery<T>(Task delay, AsyncPageable<T> query) : AsyncPageable<T> where T : notnull
  {
    public override async IAsyncEnumerable<Page<T>> AsPages(string continuationToken = null, int? pageSizeHint = null)
    {
      await delay;
      await foreach (var page in query.AsPages(continuationToken, pageSizeHint)) yield return page;
    }
  }

  internal sealed class Router : TableServiceClient
  {
    public override TableClient GetTableClient(string tableName) =>
      (NewsletterScope.Current?.Table ?? throw new InvalidOperationException("Enter a test table scope first.")).GetTableClient(tableName);
  }

  private sealed class MemoryTable : TableClient
  {
    private Dictionary<(string Partition, string Row), ITableEntity> rows = [];
    private readonly Lock sync = new();
    private int revision;
    public Task NextQueryDelay { get; set; }
    public RequestFailedException NextLookupFailure { get; set; }

    public override Task<NullableResponse<T>> GetEntityIfExistsAsync<T>(string partitionKey, string rowKey,
      IEnumerable<string> select, CancellationToken cancellationToken)
    {
      lock (sync)
      {
        if (NextLookupFailure is { } failure)
        {
          NextLookupFailure = null;
          throw failure;
        }
        rows.TryGetValue((partitionKey, rowKey), out var row);
        return Task.FromResult<NullableResponse<T>>(new Lookup<T>(row is null ? default : (T)Copy(row)));
      }
    }

    public override AsyncPageable<T> QueryAsync<T>(Expression<Func<T, bool>> filter, int? maxPerPage,
      IEnumerable<string> select, CancellationToken cancellationToken)
    {
      lock (sync)
      {
        var records = rows.Values.OfType<T>().Where(filter.Compile()).OrderBy(row => row.RowKey, StringComparer.Ordinal)
          .Select(row => (T)Copy(row)).ToArray();
        // Small pages exercise the application's asynchronous enumerators.
        var pageSize = maxPerPage ?? 25;
        var pages = records.Chunk(pageSize).Select((page, index) =>
          Page<T>.FromValues(page, (index + 1) * pageSize < records.Length ? page[^1].RowKey : null, new TableResponse(200)));
        var query = AsyncPageable<T>.FromPages(pages);
        if (NextQueryDelay is not { } delay) return query;
        NextQueryDelay = null;
        return new DelayedQuery<T>(delay, query);
      }
    }

    public override Task<Response> AddEntityAsync<T>(T entity, CancellationToken cancellationToken) =>
      Write(new(TableTransactionActionType.Add, entity));

    public override Task<Response> DeleteEntityAsync(string partitionKey, string rowKey, ETag ifMatch,
      CancellationToken cancellationToken) =>
      Write(new(TableTransactionActionType.Delete, new TableEntity(partitionKey, rowKey), ifMatch));

    public override Task<Response> UpdateEntityAsync<T>(T entity, ETag ifMatch, TableUpdateMode mode, CancellationToken cancellationToken) =>
      Write(new(mode == TableUpdateMode.Replace ? TableTransactionActionType.UpdateReplace : TableTransactionActionType.UpdateMerge, entity, ifMatch));

    public override Task<Response> UpsertEntityAsync<T>(T entity, TableUpdateMode mode, CancellationToken cancellationToken) =>
      Write(new(mode == TableUpdateMode.Replace ? TableTransactionActionType.UpsertReplace : TableTransactionActionType.UpsertMerge, entity));

    private Task<Response> Write(TableTransactionAction action)
    {
      lock (sync)
        return Task.FromResult<Response>(Apply(rows, action));
    }

    public override Task<Response<IReadOnlyList<Response>>> SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions,
      CancellationToken cancellationToken)
    {
      lock (sync)
      {
        var actions = transactionActions.ToArray();
        if (actions.Length is < 1 or > 100 || actions.Select(a => a.Entity.PartitionKey).Distinct().Count() != 1)
          throw new RequestFailedException(400, "Table batches require 1 to 100 operations in a single partition.");
        var updated = new Dictionary<(string, string), ITableEntity>(rows);
        var results = actions.Select(action => Apply(updated, action)).ToArray();
        rows = updated;
        return Task.FromResult(Response.FromValue<IReadOnlyList<Response>>(results, new TableResponse(202)));
      }
    }

    private TableResponse Apply(Dictionary<(string, string), ITableEntity> target, TableTransactionAction action)
    {
      var entity = action.Entity;
      var key = (entity.PartitionKey, entity.RowKey);
      var exists = target.TryGetValue(key, out var existing);
      if (exists && action.ActionType == TableTransactionActionType.Add)
        throw new RequestFailedException(409, "Entity already exists.");
      if (!exists && action.ActionType is TableTransactionActionType.Delete or TableTransactionActionType.UpdateMerge or TableTransactionActionType.UpdateReplace)
        throw new RequestFailedException(404, "Entity not found.");
      if (exists && action.ETag != default && action.ETag != ETag.All && action.ETag != existing.ETag)
        throw new RequestFailedException(412, "The entity has changed.");
      if (action.ActionType == TableTransactionActionType.Delete)
      {
        target.Remove(key);
        return new TableResponse(204);
      }

      var merge = exists && action.ActionType is TableTransactionActionType.UpdateMerge or TableTransactionActionType.UpsertMerge;
      var saved = Copy(entity, merge ? Copy(existing) : null);
      saved.ETag = new ETag($"\"{++revision}\"");
      saved.Timestamp = new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(revision);
      target[key] = saved;
      return new TableResponse(204, saved.ETag.ToString());
    }

    private static ITableEntity Copy(ITableEntity source, ITableEntity target = null)
    {
      target ??= (ITableEntity)Activator.CreateInstance(source.GetType());
      foreach (var property in source.GetType().GetProperties().Where(p => p.CanWrite))
      {
        if (property.GetValue(source) is { } value)
          property.SetValue(target, value);
      }

      return target;
    }
  }

  private sealed class Lookup<T>(T value) : NullableResponse<T>
  {
    public override bool HasValue => value is not null;
    public override T Value => HasValue ? value : throw new InvalidOperationException("Entity not found.");
    public override Response GetRawResponse() => new TableResponse(HasValue ? 200 : 404);
  }

  private sealed class TableResponse(int status, string etag = null) : Response
  {
    public override int Status => status;
    public override string ReasonPhrase => string.Empty;
    public override Stream ContentStream { get; set; }
    public override string ClientRequestId { get; set; }
    public override void Dispose() { }
    protected override bool ContainsHeader(string name) => etag is not null && name.Equals("ETag", StringComparison.OrdinalIgnoreCase);
    protected override bool TryGetHeader(string name, out string value)
    {
      value = ContainsHeader(name) ? etag : null;
      return value is not null;
    }
    protected override bool TryGetHeaderValues(string name, out IEnumerable<string> values)
    {
      values = ContainsHeader(name) ? [etag] : [];
      return ContainsHeader(name);
    }
    protected override IEnumerable<HttpHeader> EnumerateHeaders() => etag is null ? [] : [new HttpHeader("ETag", etag)];
  }
}
