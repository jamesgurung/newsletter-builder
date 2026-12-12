using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Mvc.Testing.Handlers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

[assembly: AssemblyFixture(typeof(AppFactory))]

namespace NewsletterBuilder.Tests.Infrastructure;

public sealed partial class AppFactory : WebApplicationFactory<Newsletter>
{
  public const string Domain = "example.test";
  public const string BaseUrl = "https://editor.example.test";
  public const string SyncKey = "synthetic-sync-key";
  private readonly Lock startupLock = new();
  private StaticSettings settings;
  private IDisposable aiTransport;
  private readonly ConcurrentQueue<string> identityRequests = new();

  protected override IHost CreateHost(IHostBuilder builder)
  {
    // Set bootstrap arguments before CreateBuilder runs, including where it looks for JSON files.
    var root = new DirectoryInfo(AppContext.BaseDirectory);
    while (root != null && !File.Exists(Path.Combine(root.FullName, "NewsletterBuilder.slnx")))
      root = root.Parent;
    if (root == null) throw new DirectoryNotFoundException("Run the test output from the NewsletterBuilder checkout.");
    builder.UseEnvironment("Testing");
    builder.UseContentRoot(Path.Combine(root.FullName, "tests", "Infrastructure"));
    builder.ConfigureHostConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string>
    {
      [WebHostDefaults.WebRootKey] = Path.Combine(root.FullName, "src", "wwwroot")
    }));
    settings = new StaticSettings(typeof(TableService), typeof(BlobService), typeof(AIService), typeof(Mailer), typeof(AutomationApi));
    try
    {
      return base.CreateHost(builder);
    }
    catch
    {
      RestoreSettings();
      throw;
    }
  }

  public override async ValueTask DisposeAsync()
  {
    try { await base.DisposeAsync(); }
    finally { RestoreSettings(); }
    Assert.Empty(identityRequests);
  }

  private void RestoreSettings()
  {
    try { aiTransport?.Dispose(); }
    finally
    {
      aiTransport = null;
      settings?.Dispose();
      settings = null;
    }
  }

  protected override void ConfigureWebApplicationBuilder(IHostApplicationBuilder builder)
  {
    // This hook runs before Program reads settings or configures any external SDK.
    builder.Configuration.Sources.Clear();
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
    {
      ["TEST_CONTENTROOT_NEWSLETTERBUILDER"] = builder.Environment.ContentRootPath,
      ["OrganisationName"] = "Example School",
      ["EmailDomain"] = Domain,
      ["NewsletterEditorUrl"] = BaseUrl,
      ["NewsletterUrl"] = "https://news.example.test",
      ["FromEmail"] = "newsletter@example.test",
      ["QualityAssuranceEmail"] = "qa@example.test",
      ["SocialMediaEmail"] = "social@example.test",
      ["ReminderReplyTo"] = "editor@example.test",
      ["TwitterHandle"] = "@example",
      ["Address"] = "Example Road",
      ["Footer"] = "Example footer",
      ["BannedWords"] = "[]",
      ["PhotoConsentUrl"] = "https://consent.example.test",
      ["DefaultDeadlineDaysBeforePublish"] = "3",
      ["DataProtectionBlobUri"] = "https://storage.example.test/keys/test.xml?sv=2024-11-04&sr=b&sp=rw&sig=synthetic",
      ["StorageAccountName"] = "teststorage",
      ["StorageAccountKey"] = Convert.ToBase64String(new byte[32]),
      ["SyncApiKey"] = SyncKey,
      ["PostmarkServerToken"] = "synthetic-token",
      ["MicrosoftTenantId"] = "test-tenant",
      ["MicrosoftClientId"] = "test-client",
      ["MicrosoftClientSecret"] = "synthetic-secret",
      ["AIFoundryEndpoint"] = "https://ai.example.test",
      ["AIFoundryApiKey"] = "synthetic-key",
      ["AIFoundryDeployment"] = "test-model"
    });
  }

  protected override void ConfigureWebHost(IWebHostBuilder builder)
  {
    builder.ConfigureTestServices(services =>
    {
      services.AddLogging(TestOutputLoggerProvider.Configure);
      services.PostConfigure<KeyManagementOptions>(options => options.XmlRepository = new KeyRepository());
      services.Configure<TestServerOptions>(options => options.PreserveExecutionContext = true);
      services.PostConfigure<CookieAuthenticationOptions>("Cookies", options => options.TimeProvider = new FakeTimeProvider());
      services.Configure<OpenIdConnectOptions>("Microsoft", options =>
      {
        options.Configuration = new OpenIdConnectConfiguration
        {
          Issuer = "https://login.example.test",
          AuthorizationEndpoint = "https://login.example.test/authorize"
        };
        options.BackchannelHttpHandler = new OfflineHandler(identityRequests);
      });
      TableService.Defaults = new TableService.Settings(new TableStore.Router(), Domain);
      BlobService.Defaults = BlobService.Defaults with { Client = new BlobStore.Router() };
      MailSandbox.Install();
      aiTransport = AiSandbox.Install();
    });
  }

  public NewsletterScope Tables()
  {
    lock (startupLock) StartServer();
    return new NewsletterScope();
  }

  public async Task<HttpClient> ClientAsync(string role = null, string username = "alex", bool antiforgery = true, TimeSpan? ticketAge = null)
  {
    var cookies = new CookieContainerHandler();
    HttpClient client;
    lock (startupLock) client = CreateDefaultClient(new Uri(BaseUrl), cookies);
    if (role == null) return client;

    try
    {
      cookies.Container.Add(client.BaseAddress, CreateCookie(role, username, ticketAge));
      if (antiforgery)
      {
        var page = await client.GetStringAsync("/auth/login", TestContext.Current.CancellationToken);
        var token = AntiforgeryTokenRegex.Match(page);
        Assert.True(token.Success, "The authenticated layout must expose its antiforgery token.");
        client.DefaultRequestHeaders.Add("X-XSRF-TOKEN", token.Groups[1].Value);
      }
      return client;
    }
    catch
    {
      client.Dispose();
      throw;
    }
  }

  internal CookieAuthenticationOptions Cookies => Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>().Get("Cookies");

  internal Cookie CreateCookie(string role, string username = "alex", TimeSpan? ticketAge = null)
  {
    var options = Cookies;
    var identity = new ClaimsIdentity("Cookies");
    identity.AddClaim(new Claim(ClaimTypes.Version, AuthConfig.AuthVersion));
    identity.AddClaim(new Claim(ClaimTypes.Name, username));
    identity.AddClaim(new Claim(ClaimTypes.GivenName, username));
    identity.AddClaim(new Claim(ClaimTypes.Email, $"{username}@{Domain}"));
    identity.AddClaim(new Claim(ClaimTypes.Role, role));
    if (role == Roles.Admin) identity.AddClaim(new Claim(ClaimTypes.Role, Roles.Editor));
    var issued = options.TimeProvider.GetUtcNow() - (ticketAge ?? TimeSpan.Zero);
    var properties = new AuthenticationProperties { IssuedUtc = issued, ExpiresUtc = issued + options.ExpireTimeSpan };
    var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), properties, "Cookies");
    return new Cookie(options.Cookie.Name, options.TicketDataFormat.Protect(ticket), "/") { Secure = true, HttpOnly = true };
  }

  private sealed class OfflineHandler(ConcurrentQueue<string> requests) : HttpMessageHandler
  {
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      requests.Enqueue(request.RequestUri.Host);
      throw new InvalidOperationException($"Unexpected identity provider request to {request.RequestUri.Host}.");
    }
  }

  private sealed class KeyRepository : IXmlRepository
  {
    private readonly ConcurrentBag<XElement> elements = [];
    public IReadOnlyCollection<XElement> GetAllElements() => [.. elements];
    public void StoreElement(XElement element, string friendlyName) => elements.Add(element);
  }

  [GeneratedRegex("const antiforgeryToken = '([^']+)';")]
  private static partial Regex AntiforgeryTokenRegex { get; }
}
