using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using System.Text;
using Meep2.Meeplang.Parsing;
using Meep2.Meeplang.Syntax;
using Meep2.SDK.Messages;
using Meep2.SDK.Modules;

namespace Meep.Agents.Tests.Support;

/// <summary>Parses Meeplang text for the plugin's tests.</summary>
public static class Script
{
    public static PipelineSyntax Parse(string text, string path = "test.meep") => MeeplangParser.Parse(new SourceFile(path, text));

    public static string Diagnostics(PipelineSyntax syntax) => string.Join("\n", syntax.Diagnostics);
}

/// <summary>Records every message it receives, labelled with the receiving module's name or verb.</summary>
public sealed class TestSink(ConcurrentQueue<(string Module, Message Message)> received) : AInflection<Message>
{
    protected override ValueTask HandleAsync(Message message, ModuleContext context, CancellationToken cancellationToken)
    {
        received.Enqueue((context.Module.Name ?? context.Module.Verb, message));
        return ValueTask.CompletedTask;
    }
}

/// <summary>A small HTTP server on a free local port, for tests that need a peer.</summary>
public sealed class TestServer : IAsyncDisposable
{
    private readonly HttpListener _listener = new();

    public TestServer(Func<HttpListenerContext, Task> handle)
    {
        Url = $"http://127.0.0.1:{FreePort()}";
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync(handle);
    }

    public string Url { get; }

    public ValueTask DisposeAsync()
    {
        // Close alone: Stop then Close removes the listener twice, and .NET's managed HttpListener binds the port
        // again to remove it the second time, which fails if another test has just taken that port.
        _listener.Close();
        return ValueTask.CompletedTask;
    }

    public static async Task Reply(HttpListenerContext context, int status, string body, string contentType = "application/json")
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = contentType;
        var bytes = Encoding.UTF8.GetBytes(body);
        context.Response.ContentLength64 = bytes.Length;
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    private async Task ServeAsync(Func<HttpListenerContext, Task> handle)
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
            {
                return;
            }
            _ = Task.Run(async () =>
            {
                try
                {
                    await handle(context);
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or IOException)
                {
                    // The client went away, as a timeout test means it to.
                }
            });
        }
    }

    public static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }
}
