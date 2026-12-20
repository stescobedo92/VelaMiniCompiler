---
title: "Estrategia de interfaz gráfica"
description: "Conoce las plataformas admitidas y los límites actuales del adaptador."
---

# Estrategia de interfaz gráfica

Vela utiliza **Avalonia** a través de `vela.core.gui` y `Vela.Ui.Runtime`.

## Capacidades disponibles {#what-is-supported-today}

- Formularios y controles para Windows, Linux y macOS.
- Eventos `on_click`, `on_text_changed`, `on_value_changed` y otros.
- Texto multilínea, deslizadores, controles numéricos, opciones y separadores.

## Trabajo pendiente {#what-is-intentionally-deferred}
Uno Platform para aplicaciones móviles y web permanece en evaluación. Las aplicaciones gráficas se publican en modo dependiente del framework al solicitar Native AOT.

## Recomendaciones {#guidance}
Consulta los programas `examples/ui-*.vela` y la [guía de interfaz gráfica](/es/guides/gui). El soporte futuro para móvil o web requeriría un adaptador independiente con su propia capacidad.
