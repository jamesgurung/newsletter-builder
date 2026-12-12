using Azure.Storage;
using Microsoft.Extensions.Time.Testing;

namespace NewsletterBuilder.Tests.Infrastructure;

internal sealed class BlobScope
{
  public const string Prefix = "test.example";
  public BlobStore Store { get; } = new();
  public FakeTimeProvider Clock { get; } = new();
  public BlobService Service { get; }

  public BlobScope()
  {
    var credential = new StorageSharedKeyCredential("blobtests", Convert.ToBase64String(new byte[32]));
    Service = new BlobService(new BlobService.Settings(Store, credential, Prefix), Clock);
  }
}
