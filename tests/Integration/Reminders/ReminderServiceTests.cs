using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NewsletterBuilder.Entities;
using NewsletterBuilder.Tests.Infrastructure;

namespace NewsletterBuilder.Tests.Integration.Reminders;

[Collection(StandaloneStorageCollection.Name)]
[Trait("Category", "Integration")]
[Trait("Infrastructure", "InProcess")]
[Trait("Feature", "Reminders")]
public sealed class ReminderServiceTests : IDisposable
{
  private readonly TableService.Settings previous = TableService.Defaults;

  public ReminderServiceTests() => TableService.Defaults = new TableService.Settings(new TableStore(), AppFactory.Domain);

  public void Dispose() => TableService.Defaults = previous;

  [Fact]
  public async Task RunOnce_ClocksChangeOverWeekend_SendsOnlyDueDraftsToKnownNonEditors()
  {
    using var mail = new MailScope();
    mail.Mail.ExpectBatch(1);
    var tables = new TableService();
    await ArticleData.CreateIssueAsync("2026-03-31");
    await tables.CreateUserAsync(new User { RowKey = "lee", FirstName = "Lee" });
    await tables.CreateUserAsync(new User { RowKey = "sam", FirstName = "Sam" });
    await tables.CreateUserAsync(new User { RowKey = "editor", IsEditor = true });
    await tables.CreateArticleAsync(new Article
    {
      RowKey = "2026-03-31_choir", Title = "Choir", Contributors = "lee,editor,unknown,sam", Content = ArticleData.Draft
    });
    await ArticleData.CreateArticleAsync("2026-03-31_music", submitted: true);
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 27, 10, 0, 0, TimeSpan.Zero));
    var settings = new AppSettings
    {
      NewsletterEditorUrl = "https://editor.example.test",
      FromEmail = "school@example.test",
      ReminderReplyTo = "news@example.test",
      Reminders =
      [
        new Reminder { Time = "09:00", DaysBeforeDeadline = 1, Subject = "Due tomorrow", Message = "Please finish your draft." },
        new Reminder { Time = "09:30", DaysBeforeDeadline = 1, Subject = "Later" }
      ]
    };
    using var service = new ReminderService(clock, NullLogger<ReminderService>.Instance, settings);

    var run = service.RunOnceAsync(TestContext.Current.CancellationToken);
    var monday = new DateTimeOffset(2026, 3, 30, 8, 0, 0, TimeSpan.Zero);
    Assert.Equal(monday.UtcDateTime, settings.Reminders[0].NextRunUtc);
    clock.SetUtcNow(monday);
    await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    var message = Assert.Single(mail.Mail.Messages);
    Assert.Equal("lee@example.test,sam@example.test", message.GetProperty("To").GetString());
    Assert.Equal("Due tomorrow", message.GetProperty("Subject").GetString());
    Assert.Equal("news@example.test", message.GetProperty("ReplyTo").GetString());
    var body = message.GetProperty("HtmlBody").GetString();
    Assert.Contains("Hi Lee and Sam", body);
    Assert.Contains("Please finish your draft.", body);
    Assert.Contains("not yet been submitted", body);
    Assert.Contains("https://editor.example.test/2026-03-31/choir", body);
  }

  [Fact]
  public async Task RunOnce_AmbiguousDeadline_ContinuesWithOtherRemindersAtSameTime()
  {
    using var mail = new MailScope();
    mail.Mail.ExpectBatch(1);
    var tables = new TableService();
    await tables.CreateNewsletterAsync(new Newsletter { RowKey = "2026-04-02", Deadline = "2026-04-01" });
    await tables.CreateNewsletterAsync(new Newsletter { RowKey = "2026-04-03", Deadline = "2026-04-01" });
    await ArticleData.CreateIssueAsync("2026-03-31");
    await ArticleData.CreateArticleAsync("2026-03-31_music", content: null);
    await tables.CreateUserAsync(new User { RowKey = "alex", FirstName = "Alex" });
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 30, 7, 59, 0, TimeSpan.Zero));
    var settings = new AppSettings
    {
      FromEmail = "school@example.test",
      ReminderReplyTo = "news@example.test",
      Reminders =
      [
        new Reminder { Time = "09:00", DaysBeforeDeadline = 2, Subject = "Ambiguous" },
        new Reminder { Time = "09:00", DaysBeforeDeadline = 1, Subject = "Tomorrow" }
      ]
    };
    using var service = new ReminderService(clock, NullLogger<ReminderService>.Instance, settings);

    var run = service.RunOnceAsync(TestContext.Current.CancellationToken);
    clock.Advance(TimeSpan.FromMinutes(1));
    await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    var message = Assert.Single(mail.Mail.Messages);
    Assert.Equal("Tomorrow", message.GetProperty("Subject").GetString());
    Assert.Equal("alex@example.test", message.GetProperty("To").GetString());
    var body = message.GetProperty("HtmlBody").GetString();
    Assert.Contains("Hi Alex", body);
    Assert.DoesNotContain("not yet been submitted", body);
  }

  [Fact]
  public async Task RunOnce_SchedulingOverrunsDeadline_SkipsMissingIssueAndSubmittedWork()
  {
    using var mail = new MailScope();
    await ArticleData.CreateIssueAsync("2026-03-31");
    await ArticleData.CreateArticleAsync("2026-03-31_music", submitted: true);
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 30, 7, 59, 59, TimeSpan.Zero))
    {
      AutoAdvanceAmount = TimeSpan.FromSeconds(2)
    };
    var settings = new AppSettings
    {
      Reminders = [new Reminder { Time = "09:00", DaysBeforeDeadline = 1 }, new Reminder { Time = "09:00", DaysBeforeDeadline = 2 }]
    };
    using var logs = LoggerFactory.Create(builder => builder.AddProvider(new TestOutputLoggerProvider()));
    using var service = new ReminderService(clock, logs.CreateLogger<ReminderService>(), settings);

    await service.RunOnceAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    var output = TestContext.Current.TestOutputHelper.Output;
    Assert.Contains("No reminders to send for -1d", output);
    Assert.Contains("No reminders to send for -2d", output);
    Assert.Empty(mail.Mail.Messages);
  }

  [Theory]
  [InlineData(28)]
  [InlineData(29)]
  public async Task RunOnce_FridayTimerResumesOnWeekend_BlocksDelivery(int day)
  {
    using var mail = new MailScope();
    var clock = new FakeTimeProvider(new DateTimeOffset(2026, 3, 27, 8, 59, 0, TimeSpan.Zero));
    var settings = new AppSettings { Reminders = [new Reminder { Time = "09:00" }] };
    using var logs = LoggerFactory.Create(builder => builder.AddProvider(new TestOutputLoggerProvider()));
    using var service = new ReminderService(clock, logs.CreateLogger<ReminderService>(), settings);

    var run = service.RunOnceAsync(TestContext.Current.CancellationToken);
    clock.SetUtcNow(new DateTimeOffset(2026, 3, day, 10, 0, 0, TimeSpan.Zero));
    await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    Assert.Contains("Cannot send emails at the weekend.", TestContext.Current.TestOutputHelper.Output);
    Assert.Empty(mail.Mail.Messages);
  }
}
