using System.Text.Json;
using VyshMarket.Messaging;
using static VyshMarket.Messaging.Database;

var builder = WebApplication.CreateBuilder(args);
var database = new Database(builder.Configuration["DataDirectory"] ?? "data/orders", """
    CREATE TABLE IF NOT EXISTS orders (
        id TEXT PRIMARY KEY, user_id TEXT NOT NULL, amount INTEGER NOT NULL, status TEXT NOT NULL
    );
    CREATE INDEX IF NOT EXISTS orders_by_user ON orders(user_id);
    """);
builder.Services.AddHostedService(services => new MessageWorker(database,
    builder.Configuration["NatsUrl"] ?? "nats://localhost:4222",
    "market.result", "market.request", Handle,
    services.GetRequiredService<ILogger<MessageWorker>>()));

var app = builder.Build();
app.MapPost("/orders", (string user_id, AmountInput input) =>
{
    if (string.IsNullOrWhiteSpace(user_id) || input.Amount <= 0)
        return Results.BadRequest();

    var order = new Order(Guid.NewGuid(), input.Amount, "NEW");
    database.Write(tx =>
    {
        Execute(tx, "INSERT INTO orders VALUES ($id, $user, $amount, $status)",
            ("$id", order.Id.ToString()), ("$user", user_id), ("$amount", order.Amount), ("$status", order.Status));
        Enqueue(tx, order.Id, new PaymentRequest(order.Id, user_id, order.Amount));
        return order;
    });
    return Results.Accepted($"/orders/{order.Id}?user_id={Uri.EscapeDataString(user_id)}", order);
});

app.MapGet("/orders", (string user_id) => string.IsNullOrWhiteSpace(user_id)
    ? Results.BadRequest()
    : Results.Ok(FindOrders(user_id, null)));

app.MapGet("/orders/{id:guid}", (string user_id, Guid id) =>
{
    if (string.IsNullOrWhiteSpace(user_id))
        return Results.BadRequest();

    var order = FindOrders(user_id, id).SingleOrDefault();
    return order is null ? Results.NotFound() : Results.Ok(order);
});

List<Order> FindOrders(string userId, Guid? id) => database.Read(connection =>
{
    using var command = Command(connection, """
        SELECT id, amount, status FROM orders
        WHERE user_id = $user AND ($id IS NULL OR id = $id)
        ORDER BY rowid DESC
        """, ("$user", userId), ("$id", (object?)id?.ToString() ?? DBNull.Value));
    using var reader = command.ExecuteReader();
    var orders = new List<Order>();
    while (reader.Read())
        orders.Add(new Order(reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2)));
    return orders;
});
app.Run();

void Handle(byte[] data)
{
    var result = JsonSerializer.Deserialize<PaymentResult>(data)!;
    database.Write(tx => Execute(tx, """
        UPDATE orders SET status = $status WHERE id = $id AND status = 'NEW'
        """, ("$status", result.Status), ("$id", result.OrderId.ToString())));
}

record AmountInput(long Amount);
record Order(Guid Id, long Amount, string Status);
