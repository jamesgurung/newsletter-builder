using System.Net;
using AngleSharp.Html.Parser;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Users;

[Trait("Category", "Integration")]
[Trait("Feature", "Users")]
public class UserApiTests(AppFactory factory)
{
  [Fact]
  public async Task CreateUser_AdminSuppliesRolesAndWhitespace_CreatesTrimmedContributor()
  {
    using var scope = factory.Tables();
    using var admin = await factory.ClientAsync(Roles.Admin);
    var input = new { RowKey = "  LI  ", FirstName = " Li ", DisplayName = "  Li Chen  ", IsEditor = true, IsAdmin = true };

    var response = await admin.PostAsJsonAsync("/api/users", input, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var user = await new TableService().GetUserAsync("li");
    Assert.NotNull(user);
    Assert.Equal("Li", user.FirstName);
    Assert.Equal("Li Chen", user.DisplayName);
    Assert.False(user.IsEditor);
    Assert.False(user.IsAdmin);
  }

  [Theory]
  [InlineData(null, "Li", "Li Chen", "Invalid username.")]
  [InlineData("  ", "Li", "Li Chen", "Invalid username.")]
  [InlineData("li", "Li", null, "Invalid display name.")]
  [InlineData("li", "Li", "  ", "Invalid display name.")]
  [InlineData("li", null, "Li Chen", "Invalid first name.")]
  public async Task CreateUser_RequiredFieldMissing_ReturnsBadRequest(string username, string first, string display, string error)
  {
    using var scope = factory.Tables();
    using var admin = await factory.ClientAsync(Roles.Admin);

    var response = await admin.PostAsJsonAsync("/api/users", new { RowKey = username, FirstName = first, DisplayName = display }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(error, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Empty(await new TableService().ListUsersAsync());
  }

  [Fact]
  public async Task CreateUser_AlreadyRegistered_ReturnsConflictAndRetainsOriginalName()
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "li", FirstName = "Li", DisplayName = "Li Chen" });
    using var admin = await factory.ClientAsync(Roles.Admin);

    var response = await admin.PostAsJsonAsync("/api/users", new { RowKey = "LI", FirstName = "New", DisplayName = "Other" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal("User already exists.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Equal("Li Chen", (await tables.GetUserAsync("li")).DisplayName);
  }

  [Theory]
  [InlineData(Roles.Contributor, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Editor, HttpStatusCode.Forbidden)]
  [InlineData(Roles.Admin, HttpStatusCode.OK)]
  public async Task DeleteUser_AuthenticatedRole_OnlyAdminRemovesUser(string role, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "other" });
    using var client = await factory.ClientAsync(role);

    var response = await client.DeleteAsync("/api/users/other", TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    Assert.Equal(expected == HttpStatusCode.OK, await tables.GetUserAsync("other") is null);
  }

  [Theory]
  [InlineData(Roles.Contributor, false)]
  [InlineData(Roles.Editor, false)]
  [InlineData(Roles.Admin, true)]
  public async Task OpenDashboard_AuthenticatedRole_ShowsDirectoryAndRecipientPanelsOnlyToAdmin(string role, bool visible)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateUserAsync(new User { RowKey = "li", FirstName = "Li", DisplayName = "Li Chen" });
    await tables.ReplaceRecipientsAsync(["news@example.test", "parent@example.test"]);
    using var client = await factory.ClientAsync(role);

    using var page = new HtmlParser().ParseDocument(await client.GetStringAsync("/", TestContext.Current.CancellationToken));

    Assert.Equal(visible, page.QuerySelector("#users-panel") is not null);
    Assert.Equal(visible, page.QuerySelector("#recipients-panel") is not null);
    if (visible)
    {
      Assert.Contains("Li Chen", page.QuerySelector("#users").TextContent);
      Assert.Contains("2 registered recipients", page.QuerySelector("#recipients-panel").TextContent);
    }
  }
}
