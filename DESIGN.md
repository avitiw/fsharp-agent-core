# fsharp-agent-core — Design

This document walks through how the system is structured and why, using diagrams to illustrate key ideas. It is not an exhaustive API reference — it is a guided tour.

---

## Overview

At its core this is a **provider-agnostic LLM agent** built in F#. You give it a prompt, it talks to a language model, and if the model decides it needs to call a tool (search the web, read a file, do a calculation) the agent executes the tool and feeds the result back — looping until the model is done.

The design rests on two pillars:

- **Railway-Oriented Programming (ROP)** — every operation that can fail returns `AsyncResult<'a>` (`Async<Result<'a, AppError>>`). Errors propagate automatically without exceptions or null checks.
- **Provider abstraction** — the agent core never talks to Anthropic, Ollama, or Groq directly. It talks to an `IInferenceProvider` interface. Swapping the backend is a config change.

---

## 1. System at a Glance

Five layers, each with a single responsibility. The arrows show the direction of calls — the CLI wires everything together at startup, then hands off to the Agent.

```mermaid
graph TD
    User((User))

    subgraph CLI
        Commands
    end

    subgraph Agent
        Core
        Memory
        Tools
    end

    subgraph Providers
        IIP[IInferenceProvider]
        Impls[Anthropic / Ollama / OpenAI-compat]
    end

    subgraph Config
        Cfg[providers.json + .env]
    end

    subgraph Infra[Core Infrastructure]
        ROP[AsyncResult / AppError]
    end

    User -->|"chat '...'"| Commands
    Commands -->|run config + prompt| Core
    Commands -->|load at startup| Cfg
    Commands -->|create via factory| IIP

    Core -->|read/write history| Memory
    Core -->|execute tool calls| Tools
    Core -->|Complete request| IIP

    Impls -.->|implements| IIP

    Core -.->|errors flow here| ROP
    Commands -.->|errors flow here| ROP
```

The Config layer is only involved at **startup**. Once the provider is created, the agent loop runs entirely within the Agent and Provider layers.

---

## 2. Starting a Chat — The Startup Path

Before the first word reaches the model, three things must succeed: config loads, the right provider is resolved, and env-var secrets are expanded. Any failure short-circuits on the error rail.

```mermaid
flowchart TD
    A([Start]) --> B["Parse CLI flags\n--provider, --model, --providers-file"]
    B --> C[Load providers.json]
    C --> D{file missing?}
    D -->|yes| E[Error: FileNotFound]
    D -->|no| F[Find active provider by name]
    F --> G{not found?}
    G -->|yes| H[Error: MissingProvider]
    G -->|no| I["Expand env-var placeholders\ne.g. ANTHROPIC_API_KEY → actual key\n\nOnly done for the selected provider.\nOther providers' missing keys are ignored."]
    I --> J{env var unset?}
    J -->|yes| K[Error: UnresolvedEnvVar]
    J -->|no| L[Create IInferenceProvider via ProviderFactory]
    L --> M([Agent ready — begin loop])

    style E fill:#ffcccc,stroke:#cc0000,color:#000000
    style H fill:#ffcccc,stroke:#cc0000,color:#000000
    style K fill:#ffcccc,stroke:#cc0000,color:#000000
    style M fill:#ccffcc,stroke:#00aa00,color:#000000
```

The key insight: env-var resolution is **deferred** to the moment a provider is selected. If you run `--provider ollama-local`, the missing `ANTHROPIC_API_KEY` is never checked.

---

## 3. The Agent Loop

This is the heart of the system. The loop is **tail-recursive** — each turn produces a new immutable `AgentState` and either stops or calls itself again.

```mermaid
stateDiagram-v2
    [*] --> AddMessage : user prompt

    state "Add UserMessage to AgentState" as AddMessage
    state "provider.Complete(InferenceRequest)" as CallProvider
    state "Extract ToolCall list from response" as ToolUse
    state "Dispatch each call, collect ToolResult list" as RunTools
    state "Keep SystemMessages + last N messages" as PruneHistory

    AddMessage   --> CallProvider
    CallProvider --> ToolUse      : StopReason = ToolUse
    CallProvider --> [*]          : EndTurn / MaxTokens / MaxTurns
    ToolUse      --> RunTools
    RunTools     --> PruneHistory
    PruneHistory --> CallProvider : next turn
```

The loop never mutates state. Each step takes an `AgentState` and returns a new one. If anything fails (network error, tool error, parse error), the `AsyncResult` error rail short-circuits the whole chain and the error is displayed to the user.

### What a single turn looks like

```mermaid
sequenceDiagram
    participant A as Agent Core
    participant P as Provider
    participant T as Tools

    A->>P: Complete(InferenceRequest)<br/>model, messages, tool schemas

    alt Model answers directly
        P-->>A: InferenceResponse<br/>StopReason = EndTurn<br/>Content = TextContent "New Delhi is..."
        note right of A: done ✓
    else Model wants a tool
        P-->>A: InferenceResponse<br/>StopReason = ToolUse<br/>Content = ToolCallContent [web_search]
        A->>T: dispatch(web_search, {query: "capital of India"})
        T-->>A: TextResult("[Wikipedia] New Delhi — capital...")
        note right of A: add result to history, loop back
    end
```

---

## 4. Tool Calling in Detail

When the model returns `StopReason = ToolUse`, the agent extracts the tool calls, executes them in sequence, and appends the results to history before the next turn.

