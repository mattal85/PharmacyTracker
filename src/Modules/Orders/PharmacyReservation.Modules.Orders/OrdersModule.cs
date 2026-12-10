using System.ComponentModel.DataAnnotations;
using PharmacyReservation.BuildingBlocks.Cqrs;
using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Modules.Orders.Contracts;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Orders.Features.GetOrder;
using PharmacyReservation.Modules.Orders.Features.PlaceOrder;
using PharmacyReservation.Modules.Orders.Features.RetryPayment;
using PharmacyReservation.Modules.Orders.Features.SubmitOrderToPharmacy;

namespace PharmacyReservation.Modules.Orders;

/// <summary>Delivery fee price list (DesignDoc 1.3, assumption 16).</summary>
public sealed class DeliveryPricingOptions
{
    public const string SectionName = "DeliveryPricing";

    [Range(0, 1000)]
    public decimal Fee { get; set; } = 14.99m;

    [Required, StringLength(3, MinimumLength = 3)]
    public string Currency { get; set; } = "PLN";
}

public static class OrdersModule
{
    public static IServiceCollection AddOrdersModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<DeliveryPricingOptions>()
            .Bind(configuration.GetSection(DeliveryPricingOptions.SectionName))
            .ValidateDataAnnotations()
            .Validate(o => Order.IsValidAmount(o.Fee), "DeliveryPricing:Fee must have at most two decimal places.")
            .ValidateOnStart();
        services.AddOptions<TrackingTokenOptions>()
            .Bind(configuration.GetSection(TrackingTokenOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        // The validation source generator only sees endpoints of the assembly that calls AddValidation,
        // so every module that maps endpoints with validated request bodies calls it itself.
        services.AddValidation();

        services.AddCqrsHandlers(typeof(OrdersModule).Assembly);
        services.AddSingleton<TrackingTokenService>();
        services.AddScoped<IOrderPaymentEvents, OrderPaymentEvents>();
        services.AddOutboxHandler(
            SubmitOrderToPharmacyMessage.EventType,
            messageId => new SubmitOrderToPharmacyCommand(messageId));

        return services;
    }

    public static IEndpointRouteBuilder MapOrdersEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/orders").WithTags("Orders");
        group.MapPlaceOrder();
        group.MapGetOrder();
        group.MapRetryPayment();
        return app;
    }
}
