---
title: Primer programa
description: Comprueba, ejecuta y publica un programa pequeño con Vela.
---

# Primer programa

Guarda este código en `hello.vela`.

```vela
include vela.core.console as console;

fn main() -> Void {
    console.write_line("Hello from Vela");
}
```

## Comprobar {#check}

```powershell
vela check hello.vela
# or from the repo without installing:
dotnet run --project src/Vela.Cli -- check hello.vela
```

## Ejecutar {#run}

```powershell
vela run hello.vela
```

## Publicar un binario nativo {#publish-native}

```powershell
vela build hello.vela --output artifacts/hello
```

En Windows se genera `artifacts/hello/hello.exe`. En Linux y macOS se genera `artifacts/hello/hello`.

## Pasar argumentos al programa {#pass-program-arguments}

Los argumentos que siguen al separador `--` se entregan al programa.

```powershell
vela run examples/packages/vela-cli-app -- --name Ada --json
```
