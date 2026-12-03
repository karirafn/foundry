---
extension: cs
min-tfm: 11
knowledge-gap: csharp-unions since 2026-11
---

C# 15 unions and closed hierarchies, in the projects listed as covered:
- A value that is exactly one of a fixed set of independent types is a `union`. Cases that share data or behaviour form a `closed` hierarchy.
- Load the `csharp-unions` skill before writing or changing a union or closed hierarchy.
- The .NET 11 runtime provides `UnionAttribute` and `IUnion`; the project declares neither.
- A `switch` over one names every case and has no `_` or `var` arm.
- A `default` union holds `null`; a union is assigned before it is read.
- The repository's existing result and state types win where they already model the same concept.
