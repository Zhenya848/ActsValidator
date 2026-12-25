using Quartz;

namespace PaymentService.Hosts.Receipts;

[DisallowConcurrentExecution]
public sealed class ProcessReceiptsSendingJob(ProcessReceiptsSendingService service) : IJob
{
    public Task Execute(IJobExecutionContext context) => service.Execute(context.CancellationToken);
}
