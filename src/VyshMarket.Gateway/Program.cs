using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
var routes = new[]
{
    new RouteConfig { RouteId = "accounts", ClusterId = "payments", Match = new() { Path = "/accounts/{**rest}" } },
    new RouteConfig { RouteId = "orders", ClusterId = "orders", Match = new() { Path = "/orders/{**rest}" } }
};
var clusters = new[] { Cluster("payments", 5091), Cluster("orders", 5092) };
builder.Services.AddReverseProxy().LoadFromMemory(routes, clusters);
var app = builder.Build();
app.MapReverseProxy();
app.Run();

ClusterConfig Cluster(string name, int port) => new()
{
    ClusterId = name,
    Destinations = new Dictionary<string, DestinationConfig>
    {
        [name] = new() { Address = builder.Configuration[$"Services:{name}"] ?? $"http://localhost:{port}" }
    }
};
