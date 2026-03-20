# fsharp-agent-core — High-Level Design

A provider-agnostic LLM agent core written in F#.
All effectful operations compose on the `AsyncResult` rail (Railway-Oriented Programming).
No mutable state in the agent or config layers.

---

## 1. Layered Architecture

```plantuml
@startuml architecture
skinparam componentStyle rectangle
skinparam linetype ortho

package "CLI Layer" {
    [Commands]
    [Display]
}

package "Agent Layer" {
    [Core\n(agentic loop)]
    [Memory\n(sliding-window history)]
    [Tools\n(dispatch + handlers)]
}

package "Provider Layer" {
    interface "IInferenceProvider" as IIP
    [AnthropicProvider]
    [OllamaProvider]
    [OpenAICompatibleProvider]
    [ProviderFactory]
}

package "Config Layer" {
    [Config\n(load + resolve)]
    [ConfigTypes]
}

package "Core Layer" {
    [Error\n(AppError DUs\nAsyncResult CE\nResult CE)]
}

package "External" {
    [Anthropic API]
    [Ollama /v1/chat/completions]
    [OpenAI-compatible APIs\n(Groq, etc.)]
    [DuckDuckGo Instant Answer]
    [Wikipedia Search API]
}

[Commands]         --> [Core\n(agentic loop)]
[Commands]         --> [Config\n(load + resolve)]
[Commands]         --> [ProviderFactory]
[Display]          --> [Commands]

[Core\n(agentic loop)] --> [Memory\n(sliding-window history)]
[Core\n(agentic loop)] --> [Tools\n(dispatch + handlers)]
[Core\n(agentic loop)] --> IIP

[ProviderFactory]  --> IIP
IIP                <|.. [AnthropicProvider]
IIP                <|.. [OllamaProvider]
IIP                <|.. [OpenAICompatibleProvider]

[AnthropicProvider]          --> [Anthropic API]
[OllamaProvider]             --> [Ollama /v1/chat/completions]
[OpenAICompatibleProvider]   --> [OpenAI-compatible APIs\n(Groq, etc.)]
[Tools\n(dispatch + handlers)] --> [DuckDuckGo Instant Answer]
[Tools\n(dispatch + handlers)] --> [Wikipedia Search API]

[Config\n(load + resolve)] ..> [ConfigTypes]
[Commands]         ..> [Error\n(AppError DUs\nAsyncResult CE\nResult CE)]
[Core\n(agentic loop)] ..> [Error\n(AppError DUs\nAsyncResult CE\nResult CE)]
@enduml
```

---

## 2. Agentic Loop — Sequence Diagram

The loop is tail-recursive. Each iteration calls the provider, then either terminates (EndTurn / MaxTokens) or executes tools and recurses.

```plantuml
@startuml agent_loop
actor User
participant "CLI\nCommands" as CLI
participant "Agent\nCore" as Core
participant "Agent\nMemory" as Mem
participant "IInference\nProvider" as Prov
participant "Tools\nDispatcher" as Tools
participant "External\nAPIs" as Ext

User  -> CLI   : prompt / REPL input
CLI   -> Core  : run(config, systemPrompt, userMessage)

Core  -> Mem   : addUserMessage → AgentState₀

loop until EndTurn | MaxTokens | MaxTurns
    Core  -> Mem   : toMessages(state) → Message list
    Core  -> Prov  : Complete(InferenceRequest)
    Prov  -> Ext   : HTTP POST (chat completions)
    Ext  --> Prov  : JSON response
    Prov --> Core  : InferenceResponse\n(Content, StopReason, TokensUsed)

    alt StopReason = EndTurn | MaxTokens | StopSequence
        Core  -> Mem : addAssistantMessage → AgentStateₙ
        Core --> CLI : Ok lastText
    else StopReason = ToolUse
        Core  -> Mem   : addToolCall → state'
        Core  -> Tools : executeAll(calls)
        loop for each ToolCall
            Tools -> Ext : HTTP (DuckDuckGo / Wikipedia / filesystem)
            Ext  --> Tools : raw result
            Tools --> Core : ToolResult
        end
        Core  -> Mem   : addToolResult(s) → state''
        Core  -> Mem   : prune(state'') → state'''
        note right of Core : recurse with state'''
    end
end

CLI --> User : rendered response
@enduml
```

---

## 3. Provider Class Diagram

