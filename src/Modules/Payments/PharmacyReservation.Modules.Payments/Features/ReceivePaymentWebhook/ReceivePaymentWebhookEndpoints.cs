using System.Text;
using PharmacyReservation.BuildingBlocks.Http;
using PharmacyReservation.Modules.Payments.Integration;
using PharmacyReservation.SharedKernel.Cqrs;

namespace PharmacyReservation.Modules.Payments.Features.ReceivePaymentWebhook;

internal static class ReceivePaymentWebhookEndpoints
{
    public static IEndpointRouteBuilder MapReceivePaymentWebhook(this IEndpointRouteBuilder app)
    {
        app.MapPost("/webhooks/payments", ReceiveAsync)
            .WithTags("Webhooks")
            .WithName("ReceivePaymentWebhook")
            .Produces(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }

    public static IEndpointRouteBuilder MapCompleteFakePayment(this IEndpointRouteBuilder app)
    {
        app.MapPost("/dev/payments/{externalPaymentId}/complete", CompleteFakePaymentAsync)
            .WithTags("Development")
            .WithName("CompleteFakePayment")
            .WithSummary("Simulates the payment provider: sends a signed webhook for the given payment.");

        return app;
    }

    private static async Task<IResult> ReceiveAsync(
        HttpRequest request,
        ICommandHandler<ReceivePaymentWebhookCommand, Unit> handler,
        CancellationToken cancellationToken)
    {
        using var reader = new StreamReader(request.Body, Encoding.UTF8);
        var payload = await reader.ReadToEndAsync(cancellationToken);
        var signature = request.Headers[WebhookSignature.HeaderName].ToString();

        var result = await handler.HandleAsync(new ReceivePaymentWebhookCommand(payload, signature), cancellationToken);
        return result.IsSuccess ? TypedResults.Ok() : result.Error.ToProblem();
    }

    private static async Task<IResult> CompleteFakePaymentAsync(
        string externalPaymentId,
        bool? succeeded,
        FakePaymentClient paymentProvider,
        ICommandHandler<ReceivePaymentWebhookCommand, Unit> handler,
        CancellationToken cancellationToken)
    {
        var webhook = paymentProvider.BuildWebhook(externalPaymentId, succeeded ?? true);
        if (webhook is null)
        {
            return TypedResults.NotFound();
        }

        var command = new ReceivePaymentWebhookCommand(webhook.Value.Payload, webhook.Value.Signature);
        var result = await handler.HandleAsync(command, cancellationToken);
        return result.IsSuccess ? TypedResults.Accepted((string?)null) : result.Error.ToProblem();
    }
}
