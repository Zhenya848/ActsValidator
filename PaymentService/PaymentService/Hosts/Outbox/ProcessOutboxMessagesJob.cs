using Quartz;

namespace PaymentService.Hosts.Outbox;

[DisallowConcurrentExecution]
public sealed class ProcessOutboxMessagesJob(ProcessOutboxMessagesService service) : IJob
{
    public Task Execute(IJobExecutionContext context) => service.Execute(context.CancellationToken);
}
