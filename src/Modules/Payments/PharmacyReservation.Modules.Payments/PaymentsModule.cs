using PharmacyReservation.BuildingBlocks.Cqrs;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Payments.Contracts;
using PharmacyReservation.Modules.Payments.Features.ProcessPaymentWebhook;
using PharmacyReservation.Modules.Payments.Features.ReceivePaymentWebhook;
using PharmacyReservation.Modules.Payments.Integration;

namespace PharmacyReservation.Modules.Payments;

public static class PaymentsModule
{
    public const string WebhookSource = "Payments";

    public static IServiceCollection AddPaymentsModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<PaymentsOptions>()
            .Bind(configuration.GetSection(PaymentsOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddCqrsHandlers(typeof(PaymentsModule).Assembly);
        services.AddSingleton<FakePaymentClient>();
        services.AddSingleton<IPaymentClient>(provider => provider.GetRequiredService<FakePaymentClient>());
        services.AddScoped<IPaymentService, PaymentService>();
        services.AddInboxHandler(WebhookSource, messageId => new ProcessPaymentWebhookCommand(messageId));
        return services;
    }

    public static IEndpointRouteBuilder MapPaymentsEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapReceivePaymentWebhook();
        return app;
    }

    /// <summary>Endpoints that simulate the payment provider. Development only.</summary>
    public static IEndpointRouteBuilder MapPaymentsDevEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapCompleteFakePayment();
        return app;
    }
}
