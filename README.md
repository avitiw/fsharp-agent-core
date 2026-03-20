# fsharp-agent-core

A provider-agnostic LLM agent core written in F#. Point it at any supported model, give it a prompt, and it will reason, call tools, and loop until it has an answer.

---

## What it does

The agent is built around three pieces:

- **Loop** — sends a message to the model, checks whether it wants to call a tool or is done, and recurses until it produces a final answer (or hits the turn limit)
- **Memory** — keeps the full conversation history as an immutable list of messages; automatically prunes old messages to stay within the model's context window
- **Tools** — the model can call any of these during a conversation:
  - `web_search` — searches DuckDuckGo (falls back to Wikipedia); no API key required
  - `read_file` — reads a file from the local filesystem
  - `write_file` — writes content to a file
  - `calculator` — evaluates a mathematical expression (`2 + 3 * 4`, `(10^2) / 5`, etc.)

---

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- At least one configured provider (see below)

---

## Build

```bash
dotnet build src/AgentCore.fsproj
```

---

## Test

```bash
dotnet test
```

---

## Run

```bash
# One-shot prompt
dotnet run --project src/AgentCore.fsproj -- chat "What is the capital of France?"

# Interactive REPL (type /exit to quit)
dotnet run --project src/AgentCore.fsproj -- chat

# Override provider and model
dotnet run --project src/AgentCore.fsproj -- chat -p ollama-local -m "qwen3:8b" "Explain monads"

# With a system prompt
dotnet run --project src/AgentCore.fsproj -- chat --system "You are a concise assistant." "Summarise quantum computing"

# Disable tools
dotnet run --project src/AgentCore.fsproj -- chat --no-tools "Hello"

# List all configured providers
dotnet run --project src/AgentCore.fsproj -- providers

# List models available on a local Ollama instance
dotnet run --project src/AgentCore.fsproj -- models -p ollama-local
```

Or run the compiled binary directly after `dotnet build`:

```bash
./src/bin/Debug/net10.0/AgentCore chat "Hello"
```

---

## CLI flags

| Flag | Description |
|---|---|
| `--provider` / `-p` | Override the active provider by name |
| `--model` / `-m` | Override the model for the selected provider |
| `--system` | Set a system prompt |
| `--no-tools` | Disable all tools for this session |
| `--providers-file` | Path to `providers.json` (default: `./providers.json`) |

---

## Configuration

Configuration lives in two files:

| File | Contains | Committed to VCS? |
|---|---|---|
| `providers.json` | Provider names, types, URLs, default models | Yes — no secrets |
| `.env` | API keys and other secrets | No — gitignored |

Copy the example env file and fill in the keys you need:

```bash
cp .env.example .env
```

### providers.json structure

```json
{
  "providers": [
    { ... },
    { ... }
  ],
  "activeProvider": "name-of-default-provider"
}
```

`activeProvider` is the provider used when no `-p` flag is given.

---

## Supported Providers

### Anthropic

Calls the Anthropic Messages API. Supports native tool use.

```json
{
  "name": "anthropic",
  "type": "Anthropic",
  "apiKey": "${ANTHROPIC_API_KEY}",
  "defaultModel": "claude-haiku-4-5"
}
```

**Environment variable:**

```bash
# .env
ANTHROPIC_API_KEY=sk-ant-...
```

**Models:** `claude-opus-4-6`, `claude-sonnet-4-6`, `claude-haiku-4-5`

---

### Ollama (local)

Calls a local Ollama instance via the OpenAI-compatible `/v1/chat/completions` endpoint. No API key required.

```json
{
  "name": "ollama-local",
  "type": "Ollama",
  "baseUrl": "http://localhost:11434",
  "defaultModel": "qwen3:8b"
}
```

No environment variables needed. `baseUrl` defaults to `http://localhost:11434` if omitted.

**Installing Ollama:** https://ollama.com
**Pulling a model:**

```bash
ollama pull qwen3:8b
ollama pull llama3.1:8b
```

Tool calling works on models that support it (`qwen3`, `llama3.1`, `mistral-nemo`). Small models (under ~4B) may not support it reliably — use `--no-tools` with those.

---

### OpenAI-Compatible (Groq, Together, etc.)

Any provider that implements the OpenAI `/v1/chat/completions` API.

```json
{
  "name": "groq",
  "type": "OpenAICompatible",
  "baseUrl": "https://api.groq.com/openai",
  "apiKey": "${GROQ_API_KEY}",
  "defaultModel": "llama-3.3-70b-versatile"
}
```

**Environment variable:**

```bash
# .env
GROQ_API_KEY=gsk_...
```

The same schema works for Together AI, Fireworks, LM Studio, and any other OpenAI-compatible endpoint — just change `baseUrl`, `apiKey` placeholder, and `defaultModel`.

---

## Full providers.json example

```json
{
  "providers": [
    {
      "name": "anthropic",
      "type": "Anthropic",
      "apiKey": "${ANTHROPIC_API_KEY}",
      "defaultModel": "claude-haiku-4-5"
    },
    {
      "name": "ollama-local",
      "type": "Ollama",
      "baseUrl": "http://localhost:11434",
      "defaultModel": "qwen3:8b"
    },
    {
      "name": "groq",
      "type": "OpenAICompatible",
      "baseUrl": "https://api.groq.com/openai",
      "apiKey": "${GROQ_API_KEY}",
      "defaultModel": "llama-3.3-70b-versatile"
    }
  ],
  "activeProvider": "ollama-local"
}
```

---

## Architecture overview

See [DESIGN.md](DESIGN.md) for diagrams and design rationale.
