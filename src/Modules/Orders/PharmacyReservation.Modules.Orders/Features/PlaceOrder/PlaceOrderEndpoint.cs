using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using PharmacyReservation.BuildingBlocks.Http;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.SharedKernel.Cqrs;
using PharmacyReservation.SharedKernel.Domain;

namespace PharmacyReservation.Modules.Orders.Features.PlaceOrder;

internal static class PlaceOrderEndpoint
{
    public const string IdempotencyKeyHeader = "Idempotency-Key";
    private const int MaxIdempotencyKeyLength = 100;

    public static RouteGroupBuilder MapPlaceOrder(this RouteGroupBuilder group)
    {
        group.MapPost("/", HandleAsync)
            .WithName("PlaceOrder")
            .WithSummary("Places an order: reserves products and starts the payment.")
            .Produces<PlaceOrderResponse>(StatusCodes.Status201Created)
            .Produces<PlaceOrderResponse>(StatusCodes.Status200OK)
            .Produces<PlaceOrderResponse>(StatusCodes.Status202Accepted)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        return group;
    }

    /// <returns>
    /// 201 for a new order, 200 for a retry with a known <c>Idempotency-Key</c>,
    /// 202 when the reservation outcome is not known yet (retry the same request),
    /// 422 when the key was already used for a different request.
    /// </returns>
    private static async Task<IResult> HandleAsync(
        [FromHeader(Name = IdempotencyKeyHeader)] string? idempotencyKey,
        PlaceOrderRequest request,
        ICommandHandler<PlaceOrderCommand, PlaceOrderResult> handler,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > MaxIdempotencyKeyLength)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [IdempotencyKeyHeader] = [$"The {IdempotencyKeyHeader} header is required (max {MaxIdempotencyKeyLength} characters)."],
            });
        }

        var result = await handler.HandleAsync(request.ToCommand(idempotencyKey), cancellationToken);
        if (!result.IsSuccess)
        {
            return result.Error.ToProblem();
        }

        var order = result.Value;
        var response = PlaceOrderResponse.From(order);
        var location = $"/orders/{order.OrderId}";

        return order switch
        {
            { Status: OrderStatus.Reserving } => TypedResults.Accepted(location, response),
            { IsNew: true } => TypedResults.Created(location, response),
            _ => TypedResults.Ok(response),
        };
    }
}

/// <param name="PaymentFailed">
/// True when the previous payment attempt failed. A retry of <c>POST /orders</c> does not start a new one;
/// the client calls <c>POST /orders/{orderId}/payments</c> instead.
/// </param>
public sealed record PlaceOrderResponse(
    Guid OrderId,
    OrderStatus Status,
    decimal TotalAmount,
    string Currency,
    string? PaymentUrl,
    string TrackingToken,
    string? CancellationReason,
    bool PaymentFailed,
    bool ReservationExpired)
{
    internal static PlaceOrderResponse From(PlaceOrderResult result) => new(
        result.OrderId,
        result.Status,
        result.TotalAmount,
        result.Currency,
        result.PaymentUrl,
        result.TrackingToken,
        result.CancellationReason,
        result.PaymentFailed,
        result.ReservationExpired);
}

public sealed record PlaceOrderRequest
{
    [Required]
    public Guid? PharmacyId { get; init; }

    [Required, MinLength(1), MaxLength(50), NoNullElements]
    public List<PlaceOrderItemRequest>? Items { get; init; }

    [Required]
    public BuyerRequest? Buyer { get; init; }

    [Required]
    public RecipientRequest? Recipient { get; init; }

    public InvoiceRequest? Invoice { get; init; }

    internal PlaceOrderCommand ToCommand(string idempotencyKey) => new(
        idempotencyKey,
        PharmacyId!.Value,
        Items!.Select(i => new PlaceOrderLine(i.ProductId, i.Quantity)).ToList(),
        new OrderPersonalData
        {
            Buyer = new CustomerDetails
            {
                FirstName = Buyer!.FirstName,
                LastName = Buyer.LastName,
                Email = Buyer.Email,
                PhoneNumber = Buyer.PhoneNumber,
            },
            Recipient = new DeliveryDetails
            {
                FirstName = Recipient!.FirstName,
                LastName = Recipient.LastName,
                PhoneNumber = Recipient.PhoneNumber,
                Address = Recipient.Address!.ToAddress(),
                DeliveryInstructions = Recipient.DeliveryInstructions,
            },
            Invoice = Invoice?.ToInvoiceDetails(),
        });
}

