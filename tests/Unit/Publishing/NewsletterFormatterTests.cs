using AngleSharp.Html.Parser;

namespace NewsletterBuilder.Tests.Unit.Publishing;

[Trait("Category", "Unit")]
[Trait("Feature", "Publishing")]
public class NewsletterFormatterTests
{
  private const string Template = """
    <!DOCTYPE html><html><head>
      <style>p { color: navy; }</style><style id="webstyles">nav { color: red; }</style>
      <meta property="og:image" content="cover.png">
    </head><body>
      <div id="preheader"></div><div id="webheader">Home</div>
      <h1>News &amp; Views</h1><p id="intro"> A "great" week </p>
      <h2>Highlights</h2>BODY
      <!-- web copy drops comments --><hr id="separator"><hr id="footer-rule">
      <div id="footer"><p>Unsubscribe here</p></div><script id="webscript"></script>
    </body></html>
    """;

  [Fact]
  public async Task Format_NewsletterTemplate_ProducesWebMetadataAndEmailPreheader()
  {
    var formats = await NewsletterFormatter.FormatAsync(Template, "@school");
    var parser = new HtmlParser();
    using var web = parser.ParseDocument(formats.WebHtml);
    using var email = parser.ParseDocument(formats.EmailHtml);

    Assert.Equal("News & Views", web.Title);
    Assert.Equal("News & Views", web.QuerySelector("[property='og:title']").GetAttribute("content"));
    Assert.Equal("A \"great\" week", web.QuerySelector("[name=description]").GetAttribute("content"));
    Assert.Equal("@school", web.QuerySelector("[name='twitter:site']").GetAttribute("content"));
    Assert.Equal("cover.png", web.QuerySelector("[property='og:image']").GetAttribute("content"));
    Assert.NotNull(web.QuerySelector("#webheader"));
    Assert.NotNull(web.QuerySelector("#webstyles"));
    Assert.NotNull(web.QuerySelector("#webscript"));
    Assert.NotNull(web.QuerySelector("#separator"));
    Assert.Null(web.QuerySelector("#footer, #footer-rule"));
    Assert.DoesNotContain("web copy drops comments", formats.WebHtml);

    Assert.Equal("A \"great\" week", email.QuerySelector("#preheader").TextContent);
    Assert.Contains("navy", email.QuerySelector("#intro").GetAttribute("style"));
    Assert.Null(email.QuerySelector("#webheader, #webstyles, #webscript, [property='og:image']"));
    Assert.Equal("Unsubscribe here", email.QuerySelector("#footer").TextContent);
  }

  [Theory]
  [InlineData("<p><b>Read <strong>this</strong></b></p>", "*Read *this**")]
  [InlineData("<p><a href='mailto:desk@example.test'>desk@example.test</a></p>", "desk@example.test")]
  [InlineData("<p><a href='https://school.test'>School</a></p>", "School (https://school.test)")]
  [InlineData("<p>Read <span><em>more</em><img src='photo.png'></span> here</p>", "Read more here")]
  [InlineData("<ul><li>One</li><li>Two</li></ul>", "* One\n* Two")]
  [InlineData("<p>First<br>Second</p>", "First\nSecond")]
  public async Task Format_MarkedUpBody_EmitsPlainText(string body, string expected)
  {
    var formats = await NewsletterFormatter.FormatAsync(Template.Replace("BODY", body), "@school");
    var plainText = formats.EmailPlainText.ReplaceLineEndings("\n");

    Assert.Contains($"\n{expected}\n", plainText);
    Assert.Contains("************\nNews & Views\n************", plainText);
    Assert.Contains("----------\nHighlights\n----------", plainText);
  }

  [Theory]
  [InlineData(79, 79)]
  [InlineData(80, 80)]
  [InlineData(81, 80)]
  public async Task Format_LongHeading_LimitsPlainTextRuleWidth(int length, int expectedWidth)
  {
    var heading = new string('a', length);
    var formats = await NewsletterFormatter.FormatAsync(Template.Replace("Highlights", heading), "@school");
    var rule = new string('-', expectedWidth);

    Assert.Contains($"\n{rule}\n{heading}\n{rule}\n", formats.EmailPlainText.ReplaceLineEndings("\n"));
  }
}
