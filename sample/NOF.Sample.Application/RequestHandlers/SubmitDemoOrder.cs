using NOF.Application;
using System.Net.Mail;

namespace NOF.Sample.Application;

/// <summary>Application stages transport-independent intents and saves them in one unit of work.</summary>
public sealed class SubmitDemoOrder(IPersistenceSession session, IOutbox outbox) : MessageDispatchService.SubmitOrder
{
    public override async Task<Result> HandleAsync(SubmitDemoOrderRequest request, InvocationContext context, CancellationToken cancellationToken)
    {
        if (!MailAddress.TryCreate(request.Email, out _))
        {
            return new InvalidRecipient("Provide a valid demonstration email address.");
        }
        var orderId = Guid.NewGuid();
        await outbox.EnqueueAsync(new OrderCreated(orderId), context.Context, cancellationToken: cancellationToken);
        await outbox.EnqueueAsync(new SendEmail(request.Email, "Created", "Order created.", OrderId: orderId), context.Context, cancellationToken: cancellationToken);
        await session.SaveChangesAsync(cancellationToken);
        return new SubmittedDemoOrder(orderId);
    }
}
