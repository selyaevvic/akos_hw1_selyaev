using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NATS.Client;
using NATS.Client.JetStream;

namespace VyshMarket.Messaging;

public sealed class MessageWorker(Database database, string url, string incoming,
    string outgoing, Action<byte[]> handle, ILogger<MessageWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var connection = new ConnectionFactory().CreateConnection(url);
                var management = connection.CreateJetStreamManagementContext();
                management.AddStream(StreamConfiguration.Builder()
                    .WithName("MARKET")
                    .WithSubjects("market.request", "market.result")
                    .WithStorageType(StorageType.File)
                    .WithRetentionPolicy(RetentionPolicy.WorkQueue)
                    .Build());

                var stream = connection.CreateJetStreamContext();
                var options = PullSubscribeOptions.Builder()
                    .WithStream("MARKET")
                    .WithDurable(incoming == "market.request" ? "payments" : "orders")
                    .Build();
                using var subscription = stream.PullSubscribe(incoming, options);
                while (!stoppingToken.IsCancellationRequested)
                {
                    foreach (var (id, payload) in database.Pending())
                    {
                        stream.Publish(outgoing, Encoding.UTF8.GetBytes(payload));
                        database.Confirm(id);
                    }

                    foreach (var message in subscription.Fetch(1, 250))
                    {
                        handle(message.Data);
                        message.Ack();
                    }
                }
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Message processing interrupted. Retrying in one second.");
                await Task.Delay(1000, stoppingToken);
            }
        }
    }
}
