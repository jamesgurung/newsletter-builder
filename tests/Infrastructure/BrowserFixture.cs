using Microsoft.Playwright;
using NewsletterBuilder.Tests.Infrastructure;

[assembly: AssemblyFixture(typeof(BrowserFixture))]

namespace NewsletterBuilder.Tests.Infrastructure;

public sealed class BrowserFixture : IAsyncDisposable
{
  private readonly Lazy<Task<(IPlaywright Driver, IBrowser Browser)>> chromium = new(async () =>
  {
    var driver = await Playwright.CreateAsync();
    try
    {
      return (driver, await driver.Chromium.LaunchAsync());
    }
    catch
    {
      driver.Dispose();
      throw;
    }
  });

  public async Task<IBrowserContext> NewContextAsync()
  {
    var context = await (await chromium.Value).Browser.NewContextAsync(new()
    {
      Locale = "en-GB", TimezoneId = "UTC", Offline = true, ServiceWorkers = ServiceWorkerPolicy.Block
    });
    try
    {
      // Chromium stays offline even for redirects that bypass Playwright's route hooks.
      var scope = NewsletterScope.Current ?? throw new InvalidOperationException("Open a newsletter scope before creating a browser context.");
      await context.RouteAsync("**/*", async route =>
      {
        scope.RecordUnexpectedRequest(route.Request.Url);
        await route.AbortAsync();
      });
      await context.RouteWebSocketAsync("**/*", async socket =>
      {
        scope.RecordUnexpectedRequest(socket.Url);
        await socket.CloseAsync();
      });
      await context.RouteAsync("https://fonts.googleapis.com/css2?*", route =>
        route.FulfillAsync(new() { ContentType = "text/css", Body = "" }));
      await context.RouteAsync("https://news.example.test/logo-navbar.png", route => route.FulfillAsync(new() { Status = 204 }));
      return context;
    }
    catch
    {
      await context.DisposeAsync();
      throw;
    }
  }

  public static async Task<IPage> OpenEditorAsync(IBrowserContext context, AppFactory factory, string role, string path,
    TimeSpan? ticketAge = null)
  {
    var uri = new Uri(new Uri(AppFactory.BaseUrl), path);
    var cookie = factory.CreateCookie(role, ticketAge: ticketAge);
    await context.AddCookiesAsync([new Cookie
    {
      Url = AppFactory.BaseUrl, Name = cookie.Name, Value = cookie.Value, Secure = cookie.Secure, HttpOnly = cookie.HttpOnly
    }]);

    // Both factories would configure the same process-wide clients. Keep one TestServer
    // and let Chromium own its session and submit the token from the rendered page.
    var scope = NewsletterScope.Current;
    var cancellation = TestContext.Current.CancellationToken;
    await context.RouteAsync(AppFactory.BaseUrl + "/**", async route =>
    {
      using var binding = scope.Enter();
      using var client = factory.Server.CreateClient();
      using var request = new HttpRequestMessage(new HttpMethod(route.Request.Method), route.Request.Url);
      if (route.Request.PostDataBuffer is { } body)
      {
        request.Content = new ByteArrayContent(body);
        if (route.Request.Headers.TryGetValue("content-type", out var type))
          request.Content.Headers.TryAddWithoutValidation("Content-Type", type);
      }
      if (await route.Request.HeaderValueAsync("cookie") is { } cookies)
        request.Headers.Add("Cookie", cookies);
      if (route.Request.Headers.TryGetValue("x-xsrf-token", out var token))
        request.Headers.Add("X-XSRF-TOKEN", token);

      using var response = await client.SendAsync(request, cancellation);
      var headers = new Dictionary<string, string>();
      if (response.Headers.TryGetValues("Set-Cookie", out var values))
        headers["Set-Cookie"] = string.Join("\n", values);
      if (response.Headers.Location is { } location)
        headers["Location"] = location.ToString();
      if (response.Headers.TryGetValues("X-Invalid-Recipient-Row", out var rows))
        headers["X-Invalid-Recipient-Row"] = rows.Single();
      await route.FulfillAsync(new()
      {
        Status = (int)response.StatusCode,
        ContentType = response.Content.Headers.ContentType?.ToString(),
        Headers = headers,
        BodyBytes = await response.Content.ReadAsByteArrayAsync(cancellation)
      });
    });
    await context.RouteAsync($"{BlobService.PhotosUri}{ArticleData.Key}/{{photo.jpg,choir.jpg,choir.png,blurred.jpg}}?*",
      route => route.FulfillAsync(new() { Status = 204 }));
    var page = await context.NewPageAsync();
    var response = await page.GotoAsync(uri.AbsoluteUri);
    Assert.Equal(200, response.Status);
    Assert.Equal(uri.AbsolutePath, new Uri(page.Url).AbsolutePath);
    return page;
  }

  public async ValueTask DisposeAsync()
  {
    if (!chromium.IsValueCreated || !chromium.Value.IsCompletedSuccessfully) return;
    var (driver, browser) = await chromium.Value;
    try { await browser.CloseAsync(); }
    finally { driver.Dispose(); }
  }
}
