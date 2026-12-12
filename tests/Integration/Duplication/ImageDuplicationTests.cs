using System.Security.Cryptography;
using Azure;
using CoenM.ImageHash;
using CoenM.ImageHash.HashAlgorithms;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Duplication;

[Trait("Category", "Integration")]
[Trait("Infrastructure", "InProcess")]
[Trait("Feature", "Duplication")]
public sealed class ImageDuplicationTests : TableServiceTest, IDisposable
{
  private readonly byte[] image = ImageData.Png;
  private readonly ImageHashPartition cache;

  public ImageDuplicationTests() => cache = new ImageHashPartition(Tables.StoragePartitionKey);
  public void Dispose() => cache.Dispose();

  [Fact]
  public async Task CheckAndStoreImage_NewThenIdenticalFile_PersistsBothAndFlagsOnlySecond()
  {
    var service = new DuplicationDetectionService(Tables);

    Assert.False(await service.CheckAndStoreImageAsync("original.png", image));
    Assert.True(await service.CheckAndStoreImageAsync("copy.png", image));

    var stored = await Tables.ListImageHashesAsync();
    Assert.Equal(["copy.png", "original.png"], stored.Select(row => row.RowKey));
    Assert.All(stored, row => Assert.Equal(Convert.ToHexString(SHA256.HashData(image)), row.Sha256));
  }

  [Theory]
  [InlineData("existing.png", false)]
  [InlineData("other.png", true)]
  public async Task CheckAndStoreImage_Replacement_ExcludesOnlyNamedOriginal(string excluded, bool duplicate)
  {
    var service = new DuplicationDetectionService(Tables);
    await service.CheckAndStoreImageAsync("existing.png", image);

    Assert.Equal(duplicate, await service.CheckAndStoreImageAsync("new.png", image, excluded));
  }

  [Theory]
  [InlineData(6, true)]
  [InlineData(7, false)]
  public async Task CheckAndStoreImage_PerceptualDistanceBoundary_FlagsOnlyWithinSixBits(int distance, bool expected)
  {
    using var stream = new MemoryStream(image);
    var hash = unchecked((long)new PerceptualHash().Hash(stream));
    await Tables.UpsertImageHashAsync(new StoredImageHash
    {
      RowKey = "previous.png",
      Sha256 = new string('0', 64),
      PerceptualHash = hash ^ ((1L << distance) - 1)
    });

    var duplicate = await new DuplicationDetectionService(Tables).CheckAndStoreImageAsync("new.png", image);

    Assert.Equal(expected, duplicate);
  }

  [Fact]
  public async Task DeleteImageHash_DeletedTwice_RemovesFileFromStorageAndFutureMatches()
  {
    var service = new DuplicationDetectionService(Tables);
    await service.CheckAndStoreImageAsync("old.png", image);

    await service.DeleteImageHashAsync("old.png");
    await service.DeleteImageHashAsync("old.png");

    Assert.Empty(await Tables.ListImageHashesAsync());
    Assert.False(await service.CheckAndStoreImageAsync("new.png", image));
  }

  [Fact]
  public async Task CheckAndStoreImage_ResubmittedFilename_DoesNotFlagItself()
  {
    var service = new DuplicationDetectionService(Tables);
    await service.CheckAndStoreImageAsync("retained.png", image);

    Assert.False(await service.CheckAndStoreImageAsync("retained.png", image));
    Assert.Single(await Tables.ListImageHashesAsync());
  }

  [Fact]
  public async Task CheckAndStoreImage_FailedLoadDuringDeletion_RetriesWithoutRestoringDeletedHash()
  {
    var service = new DuplicationDetectionService(Tables);
    var sha = Convert.ToHexString(SHA256.HashData(image));
    await Tables.UpsertImageHashAsync(new StoredImageHash { RowKey = "old.png", Sha256 = sha });
    var query = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Store.DelayNextQuery("imagehashes", query.Task);

    var checking = service.CheckAndStoreImageAsync("attempt.png", image);
    var deleting = service.DeleteImageHashAsync("old.png");
    query.SetException(new RequestFailedException(503, "Storage temporarily unavailable."));

    var error = await Assert.ThrowsAsync<RequestFailedException>(() => checking);
    Assert.Equal(503, error.Status);
    await deleting;
    Assert.Empty(await Tables.ListImageHashesAsync());
    Assert.False(await service.CheckAndStoreImageAsync("retry.png", image));
    Assert.Equal("retry.png", Assert.Single(await Tables.ListImageHashesAsync()).RowKey);
  }
}
