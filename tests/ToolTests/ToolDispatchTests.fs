module AgentCore.Tests.ToolDispatchTests

open System.Collections.Generic
open Xunit
open AgentCore.Core.Error
open AgentCore.Agent.Types
open AgentCore.Agent.Tools

let private makeCall name args =
    let d = Dictionary<string, obj>()
    args |> List.iter (fun (k, v: string) -> d[k] <- v :> obj)
    { Id = "test-id"; Name = name; Input = d }

// ---------------------------------------------------------------------------
// Calculator tests
// ---------------------------------------------------------------------------

[<Fact>]
let ``calculator evaluates addition`` () =
    let call = makeCall "calculator" [("expression", "2 + 3")]
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Ok (TextResult r) -> Assert.Equal("5", r)
    | other -> failwith $"Expected Ok TextResult '5', got {other}"

[<Fact>]
let ``calculator evaluates operator precedence`` () =
    let call = makeCall "calculator" [("expression", "2 + 3 * 4")]
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Ok (TextResult r) -> Assert.Equal("14", r)
    | other -> failwith $"Expected '14', got {other}"

[<Fact>]
let ``calculator evaluates parentheses`` () =
    let call = makeCall "calculator" [("expression", "(2 + 3) * 4")]
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Ok (TextResult r) -> Assert.Equal("20", r)
    | other -> failwith $"Expected '20', got {other}"

[<Fact>]
let ``calculator handles power operator`` () =
    let call = makeCall "calculator" [("expression", "2 ^ 10")]
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Ok (TextResult r) -> Assert.Equal("1024", r)
    | other -> failwith $"Expected '1024', got {other}"

// ---------------------------------------------------------------------------
// Unknown tool
// ---------------------------------------------------------------------------

[<Fact>]
let ``dispatch returns ToolNotFound for unknown tool`` () =
    let call = makeCall "nonexistent_tool" []
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Error (ToolErr (ToolNotFound "nonexistent_tool")) -> ()
    | other -> failwith $"Expected ToolNotFound, got {other}"

// ---------------------------------------------------------------------------
// Missing argument
// ---------------------------------------------------------------------------

[<Fact>]
let ``calculator returns InvalidArguments when expression missing`` () =
    let call = makeCall "calculator" []
    let result = dispatch call |> Async.RunSynchronously
    match result with
    | Error (ToolErr (InvalidArguments _)) -> ()
    | other -> failwith $"Expected InvalidArguments, got {other}"
