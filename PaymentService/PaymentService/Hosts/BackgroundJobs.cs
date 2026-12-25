using PaymentService.Hosts.Outbox;
using PaymentService.Hosts.Payments;
using PaymentService.Hosts.Receipts;
using Quartz;

namespace PaymentService.Hosts;

internal static class BackgroundJobs
{
    public static IServiceCollection AddBackgroundJobs(this IServiceCollection services)
    {
        services.AddScoped<CheckPaymentsService>();
        services.AddScoped<ProcessOutboxMessagesService>();
        services.AddScoped<ProcessReceiptsSendingService>();

        services.AddQuartz(quartz =>
        {
            var payments = new JobKey(nameof(CheckPaymentsJob));
            quartz.AddJob<CheckPaymentsJob>(payments)
                .AddTrigger(t => t.ForJob(payments)
                    .WithSimpleSchedule(s => s.WithIntervalInMinutes(1).RepeatForever()));

            var outbox = new JobKey(nameof(ProcessOutboxMessagesJob));
            quartz.AddJob<ProcessOutboxMessagesJob>(outbox)
                .AddTrigger(t => t.ForJob(outbox)
                    .WithSimpleSchedule(s => s.WithIntervalInSeconds(3).RepeatForever()));

            var receipts = new JobKey(nameof(ProcessReceiptsSendingJob));
            quartz.AddJob<ProcessReceiptsSendingJob>(receipts)
                .AddTrigger(t => t.ForJob(receipts)
                    .WithSimpleSchedule(s => s.WithIntervalInSeconds(10).RepeatForever()));
        });

        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
        return services;
    }
}
