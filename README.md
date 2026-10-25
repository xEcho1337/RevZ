# Revbro

The modern decompiler for Gen Z. Only supports x86_64.

# License

Revbro is licensed under the Apache 2.0 license.

## LLM providers

Provider configuration is independent from the chat orchestration layer. OpenCode Console
is available by default through its cloud OpenAI-compatible API; OpenAI, Anthropic, DeepSeek, Google and Mistral are added
when their API key or base URL is configured. Any other OpenAI-compatible or
Anthropic endpoint can be added without changing the application code.

For one custom endpoint, set:

```text
REVBRO_LLM_BASE_URL=http://localhost:1234/v1
REVBRO_LLM_PROVIDER_ID=lmstudio
REVBRO_LLM_PROVIDER_NAME=LM Studio
REVBRO_LLM_PROTOCOL=openai-compatible
REVBRO_LLM_API_KEY=
REVBRO_LLM_MODEL=local-model
```

OpenCode Console uses the same credential sources as the OpenCode CLI. Revbro
first reads `~/.local/share/opencode/auth.json` (the `opencode.key` entry), then
the active OAuth credential from `opencode.db`, and finally environment variables.

For a manual setup, use an API key created in the OpenCode Console:

```text
OPENCODE_API_KEY=oc_sk_...
# Optional: OAuth access token used by the official OpenCode client.
# When set, this takes precedence over OPENCODE_API_KEY.
OPENCODE_AUTH_TOKEN=st_...
OPENCODE_MODEL=<model returned by the Console /v1/models endpoint>
# Optional; defaults to the current OpenCode CLI wire marker.
OPENCODE_CLIENT_VERSION=2.1.3
```

The default endpoint is `https://opencode.ai/inference/v1`. Revbro uses the
provider-specific `/inference/openai/v1` route only for chat completions. Set `OPENCODE_BASE_URL`
only when using another compatible gateway.

To use the same v2 server path as the OpenCode TUI (recommended when Console
free models are selected), point Revbro at the running service:

```text
OPENCODE_SERVER_URL=http://127.0.0.1:49374/api
OPENCODE_MODEL=beam-free
```

The server password is read from `OPENCODE_PASSWORD` or OpenCode's
`~/.config/opencode/service.json`; the service URL can be obtained with
`opencode service status`.

When a binary is loaded, Revbro registers its local MCP server with the
running OpenCode service. The server exposes decompilation, assembly,
function listing, and rename tools. It is launched using the same Revbro
executable with `--mcp --binary <path>` and communicates over stdio.

For multiple providers, use `REVBRO_LLM_PROVIDERS` or point
`REVBRO_LLM_PROVIDERS_FILE` at a JSON file:

```json
[
  {
    "id": "ollama",
    "name": "Ollama",
    "baseUrl": "http://localhost:11434/v1",
    "protocol": "openai-compatible",
    "defaultModel": "llama3.2",
    "apiKeyEnv": "OLLAMA_API_KEY"
  },
  {
    "id": "my-anthropic-gateway",
    "name": "Internal Claude gateway",
    "baseUrl": "https://llm.example.test/v1",
    "protocol": "anthropic",
    "apiKeyEnv": "INTERNAL_LLM_API_KEY",
    "headers": { "x-tenant": "reverse-engineering" }
  }
]
```

The provider catalog and `ILlmProviderAdapter` are deliberately separate from
`LlmClient`. This leaves room for the MCP-oriented agent layer to select a model
and expose tools such as `list_functions`, `decompile_function`, `rename_var` and
`rename_func` without coupling those tools to a specific vendor API.
