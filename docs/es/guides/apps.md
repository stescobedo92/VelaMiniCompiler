---
title: Aplicaciones
description: Escribe una aplicación en Vela y publícala para la web, Android y el escritorio, con datos sin conexión y pruebas.
---

# Aplicaciones para la web, Android y el escritorio

Escribe la aplicación una sola vez con `vela.core.app`. El compilador la convierte en un sitio web que se puede instalar y funciona sin conexión, en un paquete de Android con controles nativos o en un programa de escritorio.

::: info Desde Vela 0.8.0
Este módulo necesita Vela 0.8.0 o posterior. En la versión 0.7.0, `vela new app` crea la [aplicación portable](../overview/platforms#portable-app), más pequeña.
:::

## Crear una aplicación {#start}

```sh
vela new app Notas
vela test Notas
vela run Notas
vela build Notas --target web
```

`vela run` abre una ventana en tu equipo. La plantilla también es un archivo del repositorio:

<<< @/../examples/apps/notes.vela

## Seguir el ciclo {#loop}

Una aplicación tiene cuatro partes:

| Parte | Para qué sirve |
| --- | --- |
| Estado | Un registro con todo lo que muestra la pantalla |
| Acción | Una enumeración con todo lo que puede ocurrir. Una variante puede llevar datos. |
| `update` | Recibe el estado y una acción, y devuelve el estado nuevo |
| `view` | Recibe el estado y devuelve la pantalla |

`app.run(state, update, view)` muestra la primera pantalla. Cuando el usuario pulsa un botón, se ejecuta `update` con la acción de ese botón y después `view` vuelve a describir la pantalla. La aplicación compara las dos descripciones y cambia solo los controles distintos, así que un cuadro de texto conserva su cursor.

Usa [`with`](../language/tour#copy-a-record) para copiar el estado con otros valores. Un cuadro de texto necesita una función que convierta su texto en una acción. El nombre de una variante con datos es esa función: `Action.Write` recibe un `Text` y crea la acción.

El cuarto argumento, `start`, es opcional. Es una acción que se ejecuta después de aparecer la primera pantalla.

## Construir la pantalla {#views}

| Función | Muestra |
| --- | --- |
| `screen(title, children, back: action)` | Una página. Con `back` tiene un botón para volver, y el botón Atrás de Android y del navegador hacen lo mismo. |
| `column(children)`, `row(children)`, `card(children)` | Un grupo. Una fila sigue en la línea siguiente cuando no cabe. |
| `heading(text)`, `text(text)` | Texto |
| `button(label, action)` | Un botón |
| `input(label, value, fn(Text) -> Action)` | Un cuadro de texto |
| `check(label, value, fn(Bool) -> Action)` | Una casilla |
| `select(label, options, index, fn(Int) -> Action)` | Una lista con una opción elegida |
| `image(address, description)` | Una imagen de los archivos incluidos o de una dirección `https` |
| `link(text, address)` | Un enlace que se abre fuera de la aplicación. La dirección puede empezar por `https`, `http`, `mailto` o `tel`. |
| `progress(percent)` | Una barra de progreso. Usa `-1` si no sabes cuánto falta. |
| `divider()`, `empty()` | Una línea, o nada |

Añade métodos después de una vista para cambiarla:

- `.primary()`, `.danger()` y `.muted()` indican la importancia.
- `.grow()` ocupa el ancho libre de una fila.
- `.enabled(condition)` activa o desactiva un control.
- `.on(action)` se ejecuta cuando el usuario pulsa Intro en un cuadro de texto.
- `.password()`, `.numeric()`, `.email()` y `.multiline()` eligen el tipo de un cuadro de texto.
- `.key(text)` identifica un elemento de una lista. Úsalo cuando los elementos se puedan mover o desaparecer, para que cada control siga con su elemento.

Cada control tiene una etiqueta visible, y la página admite los modos claro y oscuro del sistema.

### Construir solo las vistas necesarias {#rendering}

- `app.virtual_list(count, start, visible, row)` crea una columna de hasta `visible` filas a partir de `start`. La aplicación indica el intervalo. `row` recibe el índice absoluto desde cero. Usa una clave estable si las filas pueden cambiar de posición.
- `app.lazy(visible, create)` llama a `create` solo cuando la vista es visible. `app.memo(key, version, create)` reutiliza un subárbol en el mismo punto de llamada y la misma sesión. Cambia la versión cuando cambien el contenido **o las acciones capturadas**. Se conservan hasta 256 entradas por renderizado; las que no se usen se descartan.
- Dentro de `update`, `context.batch(actions)` encola las acciones en orden y redibuja una sola vez tras procesarlas. Una actualización puede encolar hasta 4096 acciones, incluidas las que encolen sus propias acciones.

## Guardar datos en el dispositivo {#storage}

`app.save(name, text)` guarda un texto y devuelve `false` si el sistema se niega. `app.load(name)` lo devuelve, o un `Option` vacío, y `app.remove(name)` lo borra. Usa [`json.serialize` y `json.deserialize<T>`](../examples/data-formats#json) para guardar tus registros.

La versión web usa `localStorage`, donde la mayoría de los navegadores permite unos 5 MB por sitio. Las versiones de Android y de escritorio usan archivos privados de la aplicación. Los textos no están cifrados, así que no guardes contraseñas.

## Llamar a un servidor {#requests}

La función `update` debe terminar enseguida. Para un trabajo lento, añade un tercer parámetro de tipo `AppContext<Action>`:

```vela
async fn read_async(address: Text) -> Text {
    let result = await app.request_async("GET", address);
    match result {
        case Ok(response) { return $"{response.status}: {response.body}"; }
        case Err(message) { return message; }
    }
}

fn update(state: State, action: Action, context: AppContext<Action>) -> State {
    match action {
        case Load {
            context.perform(read_async(state.address), Action.Loaded);
            return state with { is_loading: true };
        }
        case Loaded(text) { return state with { is_loading: false, text: text }; }
    }
}
```

`context.perform(work, action)` espera sin bloquear la pantalla y luego envía una acción con el resultado. `context.after(milliseconds, action)` envía una acción más tarde.

`app.request_async(method, url, body, headers, timeout_ms)` devuelve `Result<AppResponse, Text>`. Solo los dos primeros argumentos son obligatorios, y el límite de tiempo predeterminado es de 30 segundos. Una respuesta como 404 es `Ok` con su estado. `Err` significa que no hubo respuesta.

- **Web:** el servidor debe [autorizar el origen](./rest) del sitio con `http.allow_origin`.
- **Android:** el sistema solo acepta `https`, salvo para `localhost`, `127.0.0.1` y `10.0.2.2`, la dirección de tu equipo desde el emulador.

## Trabajar sin conexión {#offline}

El paquete `examples/packages/tasks-app` es una aplicación completa. Primero guarda cada tarea en el dispositivo. Cuando indicas la dirección de un servidor, envía los cambios, lo intenta más tarde si no hay conexión y une las tareas que crearon otros dispositivos.

::: code-group

<<< @/../examples/packages/tasks-app/src/ui/app.vela [ui/app.vela]

<<< @/../examples/packages/tasks-app/src/domain/changes.vela [domain/changes.vela]

<<< @/../examples/packages/tasks-app/src/data/server.vela [data/server.vela]

<<< @/../examples/packages/tasks-app/src/domain/models.vela [domain/models.vela]

<<< @/../examples/packages/tasks-app/tests/app.vela [tests/app.vela]

:::

Su servidor es la [API de tareas](../overview/tareas) de este repositorio. Arráncala, autoriza la dirección de tu sitio y escribe `http://127.0.0.1:8081` en los ajustes de la aplicación:

```powershell
cd examples/packages/tasks-api
$env:TAREAS_ORIGEN = 'http://localhost:8096'
vela run .
```

`app.is_online()` indica si el dispositivo tiene red. No indica si tu servidor responde, así que maneja también `Err`.

## Probar la aplicación {#tests}

`app.test` recibe los mismos argumentos que `app.run` y devuelve una aplicación sin pantalla. Cada prueba empieza con un dispositivo vacío.

| Método | Uso |
| --- | --- |
| `click(text)` | Pulsar un botón |
| `write(label, text)`, `submit(label)` | Escribir en un cuadro de texto, o pulsar Intro en él |
| `check(label, value)`, `choose(label, option)` | Cambiar una casilla o una lista |
| `back()` | Volver. Devuelve `false` cuando no hay una pantalla anterior. |
| `send(action)` | Ejecutar una acción directamente |
| `respond(method, url, status, body)` | Preparar la respuesta de un servidor |
| `await test.settled_async()` | Esperar a que termine el trabajo pendiente |
| `state`, `screen()` | Leer el estado, o la pantalla como texto |

Una prueba falla si dos controles tienen el mismo texto, porque una persona tampoco podría distinguirlos.

## Describir la aplicación {#description}

Pon junto a la fuente principal un archivo con su mismo nombre y la extensión `.app.json`, como `src/main.app.json`:

<<< @/../examples/apps/notes.app.json

| Ajuste | Valor |
| --- | --- |
| `id` | Un nombre en minúsculas con puntos. No debe cambiar después de publicar la aplicación, porque selecciona los datos guardados. |
| `title` | Hasta 36 caracteres |
| `version` | Tres números de 0 a 999. Android solo instala una actualización si la versión sube. |
| `color` | El color principal, como `#3557c9`. El compilador lo ajusta para que el texto se lea bien. |
| `language` | Un código de idioma como `en` o `es` |
| `icon` | Un PNG cuadrado de 512 a 2048 píxeles. Sin él, el compilador dibuja uno. |
| `assets` | Una carpeta con imágenes y otros archivos |

Todos los ajustes son opcionales.

## Publicar {#publish}

| Destino | Resultado | Necesita |
| --- | --- | --- |
| `--target web` | Una carpeta con archivos estáticos | Solo el SDK de .NET |
| `--target android` | Un APK para ARM64 y x86-64 | Un JDK, la plataforma 35 de Android o posterior, Build Tools y el NDK |
| `--target desktop` | Un programa nativo | Las [herramientas nativas](./targets) de tu sistema. Añade `--mode framework-dependent` para una compilación rápida que necesita .NET. |

### Web {#web}

Sube la carpeta a cualquier alojamiento estático con HTTPS. El navegador conserva la aplicación después de la primera visita, ofrece instalarla y la abre sin conexión. Una versión nueva llega en segundo plano y se usa en la visita siguiente.

Para probarla en tu equipo, sirve la carpeta por HTTP. Los navegadores no ejecutan módulos WebAssembly desde una dirección `file`.

```sh
vela build Notas --target web --output site
python -m http.server 8096 --bind 127.0.0.1 --directory site
```

### Android {#android}

Define `JAVA_HOME` y `ANDROID_HOME`. La compilación escribe dos archivos:

- `…-test.apk` lleva una firma que el compilador crea en tu equipo. Instálalo con `adb install -r` para probar la aplicación. Las compilaciones siguientes usan la misma firma, así que la actualizan y conservan sus datos.
- `…-unsigned.apk` es el archivo para distribuir. Fírmalo con tu propia clave y las [herramientas de Android](https://developer.android.com/tools/apksigner).

El paquete pide acceso a la red solo cuando el programa envía peticiones o muestra imágenes de otras direcciones. Necesita Android 7 o posterior.

### Escritorio {#desktop}

El resultado es una carpeta con el programa, sus bibliotecas y los archivos incluidos. La primera compilación nativa tarda un par de minutos. Ejecuta el mismo `--target desktop` en cada sistema, porque una compilación solo produce el programa del sistema en el que se ejecuta.

## Conocer los límites {#limits}

- iOS no está disponible. Apple exige macOS y Xcode para compilar y firmar una aplicación. Un iPhone puede instalar la versión web desde el menú Compartir de Safari.
- El módulo cubre formularios, listas y páginas. No tiene lienzo, animaciones, notificaciones, cámara ni ubicación.
- Las pruebas de Android se ejecutan en emuladores x86-64. La biblioteca ARM64 se compila, pero no se ha ejecutado en un teléfono.
- La versión de escritorio se probó en Windows y en Linux con X11. No se probó en macOS.
- La versión web se probó en Chromium, Firefox y WebKit, el motor de Safari. No se probó en un iPhone.
- Una aplicación no puede enlazar bibliotecas nativas de Vela. La versión web tampoco tiene los módulos de servidor, bases de datos ni gRPC.

## Tamaño del ejemplo {#size}

Estos son los resultados de `tasks-app`, con almacenamiento, JSON y peticiones a un servidor.

| Versión | Tamaño |
| --- | --- |
| Web | 2,6 MB de descarga |
| Android | 2,6 MB con los dos procesadores |
| Escritorio en Windows, nativo | 41 MB en disco, sin instalar .NET aparte |
| Escritorio en Linux, nativo | 37 MB en disco, sin instalar .NET aparte |
