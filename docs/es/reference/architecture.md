---
title: "Arquitectura"
description: "Recorrido desde el código fuente hasta la salida publicada."
---

# Arquitectura

```text
Vela source → parse (Vela.Core) → emit C# (Vela.Backend)
           → generated project + Vela.Runtime
           → optional adapters (Ui / Http / Grpc / Sqlite / Postgres / DuckDb / Yaml)
           → dotnet publish
```

El compilador selecciona los proyectos de los adaptadores por las importaciones y marcas como `RequiresGui`, `RequiresHttp` y `RequiresGrpc`. La instalación los coloca junto a `runtime/` para compilar fuera del repositorio. [Vela 0.7.0](/es/overview/evolucion) también descubre las unidades de cada paquete, comprueba sus módulos y conserva la ubicación de cada archivo.

Sigue un programa mediante [HIR y MIR](../examples/native-targets#ownership). Compara el [backend LLVM portable](../examples/native-targets) con la [compilación administrada para navegador](../examples/native-targets#managed) y los [destinos de aplicación y firmware](../overview/platforms).