```mermaid
sequenceDiagram
    participant Core as Agent Core
    participant D as dispatch()
    participant WS as web_search
    participant DDG as DuckDuckGo
    participant Wiki as Wikipedia

    Core->>D: dispatch({name="web_search", input={query=...}})
    D->>WS: handleWebSearch
    WS->>DDG: GET instant answer API (no key needed)
    DDG-->>WS: JSON response

    alt DDG has an answer
        WS-->>Core: TextResult(answer + abstract)
    else DDG returns nothing
        WS->>Wiki: GET /w/api.php?action=query&list=search<br/>User-Agent header required
        Wiki-->>WS: JSON search snippets
        WS-->>Core: TextResult(up to 3 Wikipedia snippets)
    end
```

Other tools are simpler — `read_file` and `write_file` use `System.IO`, and `calculator` runs a small recursive-descent expression parser with no external dependency.

---

## 5. Provider Abstraction

The agent core only knows about `IInferenceProvider`. It does not know whether it is talking to a cloud API or a local model. The factory reads `providers.json` and hands back the right implementation.

```mermaid
classDiagram
    class IInferenceProvider {
        <<interface>>
        +ToolSupport : Native | Emulated | NoTools
        +Complete(req) AsyncResult~InferenceResponse~
    }

    class AnthropicProvider {
        -apiKey : string
        -client : HttpClient
    }

    class OllamaProvider {
        -baseUrl : string
        -model : string
    }

    class OpenAICompatibleProvider {
        -name : string
        -baseUrl : string
        -apiKey : string option
    }

    IInferenceProvider <|.. AnthropicProvider : cloud API · ANTHROPIC_API_KEY
    IInferenceProvider <|.. OllamaProvider : local · no key · POST /v1/chat/completions
    IInferenceProvider <|.. OpenAICompatibleProvider : Groq · Together · requires baseUrl + apiKey
```

### Tool support levels

Not all models support structured tool calling. The `ToolSupport` property on each provider tells the agent how to handle this:

| Level | What happens |
|---|---|
| `Native` | Tool schemas sent as structured JSON; model returns `tool_calls` field |
| `Emulated` | Tool schemas injected into the system prompt as plain text; agent parses JSON from the model's reply |
| `NoTools` | Tools stripped from the request entirely; model runs as plain assistant |

---

## 6. Conversation Memory

`AgentState` is an immutable record. Every message appended produces a new state. After each tool-use round-trip, the history is **pruned** to prevent the context window growing unboundedly.

```mermaid
flowchart LR
    A([New AgentState\nHistory = empty])
    --> B[+ SystemMessage\nif provided]
    --> C[+ UserMessage\nuser prompt]
    --> D[+ AssistantToolCall\nmodel requests a tool]
    --> E[+ ToolResultMessage\ntool output]
    --> F[prune\nkeep SystemMessages\n+ last N others]
    --> G[+ AssistantMessage\nfinal answer]
    --> H([Final AgentState])

    style F fill:#fff3cd,stroke:#ffc107,color:#000000
```

Pruning always anchors system messages at the front regardless of window size. This means the model never loses its instructions even in long conversations.

---

## 7. Error Handling — The Railway

Instead of throwing exceptions, every layer returns `Result<'a, AppError>`. Errors are typed discriminated unions — no stringly-typed messages, no catching `Exception`.

```mermaid
flowchart TD
    A([Start]) --> B[loadConfig]
    B --> C{failed?}
    C -->|Error| Ea[ConfigErr\nFileNotFound / ParseFailure]
    C -->|Ok| D[resolveActive]
    D --> E{failed?}
    E -->|Error| Eb[ConfigErr\nMissingProvider / UnresolvedEnvVar]
    E -->|Ok| F[provider.Complete]
    F --> G{failed?}
    G -->|Error| Ec[ProviderErr\nHttpError / NetworkFailure / ...]
    G -->|Ok| H[dispatch tool calls]
    H --> I{failed?}
    I -->|Error| Ed[ToolErr\nToolNotFound / ExecutionFailed]
    I -->|Ok| J([✅ Ok result returned to CLI])

    Ea & Eb & Ec & Ed --> Z([❌ CLI shows error, exit 1])

    style Ea fill:#ffcccc,stroke:#cc0000,color:#000000
    style Eb fill:#ffcccc,stroke:#cc0000,color:#000000
    style Ec fill:#ffcccc,stroke:#cc0000,color:#000000
    style Ed fill:#ffcccc,stroke:#cc0000,color:#000000
    style Z  fill:#ffcccc,stroke:#cc0000,color:#000000
    style J  fill:#ccffcc,stroke:#00aa00,color:#000000
```

The `AppError` type captures exactly where a failure came from:

```
AppError
  ├── ConfigErr   → FileNotFound | ParseFailure | MissingProvider | UnresolvedEnvVar
  ├── ProviderErr → HttpError | NetworkFailure | ResponseParseError | AuthError | ...
  ├── ToolErr     → ToolNotFound | InvalidArguments | ExecutionFailed
  └── MaxTurnsExceeded
```

---

## Key Design Decisions

| Decision | Why |
|---|---|
| `AsyncResult<'a>` everywhere | Async I/O and error handling compose in one type; no exception handling scattered through the code |
| Abstraction at `InferenceRequest/Response`, not HTTP | Agent core is network-agnostic; fully testable with a pure mock provider |
| Env-var resolution deferred to `resolveActive` | A missing `ANTHROPIC_API_KEY` does not break `--provider ollama-local` |
| `ToolSupport` on the provider | Graceful fallback for models without native tool calling, no per-model if/else in the agent |
| Immutable `AgentState` | Each turn is a pure function; no concurrency bugs, easy to reason about and test |
| Sliding-window pruning after tool use | Bounded context growth; system prompt always preserved |
| DuckDuckGo → Wikipedia fallback | Zero-key web search; DDG covers instant answers, Wikipedia covers factual queries |
