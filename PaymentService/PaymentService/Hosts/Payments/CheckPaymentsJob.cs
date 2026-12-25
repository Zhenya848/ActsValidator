using Quartz;

namespace PaymentService.Hosts.Payments;

[DisallowConcurrentExecution]
public sealed class CheckPaymentsJob(CheckPaymentsService service) : IJob
{
    public Task Execute(IJobExecutionContext context) => service.Execute(context.CancellationToken);
}
