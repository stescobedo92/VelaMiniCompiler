---
title: "Controles y ventanas de escritorio"
description: "Construye un formulario Avalonia, conecta eventos y explora un espacio de trabajo con pestañas, árbol y temporizador."
---

# Controles y ventanas de escritorio

Ejecuta un comando a la vez desde la [raíz del repositorio](./#setup). Los ejemplos interactivos necesitan una sesión gráfica. Cierra la ventana para regresar a la terminal. Para compartir una interfaz entre escritorio, navegador y Android usa [la aplicación de inventario](../overview/platforms#app).

## Abrir una ventana y responder a un clic {#form}

~~~sh
vela run examples/ui-hello-form.vela
vela run examples/gui-prompt.vela
vela run examples/ui-onclick.vela
~~~

::: code-group

<<< @/../examples/ui-hello-form.vela [ui-hello-form.vela]

<<< @/../examples/gui-prompt.vela [gui-prompt.vela]

<<< @/../examples/ui-onclick.vela [ui-onclick.vela]

:::

Empieza por el saludo. En el segundo programa, escribe `Ada` y confirma el diálogo. El programa muestra `Hello, Ada!` e imprime `Ada`. En el tercero, localiza el control creado antes de cada registro `on_click`. Modifica su manejador y vuelve a ejecutar para ver el cambio en pantalla.

## Sincronizar valores entre controles {#events}

~~~sh
vela run examples/ui-rich-controls.vela
vela run examples/ui-counter-desk.vela
vela run examples/ui-components.vela
~~~

::: code-group

<<< @/../examples/ui-rich-controls.vela [ui-rich-controls.vela]

<<< @/../examples/ui-counter-desk.vela [ui-counter-desk.vela]

<<< @/../examples/ui-components.vela [ui-components.vela]

:::

- En **Rich controls**, edita el área de texto y mueve el deslizador a 70. El manejador asigna 7 al campo numérico y actualiza la etiqueta.
- En **Vela Counter Desk**, abre los detalles y actualiza el contador. La función auxiliar empieza en 10.
- En **Vela Workshop**, compara el bucle explícito de eventos con los manejadores de clic. Prueba `+1`, `Open details` y `Reset` para seguir un valor entre ventanas.

## Componer un espacio de trabajo {#workspace}

~~~sh
vela run examples/ui-workspace.vela
vela run examples/ui-studio.vela
~~~

::: code-group

<<< @/../examples/ui-workspace.vela [ui-workspace.vela]

<<< @/../examples/ui-studio.vela [ui-studio.vela]

:::

En **Editor**, selecciona `src/main.vela` y observa la etiqueta de estado. El árbol contiene rutas de ejemplo. Cada selección actualiza el texto sin abrir un archivo. Cambia a **Settings** para ver la casilla agrupada. En la demostración del estudio, añade un elemento a la lista y sigue los eventos del menú y de los diálogos.

## Verificar el arranque y generar un ejecutable de escritorio {#verify}

~~~powershell
$prior = $env:VELA_UI_HEADLESS
try {
  $env:VELA_UI_HEADLESS = '1'
  vela run examples/ui-workspace.vela
} finally {
  $env:VELA_UI_HEADLESS = $prior
}
vela build examples/ui-workspace.vela --target desktop --output artifacts/workspace
~~~

Busca `[gui] run form 'Vela workspace' (headless)`. Esta prueba verifica la construcción y el arranque. Abre `artifacts/workspace/ui-workspace.exe` en Windows para comprobar la distribución, el teclado y los clics en el escritorio real. Consulta los [controles GUI](../guides/gui) y los [requisitos de despliegue](../overview/platforms#desktop).
