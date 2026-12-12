using Microsoft.Extensions.Logging;

namespace NewsletterBuilder.Tests.Infrastructure;

internal sealed class TestOutputLoggerProvider : ILoggerProvider
{
  internal static void Configure(ILoggingBuilder logging)
  {
    logging.ClearProviders().AddProvider(new TestOutputLoggerProvider()).SetMinimumLevel(LogLevel.Warning)
      .AddFilter("Microsoft", LogLevel.Error).AddFilter("System", LogLevel.Error);
  }

  public ILogger CreateLogger(string categoryName) => new TestOutputLogger(categoryName);
  public void Dispose() { }

  private sealed class TestOutputLogger(string category) : ILogger
  {
    public IDisposable BeginScope<TState>(TState state) => null;
    public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception,
      Func<TState, Exception, string> formatter)
    {
      if (!IsEnabled(logLevel)) return;
      var output = NewsletterScope.Current?.Output ?? TestContext.Current.TestOutputHelper;
      if (output is null) return;
      var message = $"{logLevel}: {category}[{eventId.Id}] {formatter(state, exception)}";
      output.WriteLine(exception is null ? message : $"{message}{Environment.NewLine}{exception}");
    }
  }
}
