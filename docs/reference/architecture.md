---
title: Architecture
description: Compiler pipeline and adapter isolation.
---

# Architecture

```text
Vela source → parse (Vela.Core) → emit C# (Vela.Backend)
           → generated project + Vela.Runtime
           → optional adapters (App / Ui / Http / Grpc / Sqlite / Postgres / DuckDb / Yaml)
           → dotnet publish
```

Heavy frameworks stay in adapter projects selected by import flags
(`RequiresApp`, `RequiresGui`, `RequiresHttp`, `RequiresGrpc`). The installed compiler layout
stages those projects next to `runtime/` so programs work outside the monorepo.

Trace a program with [HIR and MIR](../examples/native-targets#ownership). Compare [the portable LLVM backend](../examples/native-targets) with a [managed browser build](../examples/native-targets#managed) and the [application and firmware targets](../overview/platforms).
