using PharmacyReservation.Modules.Orders.Domain;

namespace PharmacyReservation.UnitTests;

public sealed class OrderTests
{
    [Fact]
    public void Create_StartsInReservingWithAmountsAndHistory()
    {
        var order = TestData.NewOrder(
            new OrderLine("APAP", "Apap", 12.99m, 0.08m, 2),
            new OrderLine("IBUPROM", "Ibuprom", 9.49m, 0.08m, 1));

        Assert.Equal(OrderStatus.Reserving, order.Status);
        Assert.Equal(35.47m, order.ItemsAmount);
        Assert.Equal(14.99m, order.DeliveryFee);
        Assert.Equal(50.46m, order.TotalAmount);
        Assert.Equal(0, order.Version);

        var entry = Assert.Single(order.StatusHistory);
        Assert.Null(entry.PreviousStatus);
        Assert.Equal(OrderStatus.Reserving, entry.NewStatus);
    }

    [Fact]
    public void Cancel_TruncatesAnOverLongReason()
    {
        var order = TestData.NewOrder();

        order.Cancel(new string('x', 2000), TestData.Now);

        Assert.Equal(Order.MaxReasonLength, order.CancellationReason!.Length);
        Assert.Equal(Order.MaxReasonLength, order.StatusHistory[^1].Reason!.Length);
    }

    [Theory]
    [InlineData(12.995, 14.99)]
    [InlineData(12.99, 14.995)]
    public void Create_WithMoreThanTwoDecimals_Throws(double price, double fee)
    {
        Assert.Throws<ArgumentException>(() => Order.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            customerId: null,
            "key-1",
            "REQUEST-HASH",
            [new OrderLine("APAP", "Apap", (decimal)price, 0.08m, 1)],
            (decimal)fee,
            "PLN",
            TestData.PersonalData(),
            "HASH",
            TestData.Now.AddDays(30),
            TestData.Now));
    }

    [Fact]
    public void Create_WithoutItems_Throws()
    {
        Assert.Throws<ArgumentException>(() => Order.Create(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            customerId: null,
            "key-1",
            "REQUEST-HASH",
            lines: [],
            deliveryFee: 14.99m,
            "PLN",
            TestData.PersonalData(),
            "HASH",
            TestData.Now.AddDays(30),
            TestData.Now));
    }

    [Fact]
    public void HappyPath_RecordsEveryTransitionAndBumpsVersion()
    {
        var order = TestData.NewOrder();

        order.MarkReserved(TestData.Now.AddSeconds(1));
        order.MarkPaid(TestData.Now.AddSeconds(2));
        order.MarkSubmittedToPharmacy(TestData.Now.AddSeconds(3));

        Assert.Equal(OrderStatus.SubmittedToPharmacy, order.Status);
        Assert.Equal(3, order.Version);
        Assert.Equal(
            [OrderStatus.Reserving, OrderStatus.PendingPayment, OrderStatus.Paid, OrderStatus.SubmittedToPharmacy],
            order.StatusHistory.Select(h => h.NewStatus));
        Assert.Equal([0, 1, 2, 3], order.StatusHistory.Select(h => h.Sequence));
        Assert.Equal(TestData.Now.AddSeconds(3), order.UpdatedAt);
    }

    [Fact]
    public void MarkPaid_BeforeReservation_Throws()
    {
        var order = TestData.NewOrder();

        var exception = Assert.Throws<InvalidOrderStatusTransitionException>(() => order.MarkPaid(TestData.Now));

        Assert.Equal(OrderStatus.Reserving, exception.From);
        Assert.Equal(OrderStatus.Paid, exception.To);
        Assert.Equal(OrderStatus.Reserving, order.Status);
        Assert.Single(order.StatusHistory);
    }

    [Fact]
    public void Cancel_StoresReasonAndIsTerminal()
    {
        var order = TestData.NewOrder();

        order.Cancel("Reservation rejected", TestData.Now);

        Assert.Equal(OrderStatus.Canceled, order.Status);
        Assert.Equal("Reservation rejected", order.CancellationReason);
        Assert.Throws<InvalidOrderStatusTransitionException>(() => order.MarkReserved(TestData.Now));
    }

    [Fact]
    public void Cancel_AfterPayment_IsNotAllowed()
    {
        var order = TestData.NewOrder();
        order.MarkReserved(TestData.Now);
        order.MarkPaid(TestData.Now);

        // A paid order goes through Refunding instead (DesignDoc 4.11).
        Assert.Throws<InvalidOrderStatusTransitionException>(() => order.Cancel("Too late", TestData.Now));
    }

    [Theory]
    [InlineData(OrderStatus.Expired, true)]
    [InlineData(OrderStatus.Canceled, true)]
    [InlineData(OrderStatus.Paid, true)]
    [InlineData(OrderStatus.SubmittedToPharmacy, false)]
    [InlineData(OrderStatus.Refunding, false)]
    public void PendingPayment_AllowedTransitions(OrderStatus next, bool allowed)
    {
        var order = TestData.NewOrder();
        order.MarkReserved(TestData.Now);

        Assert.Equal(allowed, order.CanTransitionTo(next));
    }
}
