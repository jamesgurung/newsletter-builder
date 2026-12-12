using Microsoft.Playwright;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;
using static Microsoft.Playwright.Assertions;

namespace NewsletterBuilder.Tests.Integration.Dashboard;

[Trait("Category", "Integration"), Trait("Feature", "Dashboard"), Trait("Infrastructure", "Browser")]
public class DashboardBrowserTests(BrowserFixture browser, AppFactory factory)
{
  [Fact]
  public async Task OpenDashboard_AuthenticatedSession_LoadsAssetsAndRequiresCookiesAndAntiforgery()
  {
    using var scope = factory.Tables();
    await new TableService().CreateUserAsync(new User
    {
      RowKey = "alex", DisplayName = "Alex Example", FirstName = "Alex", IsEditor = true, IsAdmin = true
    });
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Contributor, "/", TimeSpan.FromDays(2));
    await Expect(page.GetByText("Alex Example (Editor, Admin)")).ToBeVisibleAsync();

    var cookies = await context.CookiesAsync();
    var auth = Assert.Single(cookies, cookie => cookie.Name == ".AspNetCore.Cookies");
    Assert.True(auth.Secure && auth.HttpOnly);
    Assert.Equal(SameSiteAttribute.Lax, auth.SameSite);
    Assert.Contains(cookies, cookie => cookie.Name.StartsWith(".AspNetCore.Antiforgery.", StringComparison.Ordinal));
    Assert.True(await page.EvaluateAsync<bool>("() => [...document.styleSheets].some(s => s.href?.includes('/css/site.css') && s.cssRules.length > 0)"));
    const string post = """
      async () => fetch('/api/recipients', {
        method: 'POST', headers: { 'Content-Type': 'application/json' }, body: '{"recipients":[]}'
      }).then(r => r.status)
      """;
    var rejected = await page.RunAndWaitForResponseAsync(() => page.EvaluateAsync(post), "**/api/recipients");
    Assert.Equal(400, rejected.Status);
    Assert.Equal("\"Antiforgery token validation failed.\"", await rejected.TextAsync());

    var logout = await page.RunAndWaitForResponseAsync(
      () => page.GetByRole(AriaRole.Button, new() { Name = "Sign Out" }).ClickAsync(), "**/auth/logout");
    Assert.Equal("POST", logout.Request.Method);
    Assert.Equal(302, logout.Status);
    Assert.Equal("/auth/login", await logout.HeaderValueAsync("location"));
    Assert.DoesNotContain(await context.CookiesAsync(), cookie => cookie.Name == auth.Name);
    // Offline Chromium only routes the first request in a redirect chain through TestServer.
    var signedOut = await context.NewPageAsync();
    await signedOut.GotoAsync(AppFactory.BaseUrl + "/auth/login");
    Assert.Equal(401, await signedOut.EvaluateAsync<int>(post));
  }

  [Theory]
  [InlineData("ArrowRight", "Upcoming Newsletters", "newsletters")]
  [InlineData("ArrowLeft", "Users", "users")]
  [InlineData("Home", "Upcoming Newsletters", "newsletters")]
  public async Task NavigateTabs_KeyboardFromLastTab_ActivatesAndFocusesExpectedPanelTab(string key, string tabName, string hash)
  {
    using var scope = factory.Tables();
    await using var context = await browser.NewContextAsync();
    var page = await BrowserFixture.OpenEditorAsync(context, factory, Roles.Admin, "/#recipients");
    await page.GetByRole(AriaRole.Tab, new() { Name = "Recipients" }).PressAsync(key);

    var tab = page.GetByRole(AriaRole.Tab, new() { Name = tabName });
    await Expect(tab).ToBeFocusedAsync();
    await Expect(tab).ToHaveAttributeAsync("aria-selected", "true");
    await Expect(page.GetByRole(AriaRole.Tabpanel)).ToHaveCountAsync(1);
    await Expect(page.GetByRole(AriaRole.Tabpanel)).ToHaveAttributeAsync("id", hash + "-panel");
    Assert.Equal("#" + hash, new Uri(page.Url).Fragment);
  }
}
