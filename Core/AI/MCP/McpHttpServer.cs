using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Revbro.Core.AI.MCP;

public static class McpHttpServer
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static WebApplication? _application;
    private static string? _endpoint;

    public static async Task<string> StartAsync()
    {
        if (_endpoint is not null) return _endpoint;
        await Gate.WaitAsync();
        
        try
        {
            if (_endpoint is not null) return _endpoint;
            
            var port = Environment.GetEnvironmentVariable("REVBRO_MCP_PORT") ?? "49375";
            var builder = WebApplication.CreateBuilder();
            
            builder.WebHost.UseUrls($"http://127.0.0.1:{port}");
            builder.Logging.ClearProviders();
            builder.Services.AddMcpServer()
                .WithHttpTransport()
                .WithTools<RevbroTools>();
            
            _application = builder.Build();
            _application.MapMcp("/mcp");
            
            await _application.StartAsync();
            
            _endpoint = $"http://127.0.0.1:{port}/mcp";
            return _endpoint;
        }
        finally
        {
            Gate.Release();
        }
    }
}
