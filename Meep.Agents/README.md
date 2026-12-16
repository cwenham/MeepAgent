# Meep.Agents

`Prompt` sends a message's text to a model and emits its answer as a `ModelReply`. The provider, model and key stay in machine settings and the vault, never in a pipeline.

```
#plugin nuget:Meep.Agents 0.1.0

Listen "https://0.0.0.0:8080/ask/"
    Prompt "Answer this briefly: {msg.Text}" connection="deepseek"
        Send text="{msg}"
```

## Settings

`~/.meep/settings/Meep.Agents.json` names connections. A connection is an OpenAI-compatible endpoint (`format: "openai"`) or Anthropic's Messages API (`format: "anthropic"`).

```json
{
  "default": "deepseek",
  "connections": {
    "deepseek": {
      "format": "openai",
      "baseUrl": "https://api.deepseek.com",
      "model": "deepseek-flash",
      "secret": "deepseek"
    },
    "claude": {
      "format": "anthropic",
      "baseUrl": "https://api.anthropic.com",
      "model": "claude-sonnet-4-5",
      "secret": "claude-key"
    },
    "ollama": {
      "format": "openai",
      "baseUrl": "http://127.0.0.1:11434/v1",
      "model": "llama3.2",
      "auth": "none"
    }
  }
}
```

The key is a secret in the vault, named by `secret`. Only the connection names it, never the pipeline, so a pipeline can't send one connection's key to another's endpoint; use another connection for another key. `auth` is `bearer` (the OpenAI default), `x-api-key` (the Anthropic default), `api-key` (Azure) or `none`. `secret` may be `env:NAME` for CI, but not one of Meep's own `MEEP_` variables. Endpoints must be `https://`, except `http://` on loopback. `headers` adds a gateway's headers, and a value of `secret:name` comes from the vault.

```bash
meep secrets init                 # once
meep secrets set deepseek         # asks with echo off
meep secrets allow deepseek --pipeline newsletter
```

## Parameters

| Parameter | Default | What it does |
|---|---|---|
| `prompt` | required, positional | What to ask, as a template: `"{msg.Text}"`. |
| `connection` | `default` | A named connection; never an endpoint. |
| `model` | the connection's | Overrides the model. |
| `system` | none | A system prompt, as a template. |
| `max-tokens` | the provider's | The answer's limit. |
| `temperature` | the provider's | 0 to 2. |
| `timeout` | `2m` | The whole answer. |
| `first-token-timeout` | `30s` | How long before the model must say something. |
| `deltas` | `false` | Emit a `ModelDelta` for each piece as well as the `ModelReply`. |

`ModelReply` has `Text`, `Model`, `Provider`, `FinishReason` and `Usage` (`Input`, `Output`, `CachedInput`). It implements `IHasText`, so `{msg}` and `Send text="{msg}"` work. The prompt and the answer are `[Untrusted]`: a model can't choose a file or an endpoint with the pipeline's permissions just because it read a web page. `Prompt` itself takes untrusted messages, such as a page `Fetch` read or a call to `Serve.MCP`: the connection names the endpoint and key in full, so such a message can start a request but can't choose where it goes or which key it carries. The pipeline must hold `meep.network.send` for the endpoint and `meep.secrets.read` for the key, and the key's allow-list must name the pipeline (`meep secrets allow deepseek --pipeline newsletter`, with `--by <key>` for one signed by someone else) or `plugin:Meep.Agents`, which matches only a copy of the plugin signed by a key you trust. A key it can't read is an error for that message, not a fault that restarts `Prompt`.

`ModelToolCall` is defined for the tool loop that comes next; `Prompt` doesn't emit it yet.

## Serve.MCP

`Serve.MCP` makes a pipeline an MCP server. It binds a loopback address, advertises tools from a JSON file, and turns each `tools/call` into an `McpCall` that the pipeline answers with the ordinary `Send`.

```json
[
  {
    "name": "lights.on",
    "title": "Turn the lights on",
    "description": "Turns on the lights in one room.",
    "inputSchema": {
      "type": "object",
      "properties": { "room": { "type": "string" } },
      "required": ["room"]
    }
  }
]
```

```
Serve.MCP "http://127.0.0.1:7301/mcp/" tools="/home/you/meep/tools/lights.json" token="meep.mcp"
    Where msg.Name == "lights.on"
        Send text="turned on {msg.room}"
```

`token=` is required: loopback isn't authentication, since any process on the machine can reach the port. `token="none"` serves without one, on purpose, and the loader warns that anything on this machine can call the tools.

`msg.Name` is the tool and `msg.room` is an argument. `Send status=403` answers with an MCP result whose `isError` is true; a call nothing answers becomes a JSON-RPC `-32000` error when it leaves the pipeline.

| Parameter | Default | What it does |
|---|---|---|
| `url` | required, positional | A loopback `http://` address; the path ends in `/`. |
| `tools` | required | An absolute file path, a path under `root=`, or `json:` with the array inline. |
| `root` | none | An absolute folder for a relative `tools=` path. |
| `token` | required | A vault secret a client must present as a bearer token, or `"none"` for no token, which the loader warns about. |
| `timeout` | `30s` | How long a call waits for the pipeline's answer. |
| `max-in-flight` | `32` | Calls accepted at once; more get 429. |
| `max-request-bytes` | `1 MiB` | The largest request accepted. |
| `name` | `Meep` | The server name MCP clients see. |

It speaks `initialize` (echoing the client's older protocol version), the 2026-07-28 `server/discover` probe, `ping`, `tools/list` and `tools/call`. It refuses a foreign `Host` header and any browser `Origin`, and it binds loopback `http://` only in v1: put a TLS reverse proxy in front for remote clients. The official `ModelContextProtocol.Core` client is used in the tests. Tool arguments are untrusted; a path or endpoint a tool needs must be written in the pipeline or vouched for by `Verify`.

While it runs, it announces the endpoint with `context.Listening(address, new ListeningService("mcp", token))`. The daemon reports that in `GET /mcp`, with the vault secret's name and never its value, so `meep-mcp pipelines` can discover it. The runtime keeps the token's name only because `Serve.MCP` read that secret first: a module can't announce a token it couldn't read, so the gateway never sends one pipeline's token to another.

## Limits

- One message at a time, in pipeline order, as every Meep module is. Use `Distribute` or several pipelines for concurrency.
- The secret lease stays open while the answer streams, because the request's headers hold the key. Don't reuse a lease or put `lease.Text` in a field.
- Prompt text and answers in a `Record` are recorded. A secret is not, because it never enters a message.
- No tool loop yet: `tools=` and `max-steps=` are not implemented. `meep-mcp` and the gateway are built; the tool loop follows.
