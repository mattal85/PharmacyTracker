using System.Text.Json.Serialization;
using PharmacyReservation.Hosting;
using PharmacyReservation.Modules.Orders;
using PharmacyReservation.Modules.Payments;
using PharmacyReservation.Persistence;
using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddPharmacyReservation(builder.Configuration);

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(options => options.WithTitle("Pharmacy Reservation API"));
    app.MapPaymentsDevEndpoints();
}

app.MapOrdersEndpoints();
app.MapPaymentsEndpoints();

await app.InitializeDatabaseAsync();
await app.RunAsync();

public partial class Program;
