using System.Net;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Hosting;

[Trait("Category", "Integration")]
[Trait("Feature", "Hosting")]
public class HostingTests(AppFactory factory)
{
  [Fact]
  public async Task GetPage_NonCanonicalHost_PermanentlyRedirectsWithPathAndQuery()
  {
    using var client = await factory.ClientAsync();
    using var response = await client.GetAsync("https://alias.example.test/auth/login?path=%2Fpublish", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
    Assert.Equal(AppFactory.BaseUrl + "/auth/login?path=%2Fpublish", response.Headers.Location.AbsoluteUri);
  }

  [Fact]
  public async Task GetRoot_AlwaysOnProbe_CompletesWarmupWithoutLogin()
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync();
    client.DefaultRequestHeaders.Add("User-Agent", "AlwaysOn");
    using var response = await client.GetAsync("/", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task GetNavigationScript_SignedInUser_ReceivesEmptyJavascriptResource()
  {
    using var client = await factory.ClientAsync(Roles.Contributor, antiforgery: false);
    using var response = await client.GetAsync("/nav.js", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal("text/javascript", response.Content.Headers.ContentType.MediaType);
    Assert.Empty(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }

  [Theory]
  [InlineData("/lib/cropperjs/LICENSE", "text/plain")]
  [InlineData("/lib/cropperjs/notices/rollup/LICENSE.md", "text/markdown")]
  public async Task GetLicense_LibraryNotice_ServesReadableText(string path, string mediaType)
  {
    using var client = await factory.ClientAsync();

    using var response = await client.GetAsync(path, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(mediaType, response.Content.Headers.ContentType.MediaType);
    Assert.Contains("Copyright", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
  }
}
