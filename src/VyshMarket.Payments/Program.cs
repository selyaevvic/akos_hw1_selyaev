using System.Text.Json;
using VyshMarket.Messaging;
using static VyshMarket.Messaging.Database;

var builder = WebApplication.CreateBuilder(args);
var database = new Database(builder.Configuration["DataDirectory"] ?? "data/payments", """
    CREATE TABLE IF NOT EXISTS accounts (
        user_id TEXT PRIMARY KEY, balance INTEGER NOT NULL CHECK (balance >= 0)
    );
    CREATE TABLE IF NOT EXISTS inbox (order_id TEXT PRIMARY KEY);
    """);
builder.Services.AddHostedService(services => new MessageWorker(database,
    builder.Configuration["NatsUrl"] ?? "nats://localhost:4222",
    "market.request", "market.result", Handle,
    services.GetRequiredService<ILogger<MessageWorker>>()));

var app = builder.Build();
app.MapPost("/accounts", (string user_id) =>
{
    if (string.IsNullOrWhiteSpace(user_id))
        return Results.BadRequest();

    var created = database.Write(tx => Execute(tx,
        "INSERT INTO accounts VALUES ($user, 0) ON CONFLICT DO NOTHING", ("$user", user_id)));
    return created == 1
        ? Results.Created($"/accounts?user_id={Uri.EscapeDataString(user_id)}", new { user_id, balance = 0 })
        : Results.Conflict("Account already exists");
});

app.MapGet("/accounts", (string user_id) =>
{
    if (string.IsNullOrWhiteSpace(user_id))
        return Results.BadRequest();

    return database.Read(connection =>
    {
        using var command = Command(connection, "SELECT balance FROM accounts WHERE user_id = $user",
            ("$user", user_id));
        return command.ExecuteScalar() is long balance
            ? Results.Ok(new { user_id, balance })
            : Results.NotFound();
    });
});

app.MapPost("/accounts/deposits", (string user_id, AmountInput input) =>
{
    if (string.IsNullOrWhiteSpace(user_id) || input.Amount <= 0)
        return Results.BadRequest();

    return database.Write(tx =>
    {
        using var command = Command(tx.Connection!, """
            UPDATE accounts SET balance = balance + $amount
            WHERE user_id = $user AND balance <= $limit
            RETURNING balance
            """, ("$user", user_id), ("$amount", input.Amount), ("$limit", long.MaxValue - input.Amount));
        command.Transaction = tx;
        if (command.ExecuteScalar() is long balance)
            return Results.Ok(new { user_id, balance });

        using var exists = Command(tx.Connection!, "SELECT 1 FROM accounts WHERE user_id = $user",
            ("$user", user_id));
        exists.Transaction = tx;
        return exists.ExecuteScalar() == null ? Results.NotFound() : Results.Conflict("Balance overflow");
    });
});
app.Run();

void Handle(byte[] data)
{
    var request = JsonSerializer.Deserialize<PaymentRequest>(data)!;
    database.Write(tx =>
    {
        var inserted = Execute(tx, "INSERT INTO inbox VALUES ($id) ON CONFLICT DO NOTHING",
            ("$id", request.OrderId.ToString()));
        if (inserted == 0)
            return false;

        var paid = Execute(tx, """
            UPDATE accounts SET balance = balance - $amount
            WHERE user_id = $user AND balance >= $amount AND $amount > 0
            """, ("$user", request.UserId), ("$amount", request.Amount)) == 1;
        Enqueue(tx, request.OrderId, new PaymentResult(request.OrderId, paid ? "PAID" : "CANCELLED"));
        return true;
    });
}

record AmountInput(long Amount);
