using Microsoft.Extensions.DependencyInjection;
using PaymentService.Hosts;
using PaymentService.Hosts.Outbox;
using PaymentService.Hosts.Payments;
using PaymentService.Hosts.Receipts;
using Quartz;
using Xunit;

namespace PaymentService.Tests;

public class BackgroundJobsTests
{
    [Fact]
    public async Task QuartzRegistersNonOverlappingJobsWithExpectedIntervals()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddBackgroundJobs();
        await using var provider = services.BuildServiceProvider();
        var scheduler = await provider.GetRequiredService<ISchedulerFactory>().GetScheduler();

        try
        {
            await CheckJob<CheckPaymentsJob>(scheduler, TimeSpan.FromMinutes(1));
            await CheckJob<ProcessOutboxMessagesJob>(scheduler, TimeSpan.FromSeconds(3));
            await CheckJob<ProcessReceiptsSendingJob>(scheduler, TimeSpan.FromSeconds(10));
        }
        finally
        {
            await scheduler.Shutdown();
        }
    }

    private static async Task CheckJob<TJob>(IScheduler scheduler, TimeSpan interval) where TJob : IJob
    {
        var key = new JobKey(typeof(TJob).Name);
        var job = await scheduler.GetJobDetail(key);
        Assert.NotNull(job);
        Assert.Equal(typeof(TJob), job.JobType);
        Assert.True(job.ConcurrentExecutionDisallowed);

        var trigger = Assert.Single(await scheduler.GetTriggersOfJob(key));
        var schedule = Assert.IsAssignableFrom<ISimpleTrigger>(trigger);
        Assert.Equal(interval, schedule.RepeatInterval);
        Assert.Equal(-1, schedule.RepeatCount);
    }
}
