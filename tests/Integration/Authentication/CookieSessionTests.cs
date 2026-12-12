using System.Net;
using System.Security.Claims;
using Azure;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Net.Http.Headers;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Authentication;

[Trait("Category", "Integration")]
[Trait("Feature", "Authentication")]
public class CookieSessionTests(AppFactory factory)
{
  private const string Images = "/api/newsletters/" + ArticleData.Date + "/images";

  [Theory]
  [InlineData(null, "alex@example.test", 0)]
  [InlineData("0", "alex@example.test", 0)]
  [InlineData("0", "alex@example.test", 15)]
  [InlineData(AuthConfig.AuthVersion, null, 0)]
  [InlineData(AuthConfig.AuthVersion, "@example.test", 0)]
  [InlineData(AuthConfig.AuthVersion, "alex@other.test", 0)]
  public async Task Authenticate_InvalidVersionOrIdentity_ClearsCookieBeforeTableLookup(string version, string email, int ageMinutes)
  {
    // The table router throws on any lookup without a storage scope.
    using var client = await factory.ClientAsync();
    var identity = new ClaimsIdentity("Cookies");
    identity.AddClaim(new Claim(ClaimTypes.Name, "Alex"));
    if (email is not null) identity.AddClaim(new Claim(ClaimTypes.Email, email));
    if (version is not null) identity.AddClaim(new Claim(ClaimTypes.Version, version));
    var issued = factory.Cookies.TimeProvider.GetUtcNow().AddMinutes(-ageMinutes);
    var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued.AddDays(60) };
    var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, "Cookies");
    client.DefaultRequestHeaders.Add("Cookie", factory.Cookies.Cookie.Name + "=" + factory.Cookies.TicketDataFormat.Protect(ticket));

    using var response = await client.GetAsync(Images, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    Assert.Empty(AuthCookie(response));
  }

  [Fact]
  public async Task Authenticate_JustBeforeFifteenMinutes_SkipsLookupAndRenewal()
  {
    using var client = await factory.ClientAsync(Roles.Contributor, antiforgery: false, ticketAge: TimeSpan.FromSeconds(899));
    using var response = await client.GetAsync(Images, TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    Assert.False(response.Headers.Contains("Set-Cookie"));
  }

  [Fact]
  public async Task Authenticate_RemovedUserAtFifteenMinutes_ClearsSessionAndRequiresLogin()
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Admin, antiforgery: false, ticketAge: TimeSpan.FromMinutes(15));

    using var response = await client.GetAsync(Images, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    Assert.Empty(AuthCookie(response));
    using var next = await client.GetAsync("/", TestContext.Current.CancellationToken);
    Assert.Equal(HttpStatusCode.Redirect, next.StatusCode);
    Assert.Equal("/auth/login", next.Headers.Location.AbsolutePath);
  }

  [Theory]
  [InlineData(Roles.Contributor, true, HttpStatusCode.OK)]
  [InlineData(Roles.Editor, false, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Editor, true, HttpStatusCode.OK)]
  public async Task Authenticate_AtFifteenMinutes_AppliesCurrentRoleAndRenewsOnce(string role, bool editor, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "alex", FirstName = "Alex", DisplayName = "Alex Example", IsEditor = editor });
    await ArticleData.CreateIssueAsync();
    using var client = await factory.ClientAsync(role, antiforgery: false, ticketAge: TimeSpan.FromMinutes(15));

    using var response = await client.GetAsync(Images, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var renewed = factory.Cookies.TicketDataFormat.Unprotect(AuthCookie(response));
    Assert.Equal(factory.Cookies.TimeProvider.GetUtcNow(), renewed.Properties.IssuedUtc);
    Assert.Equal(TimeSpan.FromDays(60), renewed.Properties.ExpiresUtc - renewed.Properties.IssuedUtc);
    Assert.Equal(AuthConfig.AuthVersion, renewed.Principal.FindFirstValue(ClaimTypes.Version));
    Assert.Equal("Alex Example", renewed.Principal.Identity.Name);
    Assert.Equal(editor, renewed.Principal.IsInRole(Roles.Editor));
    Assert.Equal(!editor, renewed.Principal.IsInRole(Roles.Contributor));

    await tables.DeleteUserAsync("alex");
    using var next = await client.GetAsync(Images, TestContext.Current.CancellationToken);
    Assert.Equal(expected, next.StatusCode);
    Assert.False(next.Headers.Contains("Set-Cookie"));
  }

  [Fact]
  public async Task Authenticate_MissingIssueTime_RevalidatesAndRestoresLifetime()
  {
    using var scope = factory.Tables();
    await new TableService().CreateUserAsync(new User { RowKey = "alex", FirstName = "Alex", DisplayName = "Alex Example" });
    using var client = await factory.ClientAsync();
    var cookie = factory.CreateCookie(Roles.Admin);
    var ticket = factory.Cookies.TicketDataFormat.Unprotect(cookie.Value);
    ticket.Properties.IssuedUtc = null;
    client.DefaultRequestHeaders.Add("Cookie", cookie.Name + "=" + factory.Cookies.TicketDataFormat.Protect(ticket));

    using var response = await client.GetAsync(Images, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    var renewed = factory.Cookies.TicketDataFormat.Unprotect(AuthCookie(response));
    Assert.Equal(factory.Cookies.TimeProvider.GetUtcNow(), renewed.Properties.IssuedUtc);
    Assert.Equal(TimeSpan.FromDays(60), renewed.Properties.ExpiresUtc - renewed.Properties.IssuedUtc);
    Assert.False(renewed.Principal.IsInRole(Roles.Admin));
  }

  [Fact]
  public async Task Authenticate_TableUnavailable_FailsRequestAndRetriesOnNextRequest()
  {
    using var scope = factory.Tables();
    await new TableService().CreateUserAsync(new User { RowKey = "alex", FirstName = "Alex", DisplayName = "Alex Example" });
    scope.Table.FailNextLookup("users", new RequestFailedException(503, "Unavailable"));
    using var client = await factory.ClientAsync(Roles.Admin, antiforgery: false, ticketAge: TimeSpan.FromDays(31));

    var failure = await Assert.ThrowsAsync<RequestFailedException>(() => client.GetAsync(Images, TestContext.Current.CancellationToken));
    Assert.Equal(503, failure.Status);
    using var next = await client.GetAsync(Images, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Forbidden, next.StatusCode);
    Assert.False(factory.Cookies.TicketDataFormat.Unprotect(AuthCookie(next)).Principal.IsInRole(Roles.Admin));
  }

  private string AuthCookie(HttpResponseMessage response) =>
    Assert.Single(SetCookieHeaderValue.ParseList([.. response.Headers.GetValues("Set-Cookie")]),
      cookie => cookie.Name == factory.Cookies.Cookie.Name).Value.ToString();
}
