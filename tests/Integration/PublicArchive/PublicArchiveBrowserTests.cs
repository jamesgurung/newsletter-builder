using Microsoft.Playwright;
using NewsletterBuilder.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace NewsletterBuilder.Tests.Integration.PublicArchive;

[Trait("Category", "Integration"), Trait("Feature", "PublicArchive"), Trait("Infrastructure", "Browser")]
public class PublicArchiveBrowserTests(BrowserFixture browser)
{
  [Theory]
  [InlineData("14:59:59", false)]
  [InlineData("15:00:00", true)]
  public async Task BrowseArchive_PublicationCutoff_ListsReleasedIssuesByTermAndLinksAdjacentIssues(string time, bool released)
  {
    using var scope = new NewsletterScope();
    await using var context = await browser.NewContextAsync();
    var page = await context.NewPageAsync();
    await page.Clock.SetFixedTimeAsync($"2030-04-01T{time}Z");
    var assets = Path.Combine(AppContext.BaseDirectory, "static-site");
    var index = await File.ReadAllTextAsync(Path.Combine(assets, "index.html"), TestContext.Current.CancellationToken);
    var nav = await File.ReadAllTextAsync(Path.Combine(assets, "nav.js"), TestContext.Current.CancellationToken);
    await page.RouteAsync("https://your_newsletter_domain/logo.jpg", route => route.FulfillAsync(new() { Status = 204 }));
    await page.RouteAsync("https://archive.example.test/**", route => new Uri(route.Request.Url).AbsolutePath switch
    {
      "/" => route.FulfillAsync(new() { ContentType = "text/html", Body = index }),
      "/list.json" => route.FulfillAsync(new() { Json = new[]
      {
        new { date = "2030-04-08", description = "Next week" },
        new { date = "2030-04-01", description = "Summer opening" },
        new { date = "2030-03-25", description = "Spring concert" },
        new { date = "2030-03-18", description = "Sports day" }
      } }),
      "/2030-03-25" => route.FulfillAsync(new() { ContentType = "text/html", Body = """<body><div id="webheader"></div><img class="logo" alt="Home"><script src="/nav.js"></script></body>""" }),
      "/nav.js" => route.FulfillAsync(new() { ContentType = "text/javascript", Body = nav }),
      "/webstyles.css" => route.FulfillAsync(new() { ContentType = "text/css", Body = "" }),
      "/icon-192x192.png" or "/manifest.json" => route.FulfillAsync(new() { Status = 204 }),
      _ => route.FallbackAsync()
    });

    await page.GotoAsync("https://archive.example.test/");
    var archive = page.Locator("#newsletters");
    await Expect(archive.GetByRole(AriaRole.Link)).ToHaveCountAsync(released ? 3 : 2);
    string[] terms = released ? ["Summer 2030", "Spring 2030"] : ["Spring 2030"];
    await Expect(archive.GetByRole(AriaRole.Heading)).ToHaveTextAsync(terms);
    await Expect(archive.GetByText("Summer opening", new() { Exact = false })).ToHaveCountAsync(released ? 1 : 0);
    await Expect(archive.GetByText("Next week", new() { Exact = false })).ToHaveCountAsync(0);

    await archive.GetByRole(AriaRole.Link, new() { Name = "25 March 2030 - Spring concert" }).ClickAsync();
    foreach (var header in new[] { "#webheader", "#webheader2" })
    {
      var links = page.Locator(header);
      await Expect(links.GetByRole(AriaRole.Link, new() { Name = "<< 18 March 2030" })).ToHaveAttributeAsync("href", "/2030-03-18");
      await Expect(links.GetByRole(AriaRole.Link, new() { Name = "1 April 2030 >>" })).ToHaveCountAsync(released ? 1 : 0);
    }
    await page.GetByRole(AriaRole.Link, new() { Name = "Home" }).ClickAsync();
    await Expect(archive.GetByText("Spring concert", new() { Exact = false })).ToBeVisibleAsync();
  }
}
