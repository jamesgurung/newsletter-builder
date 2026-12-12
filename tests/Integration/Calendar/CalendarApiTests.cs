using System.Net;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Calendar;

[Trait("Category", "Integration")]
[Trait("Feature", "Calendar")]
public class CalendarApiTests(AppFactory factory)
{
  private const string EventKey = "2032-02-29_2032-03-01_Book Fair";

  [Theory]
  [InlineData(Roles.Editor, true)]
  [InlineData(Roles.Contributor, false)]
  public async Task CreateEvent_AuthenticatedUser_SetsOwnerAndApprovalFromIdentity(string role, bool approved)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(role, "li");

    var response = await client.PostAsJsonAsync("/api/events", new { RowKey = $"  {EventKey} ", Owner = "other", IsApproved = !approved }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    var created = await response.Content.ReadFromJsonAsync<CalendarEvent>(TestContext.Current.CancellationToken);
    Assert.Equal(EventKey, created.RowKey);
    Assert.Equal("li", created.Owner);
    Assert.Equal(approved, created.IsApproved);
    var saved = await new TableService().GetEventAsync(EventKey);
    Assert.Equal("li", saved.Owner);
    Assert.Equal(approved, saved.IsApproved);
  }

  [Theory]
  [InlineData(null, "Invalid event key.")]
  [InlineData("2032-02-29_Book Fair", "Invalid event key.")]
  [InlineData("2031-02-29_2032-03-01_Book Fair", "Invalid start date.")]
  [InlineData("2032-02-29_2032-02-30_Book Fair", "Invalid end date.")]
  [InlineData("2032-02-29_2032-03-01_  ", "Invalid title.")]
  public async Task CreateEvent_InvalidKey_ReturnsSpecificValidationError(string key, string error)
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PostAsJsonAsync("/api/events", new { RowKey = key }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    Assert.Equal(error, await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
  }

  [Fact]
  public async Task CreateEvent_EndBeforeStart_ReturnsBadRequest()
  {
    using var scope = factory.Tables();
    using var client = await factory.ClientAsync(Roles.Contributor);

    var response = await client.PostAsJsonAsync("/api/events", new { RowKey = "2032-03-01_2032-02-29_Book Fair" }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
  }

  [Fact]
  public async Task CreateEvent_DuplicateKey_ReturnsConflictAndPreservesOwner()
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateEventAsync(new CalendarEvent { RowKey = EventKey, Owner = "original" });
    using var client = await factory.ClientAsync(Roles.Editor);

    var response = await client.PostAsJsonAsync("/api/events", new { RowKey = EventKey }, TestContext.Current.CancellationToken);

    Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    Assert.Equal("Event already exists.", await response.Content.ReadFromJsonAsync<string>(TestContext.Current.CancellationToken));
    Assert.Equal("original", (await tables.GetEventAsync(EventKey)).Owner);
  }

  [Theory]
  [InlineData(Roles.Editor, HttpStatusCode.OK)]
  [InlineData(Roles.Contributor, HttpStatusCode.Forbidden)]
  public async Task ApproveEvent_PendingEvent_OnlyEditorCanApprove(string role, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateEventAsync(new CalendarEvent { RowKey = EventKey, Owner = "li" });
    using var client = await factory.ClientAsync(role);

    var response = await client.PostAsync($"/api/events/{EventKey}/approve", null, TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    var item = await tables.GetEventAsync(EventKey);
    Assert.Equal("li", item.Owner);
    Assert.Equal(expected == HttpStatusCode.OK, item.IsApproved);
  }

  [Theory]
  [InlineData(Roles.Contributor, "li", HttpStatusCode.OK)]
  [InlineData(Roles.Contributor, "other", HttpStatusCode.Forbidden)]
  [InlineData(Roles.Editor, "other", HttpStatusCode.OK)]
  public async Task DeleteEvent_ExistingEvent_OnlyOwnerOrEditorCanDelete(string role, string username, HttpStatusCode expected)
  {
    using var scope = factory.Tables();
    var tables = new TableService();
    await tables.CreateEventAsync(new CalendarEvent { RowKey = EventKey, Owner = "li" });
    using var client = await factory.ClientAsync(role, username);

    var response = await client.DeleteAsync($"/api/events/{EventKey}", TestContext.Current.CancellationToken);

    Assert.Equal(expected, response.StatusCode);
    Assert.Equal(expected == HttpStatusCode.OK, await tables.GetEventAsync(EventKey) is null);
  }
}
