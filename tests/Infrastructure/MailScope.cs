namespace NewsletterBuilder.Tests.Infrastructure;

// Used only in the non-parallel collection because Mailer.Configure is process-wide.
public sealed class MailScope : IDisposable
{
  private readonly StaticSettings settings = new(typeof(Mailer));
  private readonly MailSandbox previousSandbox = MailSandbox.Current;

  public MailSandbox Mail { get; } = new();

  public MailScope(bool development = false)
  {
    try
    {
      MailSandbox.Install();
      MailSandbox.Current = Mail;
      Mailer.Configure("test-token", development);
    }
    catch
    {
      Dispose();
      throw;
    }
  }

  public void Dispose()
  {
    MailSandbox.Current = previousSandbox;
    settings.Dispose();
    Mail.Verify();
  }
}
