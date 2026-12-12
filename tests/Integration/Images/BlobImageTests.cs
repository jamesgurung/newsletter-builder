using System.Globalization;
using Microsoft.AspNetCore.WebUtilities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Images;

[Trait("Category", "Integration")]
[Trait("Feature", "Images")]
[Trait("Infrastructure", "InProcess")]
public class BlobImageTests
{
  private const string Article = "2032-05-01_music";
  private const string Other = "2032-05-01_musicclub";
  private const string Folder = BlobScope.Prefix + "/" + Article + "/";

  [Theory]
  [InlineData("photo.JPG", "image/jpeg")]
  [InlineData("photo.png", "image/png")]
  public async Task UploadImage_SupportedExtension_PreservesBytesAndContentType(string name, string contentType)
  {
    var scope = new BlobScope();
    var service = scope.Service;
    byte[] bytes = [1, 2, 3];
    using var content = new MemoryStream(bytes);

    await service.UploadImageAsync(Article, name, content);

    Assert.True(await service.ImageExistsAsync(Article, name));
    Assert.Equal(bytes, await service.DownloadImageAsync(Article, name));
    Assert.Equal(contentType, scope.Store.Read("photos", Folder + name).ContentType);
    Assert.False(await service.ImageExistsAsync(Other, name));
  }

  [Fact]
  public async Task DeleteImage_RepeatedDelete_ReportsWhetherImageExisted()
  {
    var scope = new BlobScope();
    scope.Store.Seed("photos", Folder + "cover.jpg", "photo");
    var service = scope.Service;

    Assert.True(await service.DeleteImageAsync(Article, "cover.jpg"));
    Assert.False(await service.DeleteImageAsync(Article, "cover.jpg"));
    Assert.False(await service.ImageExistsAsync(Article, "cover.jpg"));
  }

  [Fact]
  public async Task DeleteArticleImages_SharedNamePrefix_DeletesOnlyImagesInExactArticleFolder()
  {
    var scope = new BlobScope();
    scope.Store.Seed("photos", Folder + "one.jpg", "one");
    scope.Store.Seed("photos", Folder + "two.png", "two");
    scope.Store.Seed("photos", BlobScope.Prefix + "/" + Other + "/one.jpg", "keep");
    var service = scope.Service;

    var removed = await service.DeleteArticleImagesAsync(Article);

    Assert.Equal(["one.jpg", "two.png"], removed.Order());
    Assert.Empty(await service.DeleteArticleImagesAsync(Article));
    Assert.True(await service.ImageExistsAsync(Other, "one.jpg"));
  }

  [Fact]
  public async Task MoveImages_NewArticle_CopiesBytesAndRemovesSourceImages()
  {
    var scope = new BlobScope();
    scope.Store.Seed("photos", Folder + "cover.jpg", "cover");
    scope.Store.Seed("photos", Folder + "logo.png", "logo");
    var service = scope.Service;

    await service.MoveImagesAsync(Article, Other);

    Assert.False(await service.ImageExistsAsync(Article, "cover.jpg"));
    Assert.False(await service.ImageExistsAsync(Article, "logo.png"));
    Assert.Equal("cover"u8.ToArray(), await service.DownloadImageAsync(Other, "cover.jpg"));
    Assert.Equal("logo"u8.ToArray(), await service.DownloadImageAsync(Other, "logo.png"));
  }

  [Fact]
  public async Task MoveImages_CopyDenied_ReportsFailureAndPreservesSource()
  {
    var scope = new BlobScope();
    scope.Store.Seed("photos", Folder + "cover.jpg", "cover");
    scope.Store.CopyFailure = new Azure.RequestFailedException(403, "Copy denied.");
    var service = scope.Service;

    var failure = await Assert.ThrowsAsync<Azure.RequestFailedException>(() => service.MoveImagesAsync(Article, Other));

    Assert.Equal(403, failure.Status);
    Assert.Equal("cover"u8.ToArray(), await service.DownloadImageAsync(Article, "cover.jpg"));
    Assert.False(await service.ImageExistsAsync(Other, "cover.jpg"));
  }

  [Theory]
  [InlineData(false, "c", 1440)]
  [InlineData(true, "b", 5)]
  public void GetSasQueryString_ImageScope_GrantsTimeLimitedHttpsReadAccess(bool singleImage, string resource, int expiryMinutes)
  {
    var scope = new BlobScope();
    var service = scope.Service;

    var issued = scope.Clock.GetUtcNow();
    var query = QueryHelpers.ParseQuery(singleImage ? service.GetSasQueryString(Article, "photo.jpg") : service.GetSasQueryString());

    Assert.Equal(resource, query["sr"].ToString());
    Assert.Equal("r", query["sp"].ToString());
    Assert.Equal("https", query["spr"].ToString());
    Assert.False(string.IsNullOrEmpty(query["sig"]));
    var start = DateTimeOffset.Parse(query["st"].ToString(), CultureInfo.InvariantCulture);
    var end = DateTimeOffset.Parse(query["se"].ToString(), CultureInfo.InvariantCulture);
    Assert.Equal(issued.AddMinutes(-2), start);
    Assert.Equal(issued.AddMinutes(expiryMinutes), end);
  }
}
