namespace NewsletterBuilder.Tests.Infrastructure;

public sealed class NewsletterScope : IDisposable
{
  private static readonly AsyncLocal<NewsletterScope> active = new();
  private readonly IDisposable binding;
  private string unexpectedBrowserRequest;

  internal void RecordUnexpectedRequest(string url) => Interlocked.CompareExchange(ref unexpectedBrowserRequest, url, null);

  internal static NewsletterScope Current => active.Value;
  internal ITestOutputHelper Output { get; } = TestContext.Current.TestOutputHelper;
  public TableStore Table { get; } = new();
  public BlobStore Blob { get; } = new();
  public MailSandbox Mail { get; } = new();
  public AiSandbox Ai { get; } = new();

  internal NewsletterScope() => binding = Enter();

  // Playwright dispatches callbacks outside xUnit's execution context.
  internal IDisposable Enter()
  {
    var restore = new Restore(Current);
    active.Value = this;
    return restore;
  }

  private sealed class Restore(NewsletterScope previous) : IDisposable
  {
    public void Dispose() => active.Value = previous;
  }

  public void Dispose()
  {
    binding.Dispose();
    Assert.Multiple(Mail.Verify, Ai.Verify, () => Assert.Null(Interlocked.Exchange(ref unexpectedBrowserRequest, null)));
  }
}
