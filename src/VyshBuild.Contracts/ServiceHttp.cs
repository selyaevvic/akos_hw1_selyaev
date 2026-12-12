using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace VyshBuild.Contracts;

public static class ServiceHttp
{
    public static void AddDependency(this IServiceCollection services, string name, string address, TimeSpan timeout)
    {
        services.AddHttpClient(name, client =>
        {
            client.BaseAddress = new Uri(address, UriKind.Absolute);
            client.Timeout = timeout;
            client.MaxResponseContentBufferSize = 24 * 1024 * 1024;
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
    }

    public static void UseDependencyErrors(this WebApplication app)
    {
        app.Use(async (context, next) =>
        {
            try
            {
                await next(context);
            }
            catch (DependencyException error) when (!context.Response.HasStarted)
            {
                app.Logger.LogWarning(error, "HTTP dependency {Dependency} failed", error.Dependency);
                var fields = new Dictionary<string, object?> { ["dependency"] = error.Dependency };
                if (error.SubmissionId is { } id)
                {
                    fields["submissionId"] = id;
                    fields["submissionUrl"] = $"/submissions/{id}";
                    if (error.SubmissionSaved)
                        fields["retryUrl"] = $"/submissions/{id}/analysis";
                }

                var title = error.StatusCode == 504
                    ? $"Сервис {error.Dependency} не ответил вовремя."
                    : $"Не удалось получить ответ от сервиса {error.Dependency}.";
                var detail = error.SubmissionSaved
                    ? "Файл и метаданные сохранены. Повторите только анализ по retryUrl."
                    : error.SubmissionId is not null
                        ? "Проверьте submissionUrl перед повторной загрузкой."
                        : null;
                await Results.Problem(statusCode: error.StatusCode, title: title, detail: detail, extensions: fields)
                    .ExecuteAsync(context);
            }
        });
    }
}

public sealed class DependencyException(string dependency, int statusCode, Exception? inner = null)
    : Exception($"{dependency} returned an unusable response.", inner)
{
    public string Dependency { get; } = dependency;
    public int StatusCode { get; } = statusCode;
    public Guid? SubmissionId { get; set; }
    public bool SubmissionSaved { get; set; }
}

public sealed class ServiceClient(IHttpClientFactory factory, string dependency)
{
    public async Task<T?> GetJsonAsync<T>(
        string path, CancellationToken cancellationToken, bool allowMissing = false) where T : class
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await ReadJsonAsync<T>(request, cancellationToken, allowMissing);
    }

    public async Task<T?> ReadJsonAsync<T>(
        HttpRequestMessage request, CancellationToken cancellationToken, bool allowMissing = false) where T : class
    {
        using var response = await SendAsync(request, cancellationToken, allowMissing);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new DependencyException(dependency, 502);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException)
        {
            throw new DependencyException(dependency, 502, error);
        }
    }

    public async Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken, bool allowMissing = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        using var response = await SendAsync(request, cancellationToken, allowMissing);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken, bool allowMissing)
    {
        using var client = factory.CreateClient(dependency);
        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode || (allowMissing && response.StatusCode == HttpStatusCode.NotFound))
                return response;

            var upstreamStatus = response.StatusCode;
            response.Dispose();
            throw new DependencyException(dependency, upstreamStatus == HttpStatusCode.GatewayTimeout ? 504 : 502);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DependencyException(dependency, 504, error);
        }
        catch (HttpRequestException error)
        {
            throw new DependencyException(dependency, 502, error);
        }
    }
}
