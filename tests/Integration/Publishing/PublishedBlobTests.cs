using System.Text.Json;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Publishing;

[Trait("Category", "Integration")]
[Trait("Feature", "Publishing")]
[Trait("Infrastructure", "InProcess")]
public class PublishedBlobTests
{
  private const string Date = "2032-05-01";

  [Theory]
  [InlineData(false, "music.jpg")]
  [InlineData(true, "music2.jpg")]
  public async Task PublishImages_SelectedImages_UsesDisplayOrderAndPublicCacheHeaders(bool multiple, string jpgName)
  {
    var scope = new BlobScope();
    const string article = Date + "_music";
    const string folder = BlobScope.Prefix + "/" + article + "/";
    scope.Store.Seed("photos", folder + "front.jpg", "front");
    scope.Store.Seed("photos", folder + "back.png", "back");
    scope.Store.Seed("photos", folder + "draft.jpg", "unused");
    var service = scope.Service;

    await service.PublishImagesAsync(article, multiple ? ["back.png", "front.jpg"] : ["front.jpg"]);

    Assert.Equal("front", await service.ReadTextAsync(Date, jpgName));
    var jpg = scope.Store.Read("$web", Date + "/" + jpgName);
    Assert.Equal("image/jpeg", jpg.ContentType);
    Assert.Equal("public, max-age=31536000", jpg.CacheControl);
    if (multiple)
    {
      var png = scope.Store.Read("$web", Date + "/music1.png");
      Assert.Equal("back", png.Content.ToString());
      Assert.Equal("image/png", png.ContentType);
    }
    var publicFiles = scope.Store.Names("$web").Where(name => name.StartsWith(Date + "/", StringComparison.Ordinal));
    Assert.Equal(multiple ? [Date + "/music1.png", Date + "/music2.jpg"] : new[] { Date + "/music.jpg" }, publicFiles);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("unsupported.gif")]
  public async Task PublishImages_NoSupportedSelection_LeavesPublicArchiveUntouched(string name)
  {
    var scope = new BlobScope();
    const string article = Date + "_music";
    scope.Store.Seed("photos", BlobScope.Prefix + "/" + article + "/unsupported.gif", "draft");

    await scope.Service.PublishImagesAsync(article, name == null ? [] : [name]);

    Assert.Equal(["list.json"], scope.Store.Names("$web"));
  }

  [Fact]
  public async Task PublishNewsletter_FormattedIssue_WritesThreeUtf8Representations()
  {
    var scope = new BlobScope();
    var service = scope.Service;

    await service.PublishNewsletterAsync(Date, "<main>Résumé</main>", "<p>Résumé</p>", "Résumé");

    foreach (var (file, text, type) in new[] {
      ("index.html", "<main>Résumé</main>", "text/html"),
      ("email.html", "<p>Résumé</p>", "text/html"),
      ("email.txt", "Résumé", "text/plain")
    })
    {
      Assert.Equal(text, await service.ReadTextAsync(Date, file));
      Assert.Equal(type + "; charset=UTF-8", scope.Store.Read("$web", Date + "/" + file).ContentType);
    }
  }

  [Theory]
  [InlineData("2032-05-01", "Later", "2032-05-01,2032-04-01")]
  [InlineData("2032-03-01", "Earlier", "2032-04-01,2032-03-01")]
  [InlineData("2032-04-01", "Revised", "2032-04-01")]
  public async Task AppendToNewsletterList_IssuePublished_ReplacesSameDateAndSortsNewestFirst(string date, string description, string expectedDates)
  {
    var scope = new BlobScope();
    scope.Store.Seed("$web", "list.json", """[{"date":"2032-04-01","description":"Existing"}]""");

    await scope.Service.AppendToNewsletterListAsync(new NewsletterListItem { Date = date, Description = description });

    var list = JsonSerializer.Deserialize<List<NewsletterListItem>>(scope.Store.ReadText("$web", "list.json"));
    Assert.Equal(expectedDates.Split(','), list.Select(i => i.Date));
    Assert.Equal(description, Assert.Single(list, i => i.Date == date).Description);
    Assert.Equal("application/json", scope.Store.Read("$web", "list.json").ContentType);
  }
}