/// <summary>Rejects <c>[null]</c> in a JSON array; per-element validation skips null entries.</summary>
public sealed class NoNullElementsAttribute() : ValidationAttribute("The {0} field must not contain null elements.")
{
    public override bool IsValid(object? value) =>
        value is not IEnumerable<object?> items || items.All(item => item is not null);
}

public sealed record PlaceOrderItemRequest
{
    [Required, StringLength(100)]
    public string ProductId { get; init; } = "";

    [Range(1, 100)]
    public int Quantity { get; init; }
}

public sealed record BuyerRequest
{
    [Required, StringLength(100)]
    public string FirstName { get; init; } = "";

    [Required, StringLength(100)]
    public string LastName { get; init; } = "";

    // [EmailAddress] only checks for an '@' inside the text, so the pattern also requires a domain with a TLD.
    // It rejects spaces and misplaced dots and allows non-ASCII letters (e.g. Polish domains).
    private const string EmailPattern =
        @"^[^@\s.,;:<>()\[\]\\""]+(\.[^@\s.,;:<>()\[\]\\""]+)*@([\p{L}\p{N}]([\p{L}\p{N}-]{0,61}[\p{L}\p{N}])?\.)+(\p{L}{2,63}|xn--[a-zA-Z0-9-]{2,59})$";

    [Required, StringLength(200)]
    [RegularExpression(EmailPattern, ErrorMessage = "The Email field is not a valid e-mail address.")]
    public string Email { get; init; } = "";

    [Required, Phone, StringLength(30)]
    public string PhoneNumber { get; init; } = "";
}

public sealed record RecipientRequest
{
    [Required, StringLength(100)]
    public string FirstName { get; init; } = "";

    [Required, StringLength(100)]
    public string LastName { get; init; } = "";

    [Required, Phone, StringLength(30)]
    public string PhoneNumber { get; init; } = "";

    [Required]
    public AddressRequest? Address { get; init; }

    [StringLength(500)]
    public string? DeliveryInstructions { get; init; }
}

public sealed record AddressRequest
{
    [Required, StringLength(200)]
    public string Street { get; init; } = "";

    [Required, StringLength(20)]
    public string BuildingNumber { get; init; } = "";

    [StringLength(20)]
    public string? ApartmentNumber { get; init; }

    [Required, StringLength(10)]
    public string PostalCode { get; init; } = "";

    [Required, StringLength(100)]
    public string City { get; init; } = "";

    [Required, StringLength(2, MinimumLength = 2)]
    public string CountryCode { get; init; } = "";

    internal Address ToAddress() => new()
    {
        Street = Street,
        BuildingNumber = BuildingNumber,
        ApartmentNumber = ApartmentNumber,
        PostalCode = PostalCode,
        City = City,
        CountryCode = CountryCode.ToUpperInvariant(),
    };
}

/// <summary>Company invoice (company name + tax id) or private person invoice (first + last name).</summary>
public sealed record InvoiceRequest : IValidatableObject
{
    [StringLength(100)]
    public string? FirstName { get; init; }

    [StringLength(100)]
    public string? LastName { get; init; }

    [StringLength(200)]
    public string? CompanyName { get; init; }

    [StringLength(20)]
    public string? TaxIdentificationNumber { get; init; }

    [Required]
    public AddressRequest? Address { get; init; }

    private bool IsCompany => !string.IsNullOrWhiteSpace(CompanyName) || !string.IsNullOrWhiteSpace(TaxIdentificationNumber);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (IsCompany)
        {
            if (string.IsNullOrWhiteSpace(CompanyName) || string.IsNullOrWhiteSpace(TaxIdentificationNumber))
            {
                yield return new ValidationResult(
                    "A company invoice requires both company name and tax identification number.",
                    [nameof(CompanyName), nameof(TaxIdentificationNumber)]);
            }
        }
        else if (string.IsNullOrWhiteSpace(FirstName) || string.IsNullOrWhiteSpace(LastName))
        {
            yield return new ValidationResult(
                "A private person invoice requires first and last name.",
                [nameof(FirstName), nameof(LastName)]);
        }
    }

    internal InvoiceDetails ToInvoiceDetails() => new()
    {
        Type = IsCompany ? InvoiceType.Company : InvoiceType.Person,
        FirstName = FirstName,
        LastName = LastName,
        CompanyName = CompanyName,
        TaxIdentificationNumber = TaxIdentificationNumber,
        Address = Address!.ToAddress(),
    };
}
