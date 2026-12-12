using System.Net;
using System.Net.Http.Headers;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Images;

[Trait("Category", "Integration")]
[Trait("Feature", "Images")]
public class ImageApiTests(AppFactory factory)
{
  private const string Photos = "/api/articles/" + ArticleData.Key + "/image";

  [Theory]
  [InlineData("", "image/png", "No image submitted.")]
  [InlineData("photo", "image/gif", "Only JPG and PNG images are supported.")]
  public async Task UploadImage_InvalidPayload_ReturnsSpecificError(string payload, string type, string error)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor, "alex");
    using var content = new StringContent(payload);
    content.Headers.ContentType = new MediaTypeHeaderValue(type);

    var response = await client.PostAsync(Photos, content, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(error, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData(Roles.Contributor, "visitor", false, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Contributor, "alex", true, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Contributor, "alex", false, HttpStatusCode.OK)]
  [InlineData(Roles.Editor, "visitor", true, HttpStatusCode.OK)]
  public async Task UploadImage_ExistingArticle_AllowsAssignedDraftContributorOrEditor(string role, string user, bool submitted, HttpStatusCode status)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateArticleAsync(submitted: submitted);
    using var client = await factory.ClientAsync(role, user);
    using var content = new ByteArrayContent(ImageData.Png);
    content.Headers.ContentType = new MediaTypeHeaderValue("image/png");

    var response = await client.PostAsync(Photos, content, TestContext.Current.CancellationToken);

    Assert.Equal(status, response.StatusCode);
    if (status == HttpStatusCode.OK)
    {
      var filename = await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken);
      Assert.EndsWith(".png", filename);
      Assert.True(Guid.TryParse(Path.GetFileNameWithoutExtension(filename), out _));
      Assert.Equal(ImageData.Png, await new BlobService().DownloadImageAsync(ArticleData.Key, filename));
    }
  }

  [Theory]
  [InlineData("describe")]
  [InlineData("duplicate/old.png")]
  public async Task InspectImage_MissingArticle_ReturnsNotFound(string operation)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsync($"{Photos}/new.png/{operation}", null, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    Assert.Equal("Article not found.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CheckReplacement_UnreferencedOriginal_ReturnsValidationError()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Contributor, "alex");

    var response = await client.PostAsync($"{Photos}/new.png/duplicate/unrelated.png", null, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("Invalid replacement image.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task ReplaceImage_IdenticalToOriginal_FlagsDuplicateButPermitsReplacement()
  {
    using var scope = factory.Tables();
    const string original = "choir-original.png";
    const string replacement = "choir-replacement.png";
    await ArticleData.CreateArticleAsync(content: """{"sections":[{"image":"choir-original.png"}]}""");
    using var client = await factory.ClientAsync(Roles.Contributor, "alex");
    var tables = new TableService();
    using var cache = new ImageHashPartition(tables.StoragePartitionKey);
    var blobs = new BlobService();
    using var stream = new MemoryStream(ImageData.Png);
    await blobs.UploadImageAsync(ArticleData.Key, original, stream);
    stream.Position = 0;
    await blobs.UploadImageAsync(ArticleData.Key, replacement, stream);
    scope.Ai.Output.Enqueue("""{"subject":"people","altText":"Students singing."}""");

    var first = await client.PostAsync($"{Photos}/{original}/describe", null, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, first.StatusCode);
    Assert.Equal("Students singing", await first.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));

    var description = await client.PostAsync($"{Photos}/{replacement}/describe", null, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, description.StatusCode);
    Assert.Equal("duplicate", await description.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Single(scope.Ai.Requests);

    var comparison = await client.PostAsync($"{Photos}/{replacement}/duplicate/{original}", null, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, comparison.StatusCode);
    Assert.False(await comparison.Content.ReadFromJsonAsync<bool>(TestContext.Current.CancellationToken));

    var removed = await client.DeleteAsync($"{Photos}/{replacement}", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
    Assert.False(await blobs.ImageExistsAsync(ArticleData.Key, replacement));
    Assert.Equal(original, Assert.Single(await tables.ListImageHashesAsync()).RowKey);
  }

  [Theory]
  [InlineData("upload")]
  [InlineData("delete")]
  public async Task ManageImages_MissingArticle_ReturnsNotFound(string operation)
  {
    using var scope = factory.Tables();
    using var editor = await factory.ClientAsync(Roles.Editor);
    using var content = new ByteArrayContent(ImageData.Png);
    content.Headers.ContentType = new MediaTypeHeaderValue("image/png");

    using var response = operation == "upload"
      ? await editor.PostAsync(Photos, content, TestContext.Current.CancellationToken)
      : await editor.DeleteAsync($"{Photos}/old.png", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
  }

  [Theory]
  [InlineData("visitor", false, "describe")]
  [InlineData("visitor", false, "duplicate/old.png")]
  [InlineData("visitor", false, "delete")]
  [InlineData("alex", true, "describe")]
  [InlineData("alex", true, "duplicate/old.png")]
  [InlineData("alex", true, "delete")]
  public async Task ManageImages_ContributorWithoutWriteAccess_CannotInspectOrDeletePhoto(string user, bool submitted, string operation)
  {
    using var scope = factory.Tables();
    await ArticleData.CreateArticleAsync(submitted: submitted);
    using var client = await factory.ClientAsync(Roles.Contributor, user);
    var blobs = new BlobService();
    using var image = new MemoryStream(ImageData.Png);
    await blobs.UploadImageAsync(ArticleData.Key, "new.png", image);
    var token = TestContext.Current.CancellationToken;

    using var response = operation == "delete"
      ? await client.DeleteAsync($"{Photos}/new.png", token)
      : await client.PostAsync($"{Photos}/new.png/{operation}", null, token);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    Assert.True(await blobs.ImageExistsAsync(ArticleData.Key, "new.png"));
    Assert.Empty(scope.Ai.Requests);
    Assert.Empty(await new TableService().ListImageHashesAsync());
  }

  [Fact]
  public async Task UploadImage_Jpeg_PreservesBytesWithJpgExtension()
  {
    using var scope = factory.Tables();
    await ArticleData.CreateArticleAsync();
    using var client = await factory.ClientAsync(Roles.Contributor);
    byte[] bytes = [0xff, 0xd8, 0xff, 0xd9];
    using var content = new ByteArrayContent(bytes);
    content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");

    using var response = await client.PostAsync(Photos, content, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var filename = await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken);
    Assert.EndsWith(".jpg", filename);
    Assert.Equal(bytes, await new BlobService().DownloadImageAsync(ArticleData.Key, filename));
  }
}
