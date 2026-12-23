---
title: "Destinos para aplicaciones y firmware"
description: "Compila una aplicación Vela compartida, arranca un kernel Multiboot y prueba un firmware de ciclo fijo para ATmega2560."
---

# Destinos para aplicaciones y firmware

Instala [Vela 0.7.0](https://github.com/stescobedo92/VelaMiniCompiler/releases/tag/v0.7.0) y usa `vela` en lugar de `Invoke-VelaLocal` en los ejemplos. Para reproducir las pruebas desde el [código de la versión](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0), abre PowerShell 7 en la raíz del repositorio con el SDK de .NET 10 y ejecuta este bloque.

~~~powershell
dotnet build Vela.slnx -c Release
$compiler = (Resolve-Path src/Vela.Cli/bin/Release/net10.0/vela.dll).Path
function Invoke-VelaLocal { & dotnet $compiler @args }
Invoke-VelaLocal targets
~~~

| Destino | Resultado | Configuración probada |
| --- | --- | --- |
| `desktop` | Aplicación de ventanas con Avalonia | Windows x64, ejecución con .NET y Native AOT, botones y valores en pantalla |
| `web` | HTML estático y módulo Wasm autónomo | Chromium y pruebas del módulo en Node |
| `android` | APK de prueba firmado y APK alineado sin firma | Emulador Android 35 x86-64. La biblioteca ARM64 se compiló sin ejecutarla |
| `kernel-x86` | Imagen ELF Multiboot de 32 bits | QEMU, puerto serie, teclado PS/2, memoria de texto VGA y apagado |
| `realtime-x86` | Imagen ELF e informe de temporización | QEMU, temporizador PIT y muestras en COM1 |
| `realtime-avr` | Intel HEX e informe de temporización | ATmega2560 en simavr, con comparación del código frente al ensamblador GNU AVR |

## Crear un proyecto {#start}

~~~powershell
Invoke-VelaLocal new app Notas
Invoke-VelaLocal build Notas --target desktop
Invoke-VelaLocal new kernel Terminal
Invoke-VelaLocal build Terminal --target kernel-x86
Invoke-VelaLocal new realtime Filter
Invoke-VelaLocal build Filter --target realtime-avr
~~~

Puedes usar un archivo `.vela` o un paquete de aplicación sin dependencias de otros paquetes ni de NuGet. El compilador reúne las fuentes del paquete bajo `src`. La salida predeterminada queda en `target/<destino>/release/bin` junto a la fuente o en la raíz del paquete. `publish` admite los mismos destinos. Usa `--output` para elegir una carpeta de salida.

## Una aplicación en tres plataformas {#app}

Con `vela.core.app` escribes en Vela el estado, las acciones y la pantalla. La misma fuente se convierte en un sitio web instalable que funciona sin conexión, en un paquete de Android o en un programa de escritorio. La [guía de aplicaciones](../guides/apps) explica el módulo con dos ejemplos completos.

~~~powershell
$notes = 'examples/apps/notes.vela'
Invoke-VelaLocal test $notes
Invoke-VelaLocal build $notes --target web --output artifacts/platforms/notes-web
Invoke-VelaLocal build $notes --target android --output artifacts/platforms/notes-android
~~~

::: info Después de Vela 0.7.0
`vela.core.app` necesita una CLI compilada con el código actual. En la versión 0.7.0, `new app` crea la aplicación portable de la sección siguiente.
:::

## Aplicación portable sin .NET {#portable-app}

Tres funciones sobre un entero también forman una aplicación. El compilador las traduce directamente a WebAssembly o a una biblioteca nativa pequeña, así que el resultado no contiene el runtime de .NET. El ejemplo de inventario está en `examples/platforms/stock.vela`, con su descripción al lado.

::: code-group

<<< @/../examples/platforms/stock.app.json [stock.app.json]

<<< @/../examples/platforms/stock.vela [stock.vela]

:::

La plataforma proporciona `main`. Los índices de acciones y campos empiezan en cero y siguen el orden del manifiesto. El estado es un `Int`. Admite de uno a seis campos numéricos y de una a ocho acciones. Cada etiqueta ocupa una línea de hasta 36 unidades UTF-16. El identificador usa segmentos en minúsculas separados por puntos. La lógica compartida usa el [subconjunto portable](./next#targets). Mantén breves los controladores de eventos y valida las entradas porque un fallo aritmético puede detener la aplicación nativa.

Elige uno o varios comandos de compilación tras revisar los requisitos de cada destino. Ejecuta las dos primeras asignaciones en la misma sesión.

~~~powershell
$stock = 'examples/platforms/stock.vela'
$out = 'artifacts/platforms'
Invoke-VelaLocal build $stock --target desktop --output "$out/desktop"
Invoke-VelaLocal build $stock --target web --output "$out/web"
Invoke-VelaLocal build $stock --target android --output "$out/android"
~~~

Pulsa **Receive** para pasar de `12 / 28 / 300` a `13 / 27 / 325`. **Dispatch** revierte ese cambio. **Reset** restaura el estado inicial. Las existencias se mantienen entre 0 y 40 unidades.

### Escritorio {#desktop}

En Windows, abre `artifacts/platforms/desktop/stock.exe`. La compilación predeterminada necesita el runtime de .NET 10. Usa `--mode native-aot` con las herramientas nativas de tu sistema. En Windows se genera un ejecutable de ventanas y se inicializa Avalonia antes de crear los controles. Para una [interfaz de escritorio](../guides/gui) con ventanas y diálogos, usa `vela.core.gui` directamente con tu propio `main` y omite el manifiesto.

~~~powershell
Invoke-VelaLocal build examples/ui-workspace.vela --target desktop --output "$out/workspace"
./eng/tests/application.ps1 -Executable "$out/desktop/stock.exe"
~~~

### Navegador {#web}

Instala Clang con el backend WebAssembly y `wasm-ld`. Si hace falta, guarda la ruta absoluta de Clang en `VELA_CLANG`. En Windows, la CLI también busca Clang en las carpetas de instalación de LLVM y Visual Studio. Puedes abrir `artifacts/platforms/web/stock.web/offline.html` directamente. Lleva el módulo integrado. Para publicar el sitio, sirve `index.html` y `app.wasm` juntos por HTTP. La página llama directamente a `vela_initial`, `vela_update` y `vela_view` y muestra las etiquetas como texto. El [destino administrado de navegador](./next#targets) admite un conjunto diferente de características del lenguaje y del runtime.

~~~powershell
node eng/tests/app-web.mjs "$out/web/stock.web"
python -m http.server 8096 --bind 127.0.0.1 --directory "$out/web/stock.web"
~~~

Abre [la aplicación local](http://127.0.0.1:8096/) y detén el servidor con Ctrl+C al terminar.

### Android {#android}

Configura `JAVA_HOME` con la ruta de un JDK y `ANDROID_HOME` con la del SDK. Se probaron JDK 21 y 24, Build Tools 36.1.0 y NDK 29. Instala la plataforma 35 o superior, Build Tools, las herramientas de plataforma y un NDK en paralelo. `ANDROID_NDK_HOME` selecciona un NDK específico. La actividad usa controles de Android y llama a la biblioteca compartida de Vela por JNI. Conserva el estado cuando Android recrea la actividad. El APK apunta a la API 35, requiere la API 24 o superior e incluye `arm64-v8a` y `x86_64`. Este destino cubre Android.

~~~powershell
adb devices
# Usa el identificador de un emulador de pruebas desechable.
$device = 'emulator-5554'
adb -s $device install "$out/android/stock-test.apk"
./eng/tests/application.ps1 -Emulator $device
~~~

La primera compilación crea una clave de prueba en la caché de compilación de tu cuenta y las siguientes la vuelven a usar, así que `adb install -r` actualiza la aplicación sin desinstalarla. La versión 0.7.0 descartaba la clave en cada compilación. Para distribuir la aplicación, firma `stock-unsigned.apk` con tu propia clave según las [instrucciones de Android](https://developer.android.com/tools/apksigner). Guarda las credenciales de distribución por separado.

## Kernel y controladores sin sistema anfitrión {#kernel}

Usa Clang con el backend i386 y `ld.lld`. Define `VELA_LLD` si está en otra carpeta. El código de arranque [Multiboot](https://www.gnu.org/software/grub/manual/multiboot/multiboot.html) prepara la pila y envía eventos a Vela. El ejemplo `serial.vela` interpreta parte de los códigos de teclado del conjunto 1 y recuerda el modo de mayúsculas entre eventos.

~~~powershell
$out = 'artifacts/platforms'
Invoke-VelaLocal build examples/platforms/serial.vela --target kernel-x86 --output "$out/kernel-x86"
~~~

<<< @/../examples/platforms/serial.vela

| Evento o resultado | Significado |
| --- | --- |
| `device` | 0 arranque, 1 recepción por COM1, 2 código PS/2, 3 temporizador PIT |
| `state` | Empieza en cero. El siguiente evento recibe el estado devuelto |
| `serial` | 0–255 transmite un byte, −2 omite la transmisión, −1 detiene el kernel |
| `screen` | 0–255 escribe en VGA, −1 omite la escritura. 8 retrocede y 10 cambia de línea |

Ejecuta este comando desde Linux o WSL con QEMU. Escribe `vela` para recibir `VELA`, envía `!` para alternar las mayúsculas y pulsa Ctrl+D para detener el kernel. Con el dispositivo opcional de salida de QEMU, el resultado correcto del invitado, cero, produce el código 1 en el anfitrión.

~~~sh
qemu-system-i386 -nodefaults -nic none -display none -monitor none -serial stdio -vga std -no-reboot -device isa-debug-exit,iobase=0xf4,iosize=4 -kernel artifacts/platforms/kernel-x86/serial.elf
~~~

El kernel usa un solo espacio de direcciones y consulta los dispositivos de forma periódica. Quedan fuera el aislamiento de procesos, el almacenamiento, un planificador general y los controladores instalables en Windows o Linux. Usa un invitado desechable para probarlo.

## Control con tiempo acotado {#time}

Ambos perfiles usan un byte de estado, inicialmente cero, y un byte de entrada. La salida pasa a ser el estado siguiente.

<<< @/../examples/platforms/filter.vela

Con estado 0 y dos muestras consecutivas de 100, las salidas son 50 y 75. Una suma impar se redondea hacia abajo. El nuevo estado siempre es la última salida.

El compilador analiza todas las llamadas y ambas ramas. Permite variables inmutables, condiciones, llamadas directas y parte de las operaciones con `Int` y `Bool`. Rechaza recursión, bucles, variables mutables, aserciones, llamadas indirectas, operaciones incompatibles, posibles desbordamientos y salidas fuera de 0–255. El límite es de 512 nodos de sintaxis tras expandir las llamadas y de 16 llamadas activas. El análisis conservador puede rechazar programas válidos. Los nodos miden trabajo en el modelo del compilador. La temporización del hardware se evalúa aparte.

~~~powershell
$out = 'artifacts/platforms'
$filter = 'examples/platforms/filter.vela'
Invoke-VelaLocal build $filter --target realtime-x86 --output "$out/realtime-x86"
Invoke-VelaLocal build $filter --target realtime-avr --output "$out/realtime-avr"
~~~

- **x86** usa el canal 2 del PIT con 11.932 pulsos por intervalo, unos 10 ms. En cada activación lee como máximo un byte de COM1 y conserva la muestra anterior si no llega otra. Un error de UART o un plazo vencido detiene el invitado. Comprobar el plazo después de escribir no permite retirar un byte ya transmitido. El informe conserva `WcetVerified` en falso. La planificación del anfitrión puede introducir variaciones.
- **ATmega2560** precalcula las 65.536 transiciones. El byte alto de la dirección representa el estado y el bajo llega de PINA. Una secuencia fija consulta la tabla en la dirección de flash `0x10000` y escribe en PORTC. Desde el inicio de `IN` hasta el final de `OUT` pasan cinco ciclos de CPU. Cada período ocupa 160.000 ciclos, equivalentes a 10 ms a 16 MHz. El bucle es independiente de los datos de entrada. El informe conserva `HardwareVerified` en falso.

El cálculo para AVR supone arranque en la dirección cero, reloj de CPU a 16 MHz, watchdog e interrupciones desactivados, GPIO normal y uso exclusivo de los puertos A y C. Consulta la [ficha del dispositivo](https://www.microchip.com/en-us/product/atmega2560). Hay que medir la sincronización de entrada, la propagación de salida y el hardware externo en la placa de destino. Valida el sistema físico antes de depender de un plazo.

## Reproducir las pruebas de simulación {#verify}

En Linux o WSL instala Python 3, `qemu-system-x86`, SeaBIOS, las herramientas GNU AVR binutils, un compilador C y las cabeceras de desarrollo de simavr. Usa las mismas carpetas de salida de los pasos anteriores.

~~~sh
python3 eng/tests/guest.py artifacts/platforms/kernel-x86/serial.elf artifacts/platforms/realtime-x86/filter.elf
sh eng/tests/avr-timing.sh artifacts/platforms/realtime-avr/filter.hex
~~~

La primera prueba inyecta entradas de teclado y serie, lee la memoria VGA y verifica dos cambios de señal. La segunda compara el arranque con `eng/tests/atmega2560.S`, comprueba todas las transiciones del filtro y mide 32 muestras en simavr. Ambas pruebas se ejecutan sin escribir en dispositivos físicos.
