module AgentCore.Tests.ProviderMappingTests

open Xunit
open AgentCore.Core.Error
open AgentCore.Agent.Types
open AgentCore.Config.ConfigTypes
open AgentCore.Providers.ProviderFactory

// ---------------------------------------------------------------------------
// ProviderFactory tests — pure, no HTTP
// ---------------------------------------------------------------------------

[<Fact>]
let ``fromConfig Anthropic requires apiKey`` () =
    let cfg = {
        Name = "test"; Type = "Anthropic"; BaseUrl = None
        ApiKey = None; DefaultModel = "claude-haiku-4-5"
    }
    match fromConfig cfg with
    | Error (ConfigErr (ParseFailure _)) -> ()
    | other -> failwith $"Expected ParseFailure, got {other}"

[<Fact>]
let ``fromConfig Anthropic succeeds with apiKey`` () =
    let cfg = {
        Name = "test"; Type = "Anthropic"; BaseUrl = None
        ApiKey = Some "sk-test"; DefaultModel = "claude-haiku-4-5"
    }
    match fromConfig cfg with
    | Ok p -> Assert.Equal("Anthropic", p.Name)
    | Error e -> failwith $"Expected Ok, got {e}"

[<Fact>]
let ``fromConfig Ollama uses default baseUrl when absent`` () =
    let cfg = {
        Name = "ollama"; Type = "Ollama"; BaseUrl = None
        ApiKey = None; DefaultModel = "llama3.2"
    }
    match fromConfig cfg with
    | Ok p -> Assert.Equal("Ollama", p.Name)
    | Error e -> failwith $"Expected Ok, got {e}"

[<Fact>]
let ``fromConfig OpenAICompatible requires baseUrl`` () =
    let cfg = {
        Name = "groq"; Type = "OpenAICompatible"; BaseUrl = None
        ApiKey = Some "key"; DefaultModel = "llama-3.3-70b"
    }
    match fromConfig cfg with
    | Error (ConfigErr (ParseFailure _)) -> ()
    | other -> failwith $"Expected ParseFailure, got {other}"

[<Fact>]
let ``fromConfig unknown type returns ParseFailure`` () =
    let cfg = {
        Name = "x"; Type = "UnknownType"; BaseUrl = None
        ApiKey = None; DefaultModel = "model"
    }
    match fromConfig cfg with
    | Error (ConfigErr (ParseFailure _)) -> ()
    | other -> failwith $"Expected ParseFailure, got {other}"
