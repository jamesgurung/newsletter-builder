using System.Collections.Concurrent;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace NewsletterBuilder.Tests.Infrastructure;

public sealed class BlobStore : BlobServiceClient
{
  private readonly ConcurrentDictionary<(string Container, string Name), Entry> blobs = new();

  public sealed record Entry(BinaryData Content, string ContentType, string CacheControl = null);

  public BlobStore() => Seed("$web", "list.json", "[]", "application/json");

  public RequestFailedException CopyFailure { get; set; }

  public void Seed(string container, string name, string text, string contentType = "text/plain") =>
    blobs[(container, name)] = new(BinaryData.FromString(text), contentType);

  public Entry Read(string container, string name) => blobs.TryGetValue((container, name), out var entry)
    ? entry : throw new RequestFailedException(404, $"Blob {container}/{name} not found.", "BlobNotFound", null);

  public string ReadText(string container, string name) => Read(container, name).Content.ToString();

  public IEnumerable<string> Names(string container) => blobs.Keys
    .Where(k => k.Container == container).Select(k => k.Name).Order(StringComparer.Ordinal);

  public override BlobContainerClient GetBlobContainerClient(string blobContainerName) => new Container(this, blobContainerName);

  internal sealed class Router : BlobServiceClient
  {
    public override BlobContainerClient GetBlobContainerClient(string blobContainerName) =>
      (NewsletterScope.Current?.Blob ?? throw new InvalidOperationException("Missing test blob scope.")).GetBlobContainerClient(blobContainerName);
  }

  private sealed class Container(BlobStore store, string container) : BlobContainerClient
  {
    public override BlobClient GetBlobClient(string blobName) => new Blob(store, container, blobName);

    protected override BlockBlobClient GetBlockBlobClientCore(string blobName) => new Block(store, container, blobName);

    public override AsyncPageable<BlobItem> GetBlobsAsync(GetBlobsOptions options, CancellationToken cancellationToken)
    {
      var matches = store.Names(container).Where(name => name.StartsWith(options.Prefix, StringComparison.Ordinal))
        .Select(name => BlobsModelFactory.BlobItem(name: name)).ToList();
      return AsyncPageable<BlobItem>.FromPages([Page<BlobItem>.FromValues(matches, null, null)]);
    }

    public override Task<Response<bool>> DeleteBlobIfExistsAsync(string blobName, DeleteSnapshotsOption snapshotsOption,
      BlobRequestConditions conditions, CancellationToken cancellationToken) =>
      Task.FromResult(Response.FromValue(store.blobs.TryRemove((container, blobName), out _), null));
  }

  private sealed class Blob(BlobStore store, string container, string name) : BlobClient
  {
    public override Task<Response<bool>> ExistsAsync(CancellationToken cancellationToken) =>
      Task.FromResult(Response.FromValue(store.blobs.ContainsKey((container, name)), null));

    public override Task<Response<BlobDownloadResult>> DownloadContentAsync() =>
      Task.FromResult(Response.FromValue(BlobsModelFactory.BlobDownloadResult(store.Read(container, name).Content), null));
  }

  private sealed class Block(BlobStore store, string container, string name) : BlockBlobClient
  {
    public override Uri Uri => new($"https://storage.example.invalid/{container}/{name}");

    public override async Task<Response<BlobContentInfo>> UploadAsync(Stream content, BlobUploadOptions options, CancellationToken cancellationToken)
    {
      var data = await BinaryData.FromStreamAsync(content, cancellationToken);
      store.blobs[(container, name)] = new(data, options.HttpHeaders?.ContentType, options.HttpHeaders?.CacheControl);
      return Response.FromValue(BlobsModelFactory.BlobContentInfo(), null);
    }

    public override Task<Response<BlobCopyInfo>> SyncCopyFromUriAsync(Uri source, BlobCopyFromUriOptions options, CancellationToken cancellationToken)
    {
      if (store.CopyFailure != null) throw store.CopyFailure;
      var parts = System.Uri.UnescapeDataString(source.AbsolutePath).TrimStart('/').Split('/', 2);
      store.blobs[(container, name)] = store.Read(parts[0], parts[1]);
      return Task.FromResult(Response.FromValue(BlobsModelFactory.BlobCopyInfo(default, default, null, "copy", CopyStatus.Success), null));
    }

    public override Task<Response> DeleteAsync(DeleteSnapshotsOption snapshotsOption, BlobRequestConditions conditions, CancellationToken cancellationToken)
    {
      if (!store.blobs.TryRemove((container, name), out _))
        throw new RequestFailedException(404, "Blob not found.");
      return Task.FromResult<Response>(null);
    }

    public override Task<Response<BlobDownloadResult>> DownloadContentAsync() =>
      Task.FromResult(Response.FromValue(BlobsModelFactory.BlobDownloadResult(store.Read(container, name).Content), null));

    public override Task<Response<BlobInfo>> SetHttpHeadersAsync(BlobHttpHeaders httpHeaders, BlobRequestConditions conditions, CancellationToken cancellationToken)
    {
      store.blobs[(container, name)] = store.Read(container, name) with { ContentType = httpHeaders.ContentType, CacheControl = httpHeaders.CacheControl };
      return Task.FromResult(Response.FromValue(BlobsModelFactory.BlobInfo(default, default), null));
    }
  }
}
