---
title: "Desktop controls and windows"
description: "Build an Avalonia form, wire up events and inspect a workspace with tabs, a tree and a timer."
---

# Desktop controls and windows

Run one command at a time from the [repository root](./#setup). Interactive examples need a graphical session. Close the window to return to the terminal. For a shared desktop, browser and Android UI, use [the Stockroom app](../overview/platforms#app).

## Open a window and handle a click {#form}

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

Start with the greeting. In the second program, enter `Ada` and confirm the dialog. The program displays `Hello, Ada!` and prints `Ada`. In the third, find the control created before each `on_click` registration. Edit its handler and rerun to check the change on screen.

## Synchronize values across controls {#events}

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

- In **Rich controls**, edit the text area and move the slider to 70. The callback sets the numeric input to 7 and updates the label.
- In **Vela Counter Desk**, open the details window and refresh the count. The helper starts at 10.
- In **Vela Workshop**, compare the explicit event loop to the click callbacks. Try `+1`, `Open details` and `Reset` to follow a single value between windows.

## Compose a workspace {#workspace}

~~~sh
vela run examples/ui-workspace.vela
vela run examples/ui-studio.vela
~~~

::: code-group

<<< @/../examples/ui-workspace.vela [ui-workspace.vela]

<<< @/../examples/ui-studio.vela [ui-studio.vela]

:::

In **Editor**, select `src/main.vela` and inspect the status label. The tree contains sample paths. Selecting a node updates text without opening a file. Switch to **Settings** to inspect the grouped checkbox. In the studio demo, add a list item and follow the menu and dialog callbacks.

## Verify startup and build a desktop executable {#verify}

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

Look for `[gui] run form 'Vela workspace' (headless)`. This checks construction and startup. Launch `artifacts/workspace/ui-workspace.exe` on Windows to check layout, keyboard navigation and mouse events on the actual desktop. See [GUI controls](../guides/gui) and [deployment requirements](../overview/platforms#desktop).
