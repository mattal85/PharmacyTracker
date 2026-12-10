using PharmacyReservation.BuildingBlocks.Messaging;
using PharmacyReservation.Hosting;
using PharmacyReservation.Persistence;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddPharmacyReservation(builder.Configuration);
builder.Services.AddMessageProcessors();

var host = builder.Build();

// The API host (or a deployment step) applies migrations; the worker only waits for them.
await host.WaitForDatabaseAsync();
await host.RunAsync();
