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

```plantuml
@startuml overview
skinparam componentStyle rectangle
skinparam defaultFontSize 13
 

actor User

package "CLI" {
    [Commands]
}

package "Agent" {
    [Core]
    [Memory]
    [Tools]
}

package "Providers" {
    [IInferenceProvider]
    [Anthropic / Ollama / OpenAI-compat]
}

package "Config" {
    [providers.json + .env]
}

package "Core Infrastructure" {
    [AsyncResult / AppError]
}

User       --> [Commands]       : chat "..."
[Commands] --> [Core]           : run(config, prompt)
[Commands] --> [providers.json + .env] : load
[Commands] --> [IInferenceProvider]    : create via factory

[Core]     --> [Memory]         : read/write history
[Core]     --> [Tools]          : execute tool calls
[Core]     --> [IInferenceProvider] : Complete(request)

[IInferenceProvider] <.. [Anthropic / Ollama / OpenAI-compat] : implements

[Core]     ..> [AsyncResult / AppError] : all errors flow here
[Commands] ..> [AsyncResult / AppError]
@enduml
```

The Config layer is only involved at **startup**. Once the provider is created, the agent loop runs entirely within the Agent and Provider layers.

---

## 2. Starting a Chat — The Startup Path

Before the first word reaches the model, three things must succeed: config loads, the right provider is resolved, and env-var secrets are expanded. Any failure short-circuits on the error rail.

```plantuml
@startuml startup
skinparam activityFontSize 13

start

:Parse CLI flags\n(--provider, --model, --providers-file);

:Load providers.json;
if (file missing?) then (yes)
    #pink:Error: FileNotFound;
    stop
endif

:Find the active provider by name;
if (not found?) then (yes)
    #pink:Error: MissingProvider;
    stop
endif

:Expand env-var placeholders\ne.g. ${ANTHROPIC_API_KEY} → actual key;
note right
  Only done for the
  selected provider.
  Other providers'
  missing keys are ignored.
end note
if (env var unset?) then (yes)
    #pink:Error: UnresolvedEnvVar;
    stop
endif

:Create IInferenceProvider\nvia ProviderFactory;

#palegreen:Agent is ready — begin loop;
stop
@enduml
```

The key insight: env-var resolution is **deferred** to the moment a provider is selected. If you run `--provider ollama-local`, the missing `ANTHROPIC_API_KEY` is never checked.

---

## 3. The Agent Loop

This is the heart of the system. The loop is **tail-recursive** — each turn produces a new immutable `AgentState` and either stops or calls itself again.

```plantuml
@startuml loop_simple
skinparam defaultFontSize 13

[*] --> AddMessage : user prompt

state "Agent Loop" as loop {
    AddMessage    --> CallProvider
    CallProvider  --> ToolUse     : StopReason = ToolUse
    CallProvider  --> Done        : StopReason = EndTurn\nor MaxTokens
    CallProvider  --> Done        : Turns >= MaxTurns
    ToolUse       --> RunTools
    RunTools      --> PruneHistory
    PruneHistory  --> CallProvider : next turn
}

Done --> [*] : return response to user

AddMessage    : add UserMessage to AgentState
CallProvider  : provider.Complete(InferenceRequest)
ToolUse       : extract ToolCall list from response
RunTools      : dispatch each call, collect ToolResult list
PruneHistory  : keep SystemMessages + last N messages
Done          : extract last AssistantMessage from history
@enduml
```

The loop never mutates state. Each step takes an `AgentState` and returns a new one. If anything fails (network error, tool error, parse error), the `AsyncResult` error rail short-circuits the whole chain and the error is displayed to the user.

### What a single turn looks like

