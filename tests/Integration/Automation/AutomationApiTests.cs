using System.Net;
using System.Text;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Automation;

[Trait("Category", "Integration")]
[Trait("Feature", "Automation")]
public class AutomationApiTests(AppFactory factory)
{
  [Theory]
  [InlineData("users", "text/csv")]
  [InlineData("recipients", "text/plain")]
  public async Task Sync_WrongApiKey_ReturnsUnauthorized(string route, string mediaType)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", "incorrect");

    var response = await client.PutAsync($"/api/automate/{route}", new StringContent("data", Encoding.UTF8, mediaType), TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
  }

  [Theory]
  [InlineData("users", "application/json", "{}", "Content type must be text/csv.")]
  [InlineData("recipients", "text/csv", "one,two", "Content type must be text/plain.")]
  [InlineData("users", null, "ed,Ed,Ed Lewis", "Content type must be text/csv.")]
  [InlineData("recipients", null, "new@example.test", "Content type must be text/plain.")]
  [InlineData("users", "text/csv-extra", "ed,Ed,Ed Lewis", "Content type must be text/csv.")]
  [InlineData("recipients", "text/plain-extra", "new@example.test", "Content type must be text/plain.")]
  [InlineData("users", "text/csv", " \n\t", "Data cannot be empty.")]
  [InlineData("users", "text/csv", "Username,FirstName,DisplayName\r\n", "No valid staff users.")]
  [InlineData("recipients", "text/plain", "\r\n ", "Data cannot be empty.")]
  [InlineData("recipients", "text/plain", "invalid\r\nmissing@", "Invalid email address at row 1. No recipients were changed.")]
  [InlineData("recipients", "text/plain", "new@example.test\r\nmissing@", "Invalid email address at row 2. No recipients were changed.")]
  [InlineData("recipients", "text/plain", "new@example.test\r\nparent#1@example.test", "Invalid email address at row 2. No recipients were changed.")]
  [InlineData("recipients", "text/plain", "\n\"Email Address\"\n  ", "No valid email addresses.")]
  [InlineData("recipients", "text/plain", "contact\n\nheader\nnew@example.test", "Invalid email address at row 3. No recipients were changed.")]
  [InlineData("recipients", "text/plain", "\r\nEmail\r\nnew@example.test\r\nmissing@", "Invalid email address at row 4. No recipients were changed.")]
  public async Task Sync_InvalidContent_ReturnsValidationErrorAndPreservesData(string route, string mediaType, string data, string error)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "li", DisplayName = "Li Chen", FirstName = "Li" });
    await tables.ReplaceRecipientsAsync(["li@example.test"]);
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);

    using var content = new StringContent(data, Encoding.UTF8, mediaType);
    if (mediaType is null) content.Headers.ContentType = null;

    using var response = await client.PutAsync($"/api/automate/{route}", content, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(error, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.NotNull(await tables.GetUserAsync("li"));
    Assert.Equal(["li@example.test"], await tables.ListRecipientsAsync());
  }

  [Theory]
  [InlineData("")]
  [InlineData("\"Username\", FirstName, DISPLAYNAME\r\n")]
  public async Task SyncUsers_ValidCsv_ReconcilesDirectoryAndPreservesUnchangedRoles(string header)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "li", FirstName = "Li", DisplayName = "Li Chen", IsEditor = true, IsAdmin = true });
    await tables.CreateUserAsync(new User { RowKey = "old", FirstName = "Old", DisplayName = "Old User" });
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);

    var response = await client.PutAsync("/api/automate/users", new StringContent(header + "li,Li,Li Chen\r\n ed,Ed,Ed Lewis \r\n", Encoding.UTF8, "text/csv"), TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Null(await tables.GetUserAsync("username"));
    Assert.Null(await tables.GetUserAsync("old"));
    var existing = await tables.GetUserAsync("li");
    Assert.True(existing.IsAdmin && existing.IsEditor);
    var added = await tables.GetUserAsync("ed");
    Assert.Equal("Ed Lewis", added.DisplayName);
    Assert.Equal("Ed", added.FirstName);
    Assert.False(added.IsAdmin);
    Assert.False(added.IsEditor);
  }

  [Fact]
  public async Task SyncUsers_QuotedNamesAndDuplicateUsername_UpdatesOnceWithoutChangingRoles()
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "jo", FirstName = "Jo", DisplayName = "J. Lee", IsAdmin = true, IsEditor = true });
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);
    using var csv = new StringContent(""""
      tch,Alex,Mx Teacher
      jo,"Jo, Ann","Dr Lee ""Jr"""
       JO , " Jo, Ann ","Dr Lee ""Jr"""
      TCH, Alex ,Mx Teacher
      """", Encoding.UTF8, "text/csv");

    using var response = await client.PutAsync("/api/automate/users", csv, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    Assert.Equal(["jo", "tch"], (await tables.ListUsersAsync()).Select(u => u.RowKey));
    var jo = await tables.GetUserAsync("jo");
    Assert.Equal("Jo, Ann", jo.FirstName);
    Assert.Equal("Dr Lee \"Jr\"", jo.DisplayName);
    Assert.True(jo.IsEditor && jo.IsAdmin);
  }

  [Theory]
  [InlineData("Jo", true, false)]
  [InlineData("JO", false, true)]
  public async Task SyncUsers_ExistingAccountsWithConflictingRoles_LeavesDirectoryIntact(string username, bool editor, bool admin)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "jo", FirstName = "Jo", DisplayName = "Original" });
    await tables.CreateUserAsync(new User { RowKey = username, FirstName = "Jo", DisplayName = "Old", IsEditor = editor, IsAdmin = admin });
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);
    using var csv = new StringContent("ed,Ed,Ed Lewis\njo,Jo,Jo Lee", Encoding.UTF8, "text/csv");

    using var response = await client.PutAsync("/api/automate/users", csv, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Null(await tables.GetUserAsync("ed"));
    Assert.Equal("Original", (await tables.GetUserAsync("jo")).DisplayName);
    Assert.Equal("Old", (await tables.GetUserAsync(username)).DisplayName);
  }

  [Theory]
  [InlineData("jo,Jo")]
  [InlineData("jo,Jo,")]
  [InlineData("jo,\" \",Jo Lee")]
  [InlineData(",Jo,Jo Lee")]
  [InlineData("jo,Jo,Jo Lee,extra")]
  [InlineData("jo,Jo,\"unclosed")]
  [InlineData("jo,Jo,\"two\nlines\"")]
  [InlineData("jo,Jo,na\tme")]
  [InlineData("jo#1,Jo,Jo Lee")]
  [InlineData("jo 1,Jo,Jo Lee")]
  [InlineData("jo@example.test,Jo,Jo Lee")]
  [InlineData("\"jo,lee\",Jo,Jo Lee")]
  [InlineData(" ED ,Ed,Another Name")]
  public async Task SyncUsers_InvalidOrConflictingRow_ReturnsBadRequestAndPreservesDirectory(string invalid)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "li", FirstName = "Li", DisplayName = "Li Chen" });
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);
    using var csv = new StringContent("ed,Ed,Ed Lewis\r\n" + invalid, Encoding.UTF8, "text/csv");

    using var response = await client.PutAsync("/api/automate/users", csv, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    var existing = Assert.Single(await tables.ListUsersAsync());
    Assert.Equal("li", existing.RowKey);
  }

  [Theory]
  [InlineData("")]
  [InlineData("\r\n  \"Email Address\" \r\n")]
  [InlineData("E-MAILADDRESS\n")]
  [InlineData("Header\r")]
  [InlineData("contact\n")]
  public async Task SyncRecipients_MixedLines_ReplacesListWithDistinctUnsuppressedAddresses(string header)
  {
    using var scope = factory.Tables();
    scope.Mail.ExpectSuppressions("opted-out@example.test");
    var tables = new TableService();
    await tables.ReplaceRecipientsAsync(["removed@example.test"]);
    using var client = await factory.ClientAsync(antiforgery: false);
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);
    var data = header + " PARENT@EXAMPLE.TEST \r\nparent@example.test\r\n\r\n\"OPTED-OUT@example.test\" \r\n";

    var response = await client.PutAsync("/api/automate/recipients", new StringContent(data, Encoding.UTF8, "Text/Plain"), TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var counts = await response.Content.ReadFromJsonAsync<Dictionary<string, int>>(TestContext.Current.CancellationToken);
    Assert.Equal(1, counts["stored"]);
    Assert.Equal(1, counts["suppressed"]);
    Assert.Equal(["parent@example.test"], await tables.ListRecipientsAsync());
  }
}

[Collection(StandaloneStorageCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Feature", "Automation")]
public class UnconfiguredAutomationTests(AppFactory factory)
{
  [Theory]
  [InlineData("users")]
  [InlineData("recipients")]
  public async Task Sync_MissingConfiguration_RejectsImport(string route)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync();
    client.DefaultRequestHeaders.Add("X-Api-Key", AppFactory.SyncKey);
    using var settings = new StaticSettings(typeof(AutomationApi));
    AutomationApi.Configure(null);

    using var content = new StringContent("data");
    using var response = await client.PutAsync($"/api/automate/{route}", content, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal("A sync API key is not configured.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }
}