```plantuml
@startuml providers
skinparam classAttributeIconSize 0

interface IInferenceProvider {
    + Name        : string
    + ToolSupport : ToolSupport
    + Complete(req: InferenceRequest) : AsyncResult<InferenceResponse>
}

enum ToolSupport {
    Native
    Emulated
    NoTools
}

class AnthropicProvider {
    - apiKey  : string
    - client  : HttpClient
    + ToolSupport = Native
    + Complete(req) : AsyncResult<InferenceResponse>
}

class OllamaProvider {
    - baseUrl  : string
    - model    : string
    - endpoint : string  // /v1/chat/completions
    + ToolSupport = Native
    + Complete(req) : AsyncResult<InferenceResponse>
}

class OpenAICompatibleProvider {
    - name    : string
    - baseUrl : string
    - model   : string
    - apiKey  : string option
    + ToolSupport = Native
    + Complete(req) : AsyncResult<InferenceResponse>
}

class ProviderFactory {
    + fromConfig(cfg) : Result<IInferenceProvider, AppError>
    + fromConfigWithModel(modelOverride, cfg) : Result<IInferenceProvider, AppError>
    + buildAll(cfgs) : IInferenceProvider list * (string * AppError) list
}

IInferenceProvider <|.. AnthropicProvider
IInferenceProvider <|.. OllamaProvider
IInferenceProvider <|.. OpenAICompatibleProvider
IInferenceProvider --> ToolSupport

ProviderFactory ..> IInferenceProvider : creates
ProviderFactory ..> AnthropicProvider
ProviderFactory ..> OllamaProvider
ProviderFactory ..> OpenAICompatibleProvider
@enduml
```

---

## 4. Domain Type Hierarchy

```plantuml
@startuml types

package "Message (DU)" {
    class UserMessage       { content: string }
    class AssistantMessage  { content: string }
    class SystemMessage     { content: string }
    class AssistantToolCall { calls: ToolCall list }
    class ToolResultMessage { toolCallId: string\ncontent: string }
}

class ToolCall {
    + Id    : string
    + Name  : string
    + Input : Dictionary<string, obj>
}

class ToolDefinition {
    + Name        : string
    + Description : string
    + Parameters  : Map<string, ParameterSchema>
    + Required    : string list
}

class ParameterSchema {
    + Type       : string
    + Description: string
    + Required   : bool
    + EnumValues : string list option
}

class AgentState {
    + History  : Message list
    + Turns    : int
    + MaxTurns : int
}

class InferenceRequest {
    + Model     : string
    + Messages  : Message list
    + Tools     : ToolDefinition list option
    + MaxTokens : int
}

class InferenceResponse {
    + Content    : ResponseContent
    + TokensUsed : TokenUsage
    + StopReason : StopReason
}

package "ResponseContent (DU)" {
    class TextContent     { text: string }
    class ToolCallContent { calls: ToolCall list }
    class Mixed           { text: string\ncalls: ToolCall list }
}

package "StopReason (DU)" {
    class EndTurn
    class ToolUse
    class MaxTokens
    class StopSequence
    class Other { value: string }
}

AssistantToolCall  "1" *-- "many" ToolCall
ToolDefinition     "1" *-- "many" ParameterSchema
AgentState         "1" *-- "many" UserMessage
AgentState         "1" *-- "many" AssistantMessage
AgentState         "1" *-- "many" AssistantToolCall
AgentState         "1" *-- "many" ToolResultMessage
InferenceRequest   ..> ToolDefinition
InferenceResponse  ..> StopReason
InferenceResponse  ..> ResponseContent
@enduml
```

---

## 5. Config Loading — Activity Diagram

```plantuml
@startuml config_loading
start

:DotEnv.Load(".env")\n(optional, ignoreExceptions)|

:File.Exists(providers.json)?;
if (exists?) then (no)
    :Error — FileNotFound;
    stop
endif

:File.ReadAllText → JSON string;

:parseProvidersFile\n(manual JSON mapping — no reflection);
if (parse ok?) then (no)
    :Error — ParseFailure;
    stop
endif

:return AppConfig\n(Providers list, ActiveProvider, MaxTurns = 20);

note right
  Env-var placeholders
  (${VAR}) are NOT
  resolved here.
end note

:resolveActive(overrideName, cfg);

:findProvider(name) → raw ProviderConfig;
if (found?) then (no)
    :Error — MissingProvider;
    stop
endif

:resolveProvider\n(expand ${VAR} in apiKey / baseUrl);
if (all vars resolved?) then (no)
    :Error — UnresolvedEnvVar;
    stop
endif

:Ok ProviderConfig\n(ready for ProviderFactory);

stop
@enduml
```

