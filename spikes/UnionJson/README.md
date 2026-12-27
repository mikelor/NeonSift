# Spike #24 — JSON source generation with C# 15 unions

**Question:** can `IngestionStatus` cross the engine API as a C# 15 union, serialized by the
`System.Text.Json` source generator under Native AOT?

**Answer:** no for a union, yes for a closed record hierarchy. Use variant 5 below.

Run on 2026-12-26, .NET SDK 11.0.101, Snapdragon X2 Elite. Results were identical under the
JIT (`dotnet run -c Release`) and as a Native AOT executable (`dotnet publish -c Release`).

| # | Shape | Result |
|---|---|---|
| 1 | `union`, default classification | Serializes, but deserialization throws: every case is a JSON object, so the token kind cannot pick one. The generator warns with SYSLIB1227 at build time. |
| 2 | `union` + `JsonUnionTypeStructuralClassifier` | Throws `NotSupportedException` when the classifier is built: `Faulted(Stage, Reason)` recognises every property of `Paused(Reason)`, so `Paused` can never be selected. |
| 3 | `closed record` + `InferClosedTypePolymorphism` | Round-trips. Discriminator is the C# type name. |
| 4 | `abstract record` + `[JsonDerivedType]` | Round-trips, but `switch` is not exhaustive. |
| 5 | `closed record` + explicit `[JsonDerivedType(typeof(X), "name")]` | Round-trips, `switch` with no discard arm compiles, and the wire names are independent of C# type names. |

## Decision

`NeonSift.Contracts` models ingestion status as a **closed record hierarchy with explicit
discriminator names** (variant 5), not a union:

```csharp
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(Idle), "idle")]
[JsonDerivedType(typeof(Paused), "paused")]
public closed record IngestionStatus;
public sealed record Idle(long Browsable, long Searchable) : IngestionStatus;
public sealed record Paused(string Reason) : IngestionStatus;
```

Wire format: `{"kind":"idle","browsable":120,"searchable":100}`.

Unions serialize with no discriminator at all, which suits formats you do not control or
cases with different JSON token kinds (`int` or `string`). For a contract we own whose cases
are all objects, the structural classifier would make the wire format depend on which
property names happen to overlap, and it breaks as soon as two cases share a shape.
