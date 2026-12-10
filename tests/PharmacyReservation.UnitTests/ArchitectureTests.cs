using System.Reflection;
using PharmacyReservation.Modules.Orders;
using PharmacyReservation.Modules.Orders.Contracts;
using PharmacyReservation.Modules.Orders.Domain;
using PharmacyReservation.Modules.Payments;
using PharmacyReservation.Modules.Payments.Contracts;
using PharmacyReservation.Modules.Payments.Domain;
using PharmacyReservation.Modules.Pharmacies;
using PharmacyReservation.Modules.Pharmacies.Contracts;
using PharmacyReservation.Modules.Pharmacies.Domain;
using PharmacyReservation.Modules.Reservations;
using PharmacyReservation.Modules.Reservations.Contracts;
using PharmacyReservation.Modules.Reservations.Domain;

namespace PharmacyReservation.UnitTests;

/// <summary>Guards the module boundaries described in DesignDoc 3.2 and docs/Implementation.md.</summary>
public sealed class ArchitectureTests
{
    private const string ModulePrefix = "PharmacyReservation.Modules.";

    private static readonly Dictionary<string, Assembly[]> Modules = new()
    {
        ["Orders"] = [typeof(OrdersModule).Assembly, typeof(Order).Assembly, typeof(IOrderPaymentEvents).Assembly],
        ["Payments"] = [typeof(PaymentsModule).Assembly, typeof(Payment).Assembly, typeof(IPaymentService).Assembly],
        ["Pharmacies"] = [typeof(PharmaciesModule).Assembly, typeof(Pharmacy).Assembly, typeof(IPharmacyGateway).Assembly],
        ["Reservations"] = [typeof(ReservationsModule).Assembly, typeof(Reservation).Assembly, typeof(IReservationService).Assembly],
    };

    public static TheoryData<string> ModuleNames => [.. Modules.Keys];

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Module_UsesOtherModulesOnlyThroughTheirContracts(string module)
    {
        var violations = Modules[module]
            .SelectMany(assembly => References(assembly).Select(reference => (assembly, reference)))
            .Where(x => x.reference.StartsWith(ModulePrefix, StringComparison.Ordinal)
                && !x.reference.StartsWith($"{ModulePrefix}{module}", StringComparison.Ordinal)
                && !x.reference.EndsWith(".Contracts", StringComparison.Ordinal))
            .Select(x => $"{x.assembly.GetName().Name} -> {x.reference}")
            .ToList();

        Assert.Empty(violations);
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void DomainAndContracts_DependOnlyOnSharedKernel(string module)
    {
        var domainAndContracts = Modules[module].Where(a => a.GetName().Name!.EndsWith(".Domain") || a.GetName().Name!.EndsWith(".Contracts"));

        var violations = domainAndContracts
            .SelectMany(assembly => References(assembly)
                .Where(reference => !IsFramework(reference) && reference != "PharmacyReservation.SharedKernel")
                .Select(reference => $"{assembly.GetName().Name} -> {reference}"))
            .ToList();

        Assert.Empty(violations);
    }

    [Theory]
    [MemberData(nameof(ModuleNames))]
    public void Module_DoesNotDependOnPersistenceOrHosts(string module)
    {
        string[] forbidden = ["PharmacyReservation.Persistence", "PharmacyReservation.Hosting", "PharmacyReservation.Api", "PharmacyReservation.Worker"];

        var violations = Modules[module]
            .SelectMany(assembly => References(assembly).Where(forbidden.Contains).Select(reference => $"{assembly.GetName().Name} -> {reference}"))
            .ToList();

        Assert.Empty(violations);
    }

    private static IEnumerable<string> References(Assembly assembly) =>
        assembly.GetReferencedAssemblies().Select(name => name.Name!);

    private static bool IsFramework(string name) =>
        name is "netstandard" or "mscorlib" || name.StartsWith("System", StringComparison.Ordinal);
}
