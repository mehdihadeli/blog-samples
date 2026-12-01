using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace AgentGateway.Samples.Tests;

/// <summary>
/// Minimal MCP client used by the integration tests. Tool discovery is cached
/// per caller because the gateway rate-limits repeated <c>tools/list</c> calls
/// and several tests need the same answer.
/// </summary>
public static class McpToolClient
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<string>> ToolCache = new();

    public static async Task<IReadOnlyList<string>> ListToolsAsync(
        GatewaySettings settings,
        string cacheKey,
        string bearerToken,
        CancellationToken cancellationToken = default
    )
    {
        if (ToolCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        using var loggerFactory = LoggerFactory.Create(builder =>
            builder.SetMinimumLevel(LogLevel.Warning)
        );
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(settings.Gateway.McpUrl),
                AdditionalHeaders = new Dictionary<string, string>
                {
                    ["Authorization"] = $"Bearer {bearerToken}",
                },
            },
            loggerFactory
        );

        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var mcpClient = await McpClient.CreateAsync(
                    transport,
                    new McpClientOptions
                    {
                        ClientInfo = new Implementation { Name = "gateway-tests", Version = "1.0" },
                    },
                    loggerFactory
                );
                var names = (await mcpClient.ListToolsAsync())
                    .Select(tool => tool.Name)
                    .ToList();
                ToolCache[cacheKey] = names;
                return names;
            }
            catch (Exception exception)
                when (IsRateLimited(exception) && attempt < 8)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }

    /// <summary>
    /// True when discovery failed because a multiplexed MCP target is not
    /// running, which is an environment problem rather than a policy result.
    /// </summary>
    public static bool IsUpstreamUnavailable(Exception exception)
    {
        var message = exception.ToString();
        return message.Contains("Connection refused", StringComparison.OrdinalIgnoreCase)
            || message.Contains("upstream call failed", StringComparison.OrdinalIgnoreCase)
            || message.Contains("failed to send message", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRateLimited(Exception exception)
    {
        var message = exception.Message;
        return message.Contains("429", StringComparison.Ordinal)
            || message.Contains("rate limit exceeded", StringComparison.OrdinalIgnoreCase);
    }
}
