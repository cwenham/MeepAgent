# Meep.Agents

The Agents plugin for Meep and its provider core. `Prompt` puts a message to a model and returns its answer; `Serve.MCP` makes a pipeline an MCP server whose tools are answered by the pipeline's ordinary `Send`.

The plugin is built beside a checkout of the Meep engine. The projects reference `../Meep2/src/Meep2.SDK/Meep2.SDK.csproj`, because the SDK isn't published as a package yet. Keep the two directories side by side:

```
Projects/
  Meep2/       the engine
  MeepAgent/   this repository
```

## Layout

- `Meep.Agents` — the assembly Meep loads: `Prompt`, `Serve.MCP`, and the public message types.
- `Meep.Agents.Core` — settings, the OpenAI-compatible and Anthropic wire formats, and SSE. BCL only.
- `tests/Meep.Agents.Tests` — the provider and end-to-end pipeline tests, including the official MCP client.

## Build and test

```bash
dotnet build MeepAgent.slnx -m:1
dotnet run --project tests/Meep.Agents.Tests -- --progress off
```

The plugin's package is documented in [Meep.Agents/README.md](Meep.Agents/README.md).
