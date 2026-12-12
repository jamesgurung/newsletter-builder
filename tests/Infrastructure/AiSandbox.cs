using System.ClientModel.Primitives;
using System.Net;
using System.Text;
using System.Text.Json;

namespace NewsletterBuilder.Tests.Infrastructure;

public sealed class AiSandbox
{
  public static IDisposable Install(AiSandbox standalone = null)
  {
    var settings = new StaticSettings(typeof(AIService));
    var http = new HttpClient(new Handler(standalone));
    try
    {
      AIService.Configure("https://ai.example.test", "test-model", "test-key", new HttpClientPipelineTransport(http));
    }
    catch
    {
      try { settings.Dispose(); }
      finally { http.Dispose(); }
      throw;
    }

    return new Scope(() =>
    {
      try { settings.Dispose(); }
      finally { http.Dispose(); }
      standalone?.Verify();
    });
  }

  public List<JsonElement> Requests { get; } = [];
  public Queue<string> Output { get; } = [];
  public Queue<string[]> Streams { get; } = [];

  private readonly List<string> unexpected = [];

  internal void Verify()
  {
    Assert.Empty(unexpected);
    Assert.Empty(Output);
    Assert.Empty(Streams);
  }

  private InvalidOperationException Unexpected(HttpRequestMessage request)
  {
    var error = $"Unexpected AI request {request.Method} {request.RequestUri.AbsolutePath}.";
    unexpected.Add(error);
    return new InvalidOperationException(error);
  }

  private sealed class Scope(Action exit) : IDisposable
  {
    public void Dispose() => exit();
  }

  private sealed class Handler(AiSandbox standalone) : HttpMessageHandler
  {
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
      var sandbox = standalone ?? NewsletterScope.Current?.Ai ?? throw new InvalidOperationException("No AI sandbox for this request.");
      if (request.Method != HttpMethod.Post || request.RequestUri.AbsoluteUri != "https://ai.example.test/openai/v1/responses")
        throw sandbox.Unexpected(request);
      var body = await request.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
      if (!body.TryGetProperty("model", out var model) || model.GetString() != "test-model") throw sandbox.Unexpected(request);
      sandbox.Requests.Add(body);
      if (body.TryGetProperty("stream", out var stream) && stream.GetBoolean())
      {
        if (!sandbox.Streams.TryDequeue(out var chunks)) throw sandbox.Unexpected(request);
        var events = chunks.Select((delta, sequence) =>
        {
          var data = JsonSerializer.Serialize(new { type = "response.output_text.delta", sequence_number = sequence,
            item_id = "msg_test", output_index = 0, content_index = 0, delta });
          return $"event: response.output_text.delta\ndata: {data}\n\n";
        });
        var done = JsonSerializer.Serialize(new { type = "response.output_text.done", sequence_number = chunks.Length,
          item_id = "msg_test", output_index = 0, content_index = 0, text = string.Concat(chunks) });
        var streamBody = string.Concat(events) + $"event: response.output_text.done\ndata: {done}\n\n";
        return new(HttpStatusCode.OK) { Content = new StringContent(streamBody, Encoding.UTF8, "text/event-stream") };
      }

      if (!sandbox.Output.TryDequeue(out var output)) throw sandbox.Unexpected(request);
      return new(HttpStatusCode.OK)
      {
        Content = JsonContent.Create(new
        {
          id = "resp_test", @object = "response", created_at = 1736942400, status = "completed", model = "test-model",
          output = new[] { new { type = "message", id = "msg_test", role = "assistant", status = "completed",
            content = new[] { new { type = "output_text", text = output, annotations = Array.Empty<object>() } } } }
        })
      };
    }
  }
}
