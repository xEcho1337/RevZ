# Revbro

The modern decompiler for Gen Z. Only supports x86_64.

# License

Revbro is licensed under the Apache 2.0 license.

## LLM providers

Provider configuration is independent from the chat orchestration layer. OpenCode
is available by default; OpenAI, Anthropic, DeepSeek, Google and Mistral are added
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
