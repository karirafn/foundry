---
name: csharp-unions
description: C# 15 union and closed-hierarchy syntax for projects targeting .NET 11 or later. Load before writing or changing a union or closed hierarchy.
---

<!-- knowledge-gap: csharp-unions since 2026-11 -->

# C# 15 unions and closed hierarchies

```csharp
public sealed record Cat(string Name);
public sealed record Dog(string Name);
public union Pet(Cat, Dog);

Pet pet = new Cat("Tom");
string name = pet switch { Cat cat => cat.Name, Dog dog => dog.Name };

public closed record class GateState;
public sealed record Closed : GateState;
public sealed record Open(float Percent) : GateState;
```

## Unions

- Case types are declared as their own types: classes, structs, interfaces, type parameters, nullable types or other unions. `null` is never a case type.
- Each case type converts to the union implicitly.
- A union body has no instance fields, auto-properties or field-like events. It declares no public constructor with a single parameter, and each constructor delegates through `this(...)`.
- The compiler emits a `struct` marked `[System.Runtime.CompilerServices.Union]` that implements `IUnion`. The .NET 11 runtime provides both types; the project declares neither.
- A union stores its value as `object?` and boxes value-type cases. A hot path keeps a non-boxing shape.
- A `default` union holds `null`. A switch without a `null` arm throws `SwitchExpressionException` on it, with no compiler warning.

## Closed hierarchies

- A `closed` class is implicitly abstract and is derived only within its declaring assembly. It combines with neither `sealed`, `static` nor an explicit `abstract`.
- Closedness is not transitive: an intermediate descendant is `closed` too, so its own subtypes stay exhaustive.

## Switches

- A switch names every case and has no `_` or `var` arm; such an arm accepts any new case silently.
- A missing case raises CS8509 at every switch that does not handle it.