```plantuml
@startuml one_turn
skinparam sequenceMessageAlign left
skinparam defaultFontSize 13

participant "Agent Core" as A
participant "Provider" as P
participant "Tools" as T

A -> P : Complete(InferenceRequest)\n  model, messages, tool schemas

alt Model answers directly
    P --> A : InferenceResponse\n  StopReason = EndTurn\n  Content = TextContent "New Delhi is..."
    A --> A : done

else Model wants a tool
    P --> A : InferenceResponse\n  StopReason = ToolUse\n  Content = ToolCallContent [web_search]
    A -> T  : dispatch(web_search, {query: "capital of India"})
    T --> A : TextResult("[Wikipedia] New Delhi — capital...")
    A --> A : add tool result to history, loop back
end
@enduml
```

---

## 4. Tool Calling in Detail

When the model returns `StopReason = ToolUse`, the agent extracts the tool calls, executes them in sequence, and appends the results to history before the next turn.

```plantuml
@startuml tools
skinparam defaultFontSize 13

participant "Agent Core" as Core
participant "dispatch()" as D
participant "web_search" as WS
participant "DuckDuckGo" as DDG
participant "Wikipedia" as Wiki

Core -> D : dispatch({name="web_search", input={query=...}})

D -> WS : handleWebSearch

WS -> DDG : GET instant answer API\n(no key needed)
DDG --> WS : JSON response

alt DDG has an answer
    WS --> Core : TextResult(answer + abstract)
else DDG returns nothing
    WS -> Wiki : GET /w/api.php?action=query&list=search\n+ User-Agent header required
    Wiki --> WS : JSON search snippets
    WS --> Core : TextResult(up to 3 Wikipedia snippets)
end
@enduml
```

Other tools are simpler — `read_file` and `write_file` use `System.IO`, and `calculator` runs a small recursive-descent expression parser with no external dependency.

---

## 5. Provider Abstraction

The agent core only knows about `IInferenceProvider`. It does not know whether it is talking to a cloud API or a local model. The factory reads `providers.json` and hands back the right implementation.

```plantuml
@startuml providers_simple
skinparam classAttributeIconSize 0
skinparam defaultFontSize 13

interface IInferenceProvider {
    + ToolSupport : Native | Emulated | NoTools
    + Complete(req) : AsyncResult~InferenceResponse~
}

class AnthropicProvider
class OllamaProvider
class OpenAICompatibleProvider

note bottom of AnthropicProvider : cloud API\nrequires ANTHROPIC_API_KEY
note bottom of OllamaProvider : local model\nno key needed\nPOST /v1/chat/completions
note bottom of OpenAICompatibleProvider : Groq, Together, etc.\nrequires baseUrl + apiKey

IInferenceProvider <|.. AnthropicProvider
IInferenceProvider <|.. OllamaProvider
IInferenceProvider <|.. OpenAICompatibleProvider
@enduml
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

```plantuml
@startuml memory
skinparam defaultFontSize 13

(*) --> "AgentState\n{ History=[], Turns=0 }"

"AgentState\n{ History=[], Turns=0 }" --> "add SystemMessage (if any)"
--> "add UserMessage"
--> "add AssistantToolCall"
--> "add ToolResultMessage"
--> "prune()\nkeep SystemMessages +\nlast N non-system messages"
--> "add AssistantMessage\n(final answer)"
--> (*)
@enduml
```

Pruning always anchors system messages at the front regardless of window size. This means the model never loses its instructions even in long conversations.

---

## 7. Error Handling — The Railway

Instead of throwing exceptions, every layer returns `Result<'a, AppError>`. Errors are typed discriminated unions — no stringly-typed messages, no catching `Exception`.

```plantuml
@startuml rop
skinparam defaultFontSize 13
start

:loadConfig();
if (file missing / parse failed?) then (Error)
    #pink:ConfigErr propagated;
    stop
endif

:resolveActive();
if (provider not found / env var unset?) then (Error)
    #pink:ConfigErr propagated;
    stop
endif

:provider.Complete();
if (HTTP / parse failure?) then (Error)
    #pink:ProviderErr propagated;
    stop
endif

:dispatch tool calls;
if (tool failed?) then (Error)
    #pink:ToolErr propagated;
    stop
endif

#palegreen:Ok — result returned to CLI;
stop
@enduml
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
