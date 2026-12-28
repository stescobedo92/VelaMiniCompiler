---
title: "Depuración con vela-dap"
description: "Configura un cliente DAP y examina el programa durante una pausa."
---

# Depuración con vela-dap

`vela-dap --stdio` implementa Debug Adapter Protocol. Lanza `vela run` con comprobaciones por instrucción. El programa se conecta mediante un canal local autenticado y se detiene en puntos de interrupción o al avanzar paso a paso.

Los instaladores, los archivos portátiles y los scripts `eng/install-local.ps1` y `eng/install-local.sh` colocan `vela-dap` junto a `vela`. Los instaladores y los scripts también lo dejan disponible en el `PATH`. En macOS y Linux, el script crea el enlace en `~/.local/bin`, que ya debe estar en tu `PATH`. Si tu instalación es anterior y no incluye `vela-dap`, compílalo desde el repositorio con uno de esos scripts.

## Configuración de inicio {#launch-configuration}
Adapta esta configuración a tu cliente DAP.

```json
{
  "type": "vela",
  "request": "launch",
  "name": "Run current file",
  "program": "${file}",
  "args": [],
  "stopOnEntry": false
}
```

| Clave | Significado |
| --- | --- |
| `program` | Archivo `.vela` o directorio de paquete obligatorio |
| `args` | Argumentos del programa después de `--` |
| `cwd` | Directorio de trabajo. Por defecto, el del programa. |
| `stopOnEntry` | Detenerse en la primera instrucción |
| `velaPath` | Ruta al ejecutable. En su ausencia busca en `VELA_PATH`, junto al adaptador y después en `PATH`. Un nombre sin carpeta se busca junto al adaptador y en `PATH`. |

## Qué puedes inspeccionar {#what-you-can-inspect}
Durante la pausa se obtiene una instantánea de variables locales, parámetros, iteradores y variables de patrones. Las colecciones, tuplas, registros, `Option` y `Result` se expanden hasta 50 elementos y tres niveles. Los valores se preparan al detenerse.

La evaluación es de solo lectura. Las expresiones vigiladas y la información al pasar el cursor admiten literales y rutas de variables.

```text
scores[1]        -> 9 (Int)
user.scores[0]   -> 7 (Int)
user.name        -> "Ana" (Text)
user.reset()     -> rejected: calls and operators are not executed
```

## Un fallo sin depurador {#backtrace}

Un programa que falla escribe una línea con el mensaje y la ubicación. Asigna `1` a `VELA_BACKTRACE` para añadir la traza de .NET. Consulta [Controlar los fallos](./failures#uncaught).

## Seguridad de la sesión {#session-safety}
Cada inicio genera un token `VELA_DEBUG_TOKEN` que el programa debe presentar al conectarse. La conexión y la negociación tienen límites de tiempo. El adaptador rechaza tramas DAP mayores de 16 MiB antes de asignar memoria. Si se interrumpe el protocolo durante la sesión, el runtime desactiva la depuración para que el programa continúe.

::: info
Configura `vela-dap --stdio` como comando de depuración personalizado. Todavía no se distribuye una extensión oficial. El [ejemplo de depuración](/es/examples/debug-session) muestra la sesión completa.
:::
