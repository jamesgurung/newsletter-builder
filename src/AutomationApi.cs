using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace NewsletterBuilder;

public static partial class AutomationApi
{
  private static string _syncApiKey;

  // The staff feed has exactly three CSV fields per physical line. Quotes inside quoted fields are doubled.
  private const string UserField = """(?:[ \t]*"(?<field>(?:[^"]|"")*)"[ \t]*|(?<field>[^",]*))""";

  [GeneratedRegex("^" + UserField + "," + UserField + "," + UserField + "$")]
  private static partial Regex UserRowRegex();

  private static string ReadField(Capture field) => field.Value.Replace("\"\"", "\"", StringComparison.Ordinal).Trim();

  private static bool IsValidName(string name) => name.Length is > 0 and <= 32768 && !name.Any(char.IsControl);

  public static void Configure(string syncApiKey)
  {
    _syncApiKey = syncApiKey;
  }

  public static void MapAutomationApiPaths(this WebApplication app)
  {
    var group = app.MapGroup("/api/automate");

    group.MapPut("/recipients", [AllowAnonymous] async (HttpContext context, [FromHeader(Name = "X-Api-Key")] string auth) =>
    {
      if (string.IsNullOrEmpty(_syncApiKey)) return Results.Conflict("A sync API key is not configured.");
      if (auth != _syncApiKey) return Results.Unauthorized();

      if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) || !string.Equals(contentType.MediaType, "text/plain", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest("Content type must be text/plain.");
      using var reader = new StreamReader(context.Request.Body);
      var data = await reader.ReadToEndAsync();
      if (string.IsNullOrWhiteSpace(data)) return Results.BadRequest("Data cannot be empty.");
      return await Api.ReplaceRecipientsAsync(data.ReplaceLineEndings("\n").Split('\n'), context.Response, allowHeader: true);
    });

    group.MapPut("/users", [AllowAnonymous] async (HttpContext context, [FromHeader(Name = "X-Api-Key")] string auth) =>
    {
      if (string.IsNullOrEmpty(_syncApiKey)) return Results.Conflict("A sync API key is not configured.");
      if (auth != _syncApiKey) return Results.Unauthorized();

      if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var contentType) || !string.Equals(contentType.MediaType, "text/csv", StringComparison.OrdinalIgnoreCase))
        return Results.BadRequest("Content type must be text/csv.");
      using var reader = new StreamReader(context.Request.Body);
      var data = await reader.ReadToEndAsync();
      if (string.IsNullOrWhiteSpace(data)) return Results.BadRequest("Data cannot be empty.");
      var users = new Dictionary<string, (string FirstName, string DisplayName)>(StringComparer.Ordinal);
      var rows = data.Trim().ReplaceLineEndings("\n").Split('\n');
      for (var i = 0; i < rows.Length; i++)
      {
        var fields = UserRowRegex().Match(rows[i]).Groups["field"].Captures;
        if (fields.Count != 3) return Results.BadRequest($"Expected three CSV fields at row {i + 1}.");
        var username = ReadField(fields[0]).ToLowerInvariant();
        var firstName = ReadField(fields[1]);
        var displayName = ReadField(fields[2]);
        if (i == 0 && username == "username" && firstName.Equals("FirstName", StringComparison.OrdinalIgnoreCase) &&
            displayName.Equals("DisplayName", StringComparison.OrdinalIgnoreCase))
        {
          continue;
        }
        if (!TableService.IsValidRowKey(username) || username.Any(c => char.IsWhiteSpace(c) || c is '@' or ',' or '"') ||
            !IsValidName(firstName) || !IsValidName(displayName))
        {
          return Results.BadRequest($"Invalid username, first name or display name at row {i + 1}.");
        }

        var names = (firstName, displayName);
        if (!users.TryAdd(username, names) && users[username] != names)
        {
          return Results.BadRequest($"Conflicting details for the same username at row {i + 1}.");
        }
      }

      if (users.Count == 0) return Results.BadRequest("No valid staff users.");
      var service = new TableService();
      if (!await service.TryReplaceUsersAsync(users)) return Results.Conflict("Existing accounts have conflicting roles for the same username.");

      return Results.Ok();
    });
  }
}
