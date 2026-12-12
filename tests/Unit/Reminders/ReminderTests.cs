using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace NewsletterBuilder.Tests.Unit.Reminders;

[Trait("Category", "Unit")]
[Trait("Feature", "Reminders")]
public class ReminderTests
{
  [Theory]
  [InlineData("00:00", 0, 0)]
  [InlineData("09:15", 9, 15)]
  [InlineData("23:59", 23, 59)]
  [InlineData("24:00", 0, 0)]
  public void SetTime_ValidTime_StoresConfiguredHourAndMinute(string value, int hour, int minute)
  {
    var reminder = new Reminder { Time = value };

    Assert.Equal(new TimeOnly(hour, minute), reminder.TimeOnly);
    Assert.Equal(value, reminder.Time);
  }

  [Theory]
  [InlineData(null)]
  [InlineData("")]
  [InlineData("09:60")]
  [InlineData("after lunch")]
  public void SetTime_InvalidTime_RejectsConfiguration(string value)
  {
    var reminder = new Reminder();
    Assert.Throws<ArgumentException>(nameof(value), () => reminder.Time = value);
  }

  [Theory]
  [InlineData(-5, 27, 14)]
  [InlineData(0, 30, 9)]
  [InlineData(9, 30, 0)]
  public void CalculateNextRun_FridayMorning_SelectsFirstUpcomingWeekdayInZone(int utcOffset, int expectedDay, int expectedHour)
  {
    var zone = TimeZoneInfo.CreateCustomTimeZone("school", TimeSpan.FromHours(utcOffset), "School", "School");
    var reminder = new Reminder { Time = "09:30" };
    var friday = new DateTime(2026, 3, 27, 9, 30, 0, DateTimeKind.Utc);

    reminder.CalculateNextRun(zone, friday);

    Assert.Equal(DateTimeKind.Utc, reminder.NextRunUtc.Kind);
    Assert.Equal(new DateTime(2026, 3, expectedDay, expectedHour, 30, 0, DateTimeKind.Utc), reminder.NextRunUtc);
  }

  [Fact]
  public async Task RunOnce_CancelledWhileWaiting_StopsBeforeDelivery()
  {
    var clock = new FakeTimeProvider();
    var settings = new AppSettings { Reminders = [new Reminder { Time = "09:00" }] };
    using var service = new ReminderService(clock, NullLogger<ReminderService>.Instance, settings);
    using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    var run = service.RunOnceAsync(stop.Token);
    await stop.CancelAsync();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
  }

  [Fact]
  public async Task StartAsync_NoReminders_CompletesWithoutSchedulingWork()
  {
    using var service = new ReminderService(NullLogger<ReminderService>.Instance, new AppSettings());
    await service.StartAsync(TestContext.Current.CancellationToken);
    await service.ExecuteTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
  }

  [Fact]
  public void CalculateNextRun_SundayBeforeReminder_DefersToMonday()
  {
    var reminder = new Reminder { Time = "09:00" };
    var sunday = new DateTime(2026, 3, 29, 8, 0, 0, DateTimeKind.Utc);

    reminder.CalculateNextRun(TimeZoneInfo.Utc, sunday);

    Assert.Equal(sunday.AddDays(1).AddHours(1), reminder.NextRunUtc);
  }

  [Fact]
  public async Task StartAsync_ConfiguredReminder_SchedulesAndCancelsTimerOnShutdown()
  {
    var clock = new SchedulingClock();
    var settings = new AppSettings { Reminders = [new Reminder { Time = "09:00" }] };
    using var service = new ReminderService(clock, NullLogger<ReminderService>.Instance, settings);
    var token = TestContext.Current.CancellationToken;

    await service.StartAsync(token);
    var delay = await clock.Scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
    await service.StopAsync(token);

    Assert.Equal(TimeSpan.FromHours(1), delay);
    Assert.True(service.ExecuteTask.IsCanceled);
  }

  private sealed class SchedulingClock() : FakeTimeProvider(new DateTimeOffset(2026, 3, 27, 8, 0, 0, TimeSpan.Zero))
  {
    public TaskCompletionSource<TimeSpan> Scheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override ITimer CreateTimer(TimerCallback callback, object state, TimeSpan dueTime, TimeSpan period)
    {
      var timer = base.CreateTimer(callback, state, dueTime, period);
      Scheduled.SetResult(dueTime);
      return timer;
    }
  }

  [Fact]
  public void CalculateNextRun_WeekdaySpringForward_ShiftsMissingTimeByOneHour()
  {
    var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Jerusalem");
    var reminder = new Reminder { Time = "02:30" };
    var thursday = new DateTime(2026, 3, 26, 21, 0, 0, DateTimeKind.Utc);

    reminder.CalculateNextRun(zone, thursday);

    Assert.Equal(new DateTime(2026, 3, 27, 3, 30, 0), TimeZoneInfo.ConvertTimeFromUtc(reminder.NextRunUtc, zone));
  }

  [Fact]
  public void CalculateNextRun_MissingTimeZone_RejectsConfiguration()
  {
    var reminder = new Reminder { Time = "09:00" };

    Assert.Throws<ArgumentNullException>("timeZone", () => reminder.CalculateNextRun(null));
  }
}
