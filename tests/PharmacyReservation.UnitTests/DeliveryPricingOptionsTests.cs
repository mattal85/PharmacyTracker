using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PharmacyReservation.Modules.Orders;

namespace PharmacyReservation.UnitTests;

public sealed class DeliveryPricingOptionsTests
{
    [Theory]
    [InlineData("14.99", true)]
    [InlineData("0", true)]
    [InlineData("14.995", false)]
    public void Fee_MustHaveAtMostTwoDecimals(string fee, bool valid)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["DeliveryPricing:Fee"] = fee })
            .Build();
        using var provider = new ServiceCollection().AddOrdersModule(configuration).BuildServiceProvider();

        var read = () => provider.GetRequiredService<IOptions<DeliveryPricingOptions>>().Value;

        if (valid)
        {
            Assert.NotNull(read());
        }
        else
        {
            Assert.Throws<OptionsValidationException>(() => read());
        }
    }
}