---

## 6. Error Rail — Type Hierarchy

```plantuml
@startuml errors
skinparam classAttributeIconSize 0

class AppError << (U,#ADD1B2) DU >> {
    ConfigErr(ConfigError)
    ProviderErr(ProviderError)
    ToolErr(ToolError)
    MaxTurnsExceeded
    Unexpected(message)
}

class ConfigError << (U,#ADD1B2) DU >> {
    FileNotFound(path)
    ParseFailure(message)
    MissingProvider(name)
    UnresolvedEnvVar(varName)
}

class ProviderError << (U,#ADD1B2) DU >> {
    HttpError(statusCode, body)
    NetworkFailure(message)
    ResponseParseError(message)
    AuthenticationError
    ModelNotFound(modelName)
    ToolsNotSupported(providerName)
}

class ToolError << (U,#ADD1B2) DU >> {
    ToolNotFound(name)
    InvalidArguments(toolName, message)
    ExecutionFailed(toolName, message)
}

class "AsyncResult<'a>" {
    = Async<Result<'a, AppError>>
}

AppError *-- ConfigError
AppError *-- ProviderError
AppError *-- ToolError
"AsyncResult<'a>" ..> AppError : Error rail
@enduml
```

---

## 7. Tool Dispatch — Sequence Diagram

```plantuml
@startuml tool_dispatch
participant "Agent Core" as Core
participant "Tools.executeAll" as Exec
participant "Tools.dispatch" as Disp
participant "handleWebSearch" as WS
participant "DuckDuckGo API" as DDG
participant "Wikipedia API" as Wiki
participant "handleReadFile" as RF
participant "handleWriteFile" as WF
participant "handleCalculator" as Calc

Core -> Exec : executeAll(calls: ToolCall list)

loop for each ToolCall
    Exec -> Disp : dispatch(call)

    alt call.Name = "web_search"
        Disp -> WS : handleWebSearch(input)
        WS   -> DDG  : GET /api/duckduckgo (instant answer)
        DDG --> WS   : JSON
        alt DDG returned results
            WS --> Disp : TextResult(answer + abstract + topics)
        else no DDG results
            WS -> Wiki : GET /w/api.php?action=query&list=search\n(User-Agent required)
            Wiki --> WS : JSON search results
            WS --> Disp : TextResult(wikipedia snippets)
        end

    else call.Name = "read_file"
        Disp -> RF : handleReadFile(input)
        RF --> Disp : TextResult(fileContents)

    else call.Name = "write_file"
        Disp -> WF : handleWriteFile(input)
        WF --> Disp : TextResult("wrote N bytes")

    else call.Name = "calculator"
        Disp -> Calc : handleCalculator(input)
        note right of Calc : recursive-descent parser\n(+, -, *, /, ^, parentheses)
        Calc --> Disp : TextResult(result)

    else unknown tool
        Disp --> Exec : Error(ToolNotFound)
    end

    Disp --> Exec : (ToolCall * ToolResult)
end

Exec --> Core : Ok [(ToolCall * ToolResult)]
@enduml
```

---

## Key Design Decisions

| Decision | Rationale |
|---|---|
| `AsyncResult<'a>` as primary effect type | Composes async I/O and error handling without exceptions; pattern-matching is exhaustive |
| Abstraction at `InferenceRequest/Response` not HTTP | Agent core is network-agnostic; providers can be mocked in tests with no HTTP |
| Env-var resolution deferred to `resolveActive` | Prevents missing keys for unused providers from failing startup |
| `ToolSupport` enum on provider | Allows graceful fallback to emulated tool mode (JSON-in-system-prompt) for models without native tool calling |
| Sliding-window memory pruning | Keeps context size bounded; system messages are always preserved |
| Manual JSON mapping (no reflection) | Avoids source generators / `[<JsonSerializable>]` boilerplate; explicit field names catch schema drift at compile time |
| DuckDuckGo + Wikipedia fallback | Zero-key web search; DDG handles instant answers, Wikipedia covers factual queries DDG misses |
