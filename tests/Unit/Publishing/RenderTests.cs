using NewsletterBuilder.Entities;
using NewsletterBuilder.Pages;

namespace NewsletterBuilder.Tests.Unit.Publishing;

[Trait("Category", "Unit")]
[Trait("Feature", "Publishing")]
public class RenderTests
{
  private static readonly string[] ArticleNames = ["first", "second", "intro", "third"];

  [Theory]
  [InlineData("third,second", "intro,third,second,first")]
  [InlineData("second,intro", "intro,second,first,third")]
  [InlineData(null, "intro,first,second,third")]
  public void OrderArticles_CustomOrder_PutsIntroFirstAndUnlistedArticlesLast(string order, string expected)
  {
    var articles = ArticleNames
      .Select(name => new Article { RowKey = $"2039-03-14_{name}" });

    var result = RenderPageModel.OrderArticles(articles, order);

    Assert.Equal(expected.Split(','), result.Select(a => a.ShortName));
  }

  [Theory]
  [InlineData("photo.final.png", "science.png")]
  [InlineData(null, "science.jpg")]
  public void AddImageRenderNames_OneIncludedImage_UsesArticleNameAndExtension(string image, string expected)
  {
    var section = new ArticleSection { IncludeImage = true, Image = image };

    RenderPageModel.AddImageRenderNames("science", [section]);

    Assert.Equal(expected, section.ImageRenderName);
  }

  [Fact]
  public void AddImageRenderNames_SeveralSections_NumbersOnlyIncludedImagesInOrder()
  {
    ArticleSection[] sections = [
      new() { IncludeImage = true, Image = "start.jpg" }, new() { Text = "Interlude" },
      new() { IncludeImage = true, Image = "finish.png" }
    ];

    RenderPageModel.AddImageRenderNames("debate", sections);

    Assert.Equal(["debate1.jpg", null, "debate2.png"], sections.Select(s => s.ImageRenderName));
  }
}
