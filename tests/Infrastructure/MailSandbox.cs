using System.Net;
using System.Text.Json;
using PostmarkDotNet;

namespace NewsletterBuilder.Tests.Infrastructure;

public sealed class MailSandbox : ISimpleHttpClient
{
  private static readonly AsyncLocal<MailSandbox> active = new();

  public static MailSandbox Current
  {
    get => active.Value;
    set => active.Value = value;
  }

  public static void Install() => PostmarkClientBase.ClientFactory = () => new MailSandbox();

  private readonly List<string> expected = [];
  private readonly List<string> received = [];

  public void ExpectSuppressions(params string[] emails)
  {
    expected.Add("suppressions");
    suppressedRecipients.AddRange(emails);
  }

  public void ExpectBatch(int size) => expected.Add($"batch of {size}");

  internal void Verify() => Assert.Equal(expected, received);

  private readonly List<string> suppressedRecipients = [];
  public List<JsonElement> Messages { get; } = [];
  public bool RejectMessages { get; set; }
  public bool Offline { get; set; }

  public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
  {
    // Postmark may cache its transport. Resolve the current test for each request.
    var sandbox = Current ?? NewsletterScope.Current?.Mail ?? throw new InvalidOperationException("No Postmark sandbox for this request.");
    var path = request.RequestUri.AbsolutePath;
    if (request.Method == HttpMethod.Get && path == "/message-streams/broadcast/suppressions/dump")
    {
      sandbox.Record("suppressions");
      return new(HttpStatusCode.OK)
      {
        Content = JsonContent.Create(new { Suppressions = sandbox.suppressedRecipients.Select(email => new { EmailAddress = email }) },
          options: JsonSerializerOptions.Default)
      };
    }

    if (request.Method != HttpMethod.Post || path != "/email/batch")
    {
      sandbox.Record($"{request.Method} {path}");
      throw new InvalidOperationException("Unexpected Postmark request.");
    }

    var batch = await request.Content.ReadFromJsonAsync<JsonElement[]>();
    sandbox.Record($"batch of {batch.Length}");
    sandbox.Messages.AddRange(batch);
    return new(HttpStatusCode.OK)
    {
      Content = JsonContent.Create(batch.Select((message, index) => new
      {
        To = message.GetProperty("To").GetString(),
        ErrorCode = sandbox.RejectMessages ? 406 : 0,
        Message = sandbox.RejectMessages ? "Inactive recipient" : "OK",
        MessageID = $"00000000-0000-0000-0000-{index:D12}",
        SubmittedAt = "2025-01-15T12:00:00Z"
      }), options: JsonSerializerOptions.Default)
    };
  }

  private void Record(string operation)
  {
    received.Add(operation);
    if (received.Count > expected.Count || expected[received.Count - 1] != operation)
      throw new InvalidOperationException($"Unexpected Postmark {operation}.");
    if (Offline) throw new HttpRequestException("Postmark transport unavailable.");
  }
}
