using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace RevZ.Core.AI.MCP;

public static class McpHttpServer
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static WebApplication? _application;
    private static string? _endpoint;

    public static async Task<string> StartAsync(Action requestShutdown)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        
        try
        {
            if (_endpoint is not null) return _endpoint;
            
            var port = Environment.GetEnvironmentVariable("REVBRO_MCP_PORT") ?? "49375";
            var builder = WebApplication.CreateBuilder();
            
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            builder.Logging.ClearProviders();
            builder.Services.AddMcpServer()
                .WithHttpTransport()
                .WithTools<RevZTools>();
            
            var application = builder.Build();
            application.MapMcp("/mcp");
            // ConsoleLifetime handles SIGTERM/Ctrl+C. Forward its stop request to
            // the desktop lifetime so the UI loop exits on the first IDE Stop.
            application.Lifetime.ApplicationStopping.Register(requestShutdown);

            try
            {
                await application.StartAsync().ConfigureAwait(false);
            }
            catch
            {
                await application.DisposeAsync().ConfigureAwait(false);
                throw;
            }

            _application = application;
            
            _endpoint = $"http://127.0.0.1:{port}/mcp";
            return _endpoint;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task StopAsync()
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var application = _application;
            _application = null;
            _endpoint = null;
            if (application is null) return;

            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await application.StopAsync(timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                await application.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            Gate.Release();
        }
    }
}
