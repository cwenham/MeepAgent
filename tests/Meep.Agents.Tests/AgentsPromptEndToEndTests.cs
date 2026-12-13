using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Meep.Agents;
using Meep2.Meeplang.Loading;
using Meep2.Modules;
using Meep2.Runtime;
using Meep2.Secrets;
using Meep2.SDK.Messages;
using Meep2.SDK.Security;
using Meep2.SDK.Secrets;
using Meep.Agents.Tests.Support;

namespace Meep.Agents.Tests;

/// <summary>
/// Prompt, end to end: settings, the vault, the endpoint check, the streamed answer and the message a pipeline gets.
/// The provider is a local listener, so the wire is real but nothing leaves the machine.
/// </summary>
public class AgentsPromptEndToEndTests
{
    private const string Answer =
        "data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}\n\n" +
        "data: {\"choices\":[{\"delta\":{\"content\":\"lo\"},\"finish_reason\":\"stop\"}]}\n\n" +
        "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":3,\"completion_tokens\":2}}\n\n" +
        "data: [DONE]\n\n";

    [Test]
    public async Task A_pipeline_asks_a_model_and_emits_its_answer()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port);
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=1
                Prompt "Say hello" connection="test"
                    Sink
            """);

        var reply = run.Single<ModelReply>();
        await Assert.That(reply.Text).IsEqualTo("Hello");
        await Assert.That(reply.Model).IsEqualTo("fake");
        await Assert.That(reply.Provider).IsEqualTo("openai");
        await Assert.That(reply.FinishReason).IsEqualTo("stop");
        await Assert.That(reply.Usage.Input).IsEqualTo(3);
        await Assert.That(reply.Usage.Output).IsEqualTo(2);
        await Assert.That(provider.Authorizations.Single()).IsEqualTo("Bearer sk-test");
        await Assert.That(provider.Bodies.Single()).Contains("\"content\":\"Say hello\"");
    }

    [Test]
    public async Task Text_from_outside_can_ask_the_connection_the_settings_name()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port);
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        // @trust=none: what Interval makes is trusted with nothing, as a page Fetch read or a Serve.MCP call would be.
        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=1 @trust=none
                Prompt "Say hello" connection="test"
                    Sink
            """);

        await Assert.That(run.Errors).IsEmpty();
        await Assert.That(run.Single<ModelReply>().Text).IsEqualTo("Hello");
        await Assert.That(provider.Authorizations.Single()).IsEqualTo("Bearer sk-test");
    }

    [Test]
    public async Task A_key_the_pipeline_may_not_use_is_refused_for_each_message_and_nothing_is_sent()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port);
        await using var secrets = await VaultAsync(folder, "pipeline:other");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=3
                Prompt "Say hello" connection="test"
                    Sink
            """);

        await Assert.That(run.Errors.Count).IsEqualTo(3);
        await Assert.That(run.Errors.All(error => error is PermissionDenied)).IsTrue();
        await Assert.That(run.Errors[0].Error).Contains("isn't allowed for the pipeline \"agents\"");
        await Assert.That(provider.Bodies).IsEmpty();
    }

    [Test]
    public async Task A_missing_key_is_an_error_for_each_message_not_a_fault()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port, secret: "absent");
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=3
                Prompt "Say hello" connection="test"
                    Sink
            """);

        await Assert.That(run.Errors.Count).IsEqualTo(3);
        await Assert.That(run.Errors.All(error => error.Exception is SecretUnavailableException)).IsTrue();
        await Assert.That(run.Errors[0].Error).Contains("There's no secret called \"absent\"");
        await Assert.That(run.Notices).IsEmpty();
    }

    [Test]
    public async Task An_answer_that_isnt_json_is_an_error_not_a_fault()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start("data: {\"choices\":[{\"delta\n\n");
        await WriteSettingsAsync(folder, provider.Port);
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=1
                Prompt "Say hello" connection="test"
                    Sink
            """);

        var error = run.Errors.Single();
        await Assert.That(error.Error).Contains("isn't JSON");
        await Assert.That(error.Exception).IsNull();
    }

    [Test]
    public async Task A_connection_cant_send_one_of_meeps_own_variables_as_its_key()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port, secret: "env:MEEP_VAULT_PASSPHRASE");
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=1
                Prompt "Say hello" connection="test"
                    Sink
            """);

        await Assert.That(run.Errors.Single().Error).Contains("one of Meep's own variables");
        await Assert.That(provider.Bodies).IsEmpty();
    }

    [Test]
    public async Task A_pipeline_cant_name_the_key_itself()
    {
        using var folder = new TemporaryFolder();
        await using var provider = FakeProvider.Start(Answer);
        await WriteSettingsAsync(folder, provider.Port);
        await using var secrets = await VaultAsync(folder, "pipeline:agents");

        var run = await RunAsync(folder, secrets, """
            Interval 1ms count=1
                Prompt "Say hello" connection="test" secret="other-key"
                    Sink
            """, load: false);

        await Assert.That(run.Diagnostics).Contains("secret");
    }

    private static async Task WriteSettingsAsync(TemporaryFolder folder, int port, string secret = "test-key")
    {
        var path = Path.Combine(folder.Path, "settings", "Meep.Agents.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, $$"""
            {
              "default": "test",
              "connections": {
                "test": {
                  "format": "openai",
                  "baseUrl": "http://127.0.0.1:{{port}}",
                  "model": "fake",
                  "secret": "{{secret}}",
                  "auth": "bearer"
                }
              }
            }
            """);
    }

    private static async Task<SecretStoreProvider> VaultAsync(TemporaryFolder folder, params string[] allow)
    {
        var vault = new SecretStoreOptions
        {
            Home = folder.Path,
            Wrapper = SecretWrapper.Passphrase,
            Passphrase = _ => ValueTask.FromResult("correct horse battery staple"),
            Iterations = 1_000,
        };
        await using (var store = await SecretStore.CreateAsync(vault))
            await store.SetAsync(new SecretName("test-key"), Encoding.UTF8.GetBytes("sk-test"), new SecretMetadata { Allow = allow });
        return new SecretStoreProvider(vault);
    }

    private static async Task<Run> RunAsync(TemporaryFolder folder, SecretStoreProvider secrets, string text, bool load = true)
    {
        var received = new ConcurrentQueue<(string Module, Message Message)>();
        var unhandled = new ConcurrentQueue<ErrorMessage>();
        var notices = new ConcurrentQueue<string>();
        var registry = new ModuleRegistry()
            .AddAssembly(CoreModules.Assembly)
            .Add("Sink", () => new TestSink(received))
            .AddPlugin("Agents", typeof(Prompt).Assembly);
        var options = new PipelineOptions
        {
            Credential = PipelineCredential.Owner("a test built it"),
            MeepFolder = folder.Path,
            SecretStore = secrets.For,
            UnhandledError = unhandled.Enqueue,
            Notice = notices.Enqueue,
        };
        var result = new PipelineLoader(registry).Load(Script.Parse(text, "agents.meep"), options);
        var diagnostics = string.Join("\n", result.Diagnostics);
        if (!load)
            return new Run([], [], [], diagnostics);
        if (result.Pipeline is null)
            throw new InvalidOperationException(diagnostics);
        await using (var pipeline = result.Pipeline)
            await Wait.For(pipeline.RunAsync());
        var messages = received.Select(r => r.Message).ToList();
        return new Run(messages, [.. messages.OfType<ErrorMessage>(), .. unhandled], [.. notices], diagnostics);
    }

    private sealed record Run(IReadOnlyList<Message> Messages, IReadOnlyList<ErrorMessage> Errors, IReadOnlyList<string> Notices, string Diagnostics)
    {
        public T Single<T>() => Messages.OfType<T>().SingleOrDefault()
            ?? throw new InvalidOperationException($"The pipeline didn't emit one {typeof(T).Name}. It emitted {string.Join(", ", Messages.Select(m => m.GetType().Name))}. Errors: {string.Join(" | ", Errors.Select(e => e.Error))}");
    }

    /// <summary>A model endpoint on loopback that answers every request with the same stream.</summary>
    private sealed class FakeProvider : IAsyncDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Task _serving;

        private FakeProvider(string answer)
        {
            Port = FreePort();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _serving = Task.Run(() => ServeAsync(answer));
        }

        public int Port { get; }

        public ConcurrentQueue<string?> Authorizations { get; } = new();

        public ConcurrentQueue<string> Bodies { get; } = new();

        public static FakeProvider Start(string answer) => new(answer);

        private async Task ServeAsync(string answer)
        {
            while (_listener.IsListening)
            {
                HttpListenerContext request;
                try
                {
                    request = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }
                Authorizations.Enqueue(request.Request.Headers["Authorization"]);
                using (var reader = new StreamReader(request.Request.InputStream, Encoding.UTF8))
                    Bodies.Enqueue(await reader.ReadToEndAsync());
                request.Response.StatusCode = 200;
                request.Response.ContentType = "text/event-stream";
                request.Response.SendChunked = true;
                await using (var writer = new StreamWriter(request.Response.OutputStream, new UTF8Encoding(false)))
                {
                    await writer.WriteAsync(answer);
                    await writer.FlushAsync();
                }
                request.Response.Close();
            }
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();
            _listener.Close();
            await _serving;
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }
}
