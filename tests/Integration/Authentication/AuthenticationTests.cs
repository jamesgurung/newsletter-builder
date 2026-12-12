using System.Net;
using AngleSharp.Html.Parser;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Authentication;

[Trait("Category", "Integration")]
[Trait("Feature", "Authentication")]
public class AuthenticationTests(AppFactory factory)
{
  [Theory]
  [InlineData("/auth/login", "Sign in to newsletter builder")]
  [InlineData("/auth/denied", "Access denied")]
  public async Task GetPage_AnonymousVisitor_CanReadAuthenticationPage(string path, string heading)
  {
    using var client = await factory.ClientAsync();
    Assert.Contains(heading, await client.GetStringAsync(path, TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task OpenDashboard_AnonymousVisitor_RedirectsToLoginWithReturnPath()
  {
    using var client = await factory.ClientAsync();
    using var response = await client.GetAsync("/?tab=events", TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    Assert.Equal("/auth/login", response.Headers.Location.AbsolutePath);
    Assert.Equal("/?tab=events", QueryHelpers.ParseQuery(response.Headers.Location.Query)["path"].ToString());
  }

  [Theory]
  [InlineData("", "/")]
  [InlineData("?path=%2F%3Ftab%3Devents", "/?tab=events")]
  [InlineData("?path=~%2Fpublish", "/publish")]
  [InlineData("?path=https%3A%2F%2Fother.example", "/")]
  [InlineData("?path=%2F%2Fother.example", "/")]
  [InlineData("?path=%2F%5Cother.example", "/")]
  [InlineData("?path=%252F%252Fother.example", "/")]
  public async Task Challenge_LoginRequested_RedirectsToMicrosoftWithCodeFlow(string queryString, string returnPath)
  {
    using var client = await factory.ClientAsync();
    using var response = await client.GetAsync("/auth/login/challenge" + queryString, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    var redirect = response.Headers.Location;
    Assert.Equal("https://login.example.test/authorize", redirect.GetLeftPart(UriPartial.Path));
    var query = QueryHelpers.ParseQuery(redirect.Query);
    Assert.Equal("test-client", query["client_id"].ToString());
    Assert.Equal("code", query["response_type"].ToString());
    Assert.Equal("openid profile", query["scope"].ToString());
    Assert.False(string.IsNullOrEmpty(query["state"]));
    var options = factory.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("Microsoft");
    Assert.Equal(returnPath, options.StateDataFormat.Unprotect(query["state"]).RedirectUri);
  }

  [Fact]
  public async Task Login_EncodedPathAndQuery_PreservesDestinationThroughChallenge()
  {
    const string destination = "/news%2Fitem?name=One%20%26%20Two&tag=A+B&tag=A%2BB";
    using var client = await factory.ClientAsync();
    var login = QueryHelpers.AddQueryString("/auth/login", "path", destination);
    using var page = new HtmlParser().ParseDocument(await client.GetStringAsync(login, TestContext.Current.CancellationToken));
    var href = page.QuerySelector(".sign-in-panel a").GetAttribute("href");

    using var response = await client.GetAsync(href, TestContext.Current.CancellationToken);

    var state = QueryHelpers.ParseQuery(response.Headers.Location.Query)["state"];
    var options = factory.Services.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get("Microsoft");
    Assert.Equal(destination, options.StateDataFormat.Unprotect(state).RedirectUri);
  }

  [Fact]
  public async Task Logout_SignedInContributor_ClearsSessionAndRedirectsToLogin()
  {
    using var client = await factory.ClientAsync(Roles.Contributor);
    using var response = await client.PostAsync("/auth/logout", null, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
    Assert.Equal("/auth/login", response.Headers.Location.OriginalString);
    using var next = await client.GetAsync("/", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
    Assert.Equal("/auth/login", next.Headers.Location.AbsolutePath);
  }

  [Theory]
  [InlineData("GET", null, HttpStatusCode.MethodNotAllowed)]
  [InlineData("POST", null, HttpStatusCode.BadRequest)]
  [InlineData("POST", "invalid", HttpStatusCode.BadRequest)]
  public async Task Logout_InvalidSubmission_KeepsSession(string method, string token, HttpStatusCode expected)
  {
    using var client = await factory.ClientAsync(Roles.Contributor, antiforgery: false);
    using var request = new HttpRequestMessage(new HttpMethod(method), "/auth/logout");
    if (token is not null) request.Headers.Add("X-XSRF-TOKEN", token);

    using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var page = await client.GetStringAsync("/auth/login", TestContext.Current.CancellationToken);
    Assert.Contains("alex (Contributor)", page);
  }

  [Theory]
  [InlineData("GET", "/api/newsletters/issue/images")]
  [InlineData("DELETE", "/api/users/other")]
  [InlineData("POST", "/api/articles/key/image")]
  public async Task CallApi_AnonymousVisitor_ReturnsUnauthorized(string method, string path)
  {
    using var client = await factory.ClientAsync();
    using var request = new HttpRequestMessage(new HttpMethod(method), path);
    using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  [Theory]
  [InlineData(Roles.Contributor, "/api/newsletters")]
  [InlineData(Roles.Editor, "/api/users")]
  public async Task PostRestrictedEndpoint_InsufficientRole_ReturnsForbidden(string role, string path)
  {
    using var client = await factory.ClientAsync(role, antiforgery: false);
    using var response = await client.PostAsJsonAsync(path, new { }, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("invalid")]
  public async Task PostEvent_MissingOrInvalidAntiforgeryToken_RejectsWrite(string token)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor, antiforgery: false);
    if (token != null) client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token);
    using var response = await client.PostAsJsonAsync("/api/events", new { RowKey = "2090-01-10_2090-01-11_Test" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal("Antiforgery token validation failed.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Null(await new TableService().GetEventAsync("2090-01-10_2090-01-11_Test"));
  }
}
