---
title: Proyectos, módulos y pruebas
description: Un ejemplo completo de inventario con funciones públicas y privadas, diagnóstico por archivo, pruebas y dos paquetes en un workspace.
lang: es-MX
---

# Proyectos, módulos y pruebas

::: info Vela 0.7.0
Usa los [ejemplos de la etiqueta](../examples/#setup) para mantener los paquetes y el compilador sincronizados. Con la CLI 0.7.0 instalada, sustituye `dotnet $vela` por `vela`. También puedes usar la compilación local de los pasos siguientes.
:::

## Preparar la CLI

Instala el [SDK de .NET 10](https://dotnet.microsoft.com/download/dotnet/10.0) compatible con el `global.json` del repositorio. En una consola de PowerShell, ejecuta lo siguiente. Si ya tienes el repositorio, empieza en su raíz y omite la clonación.

~~~powershell
git clone --branch v0.7.0 https://github.com/stescobedo92/VelaMiniCompiler.git
Set-Location VelaMiniCompiler
dotnet build Vela.slnx -c Release
$vela = (Resolve-Path 'src/Vela.Cli/bin/Release/net10.0/vela.dll').Path
dotnet $vela doctor
~~~

En Bash puedes guardar la ruta con `vela="$PWD/src/Vela.Cli/bin/Release/net10.0/vela.dll"` y usar `dotnet "$vela"`. El diagnóstico localiza el SDK, el catálogo firmado y los proyectos de runtime. Comprueba también el enlazador y las herramientas nativas de tu plataforma si vas a [publicar con Native AOT](/es/guides/targets).

## Construir una reserva de inventario

El paquete [stock](https://github.com/stescobedo92/VelaMiniCompiler/tree/v0.7.0/examples/packages/stock) acepta una reserva que no supere las existencias. Reservar exactamente lo disponible devuelve `Some(0)`. Una reserva inválida devuelve `None`. Así el consumidor puede distinguir entre un almacén que acaba de quedarse vacío y una operación rechazada.

### 1. Declarar el paquete

El manifiesto `examples/packages/stock/vela.toml` determina qué archivo es el punto de entrada.

<<< @/../examples/packages/stock/vela.toml

### 2. Separar las reglas

El módulo de `src/inventory/rules.vela` expone una función pública. La comprobación interna de cantidades queda en el mismo archivo.

<<< @/../examples/packages/stock/src/inventory/rules.vela

### 3. Importar y usar las reglas

En `src/main.vela`, el alias `stock` solo se aplica a este archivo. El programa imprime `7` porque reserva cinco unidades de doce.

<<< @/../examples/packages/stock/src/main.vela

### 4. Especificar los límites con pruebas

En `tests/reservations.vela` se comprueban el límite superior, el exceso, cero y los valores negativos.

<<< @/../examples/packages/stock/tests/reservations.vela

Desde la raíz del repositorio ejecuta los siguientes comandos.

~~~powershell
dotnet $vela check examples/packages/stock
dotnet $vela run examples/packages/stock
dotnet $vela test examples/packages/stock
dotnet $vela test examples/packages/stock --watch
~~~

El último comando repite las pruebas al guardar. Pulsa `Ctrl+C` para salir. Consulta el [alcance de la caché y el renombrado](./development#projects) y el ejemplo de visibilidad de miembros.

## Cómo se resuelven los archivos

| Entrada | Unidades que se compilan |
| --- | --- |
| Ruta a un archivo `.vela` | Solo ese archivo. Es útil para scripts autocontenidos. |
| Directorio con `vela.toml` | Dependencias de código fuente y archivos `.vela` de `src/`, incluidas sus subcarpetas. |
| `test` sobre el directorio | También incorpora `tests/` del paquete raíz. Los tests de las dependencias quedan fuera del ejecutor. |
| Biblioteca | Usa `src/lib.vela` como entrada y descubre las demás unidades de `src/`. |

El orden de los archivos es determinista y el punto de entrada va al final. Cada archivo se analiza de forma independiente. Una llave sin cerrar en un archivo no se puede completar en otro. Se omiten enlaces, directorios con su propio `vela.toml`, nombres que empiezan con punto y carpetas `bin`, `obj`, `target` y `artifacts`.

::: warning Al migrar desde 0.5.0
Revisa si guardabas borradores o copias de funciones en `src/`. Ahora se compilan junto con el punto de entrada. Para ejecutar este ejemplo pasa la carpeta del paquete. Una ruta directa a `src/main.vela` deja fuera el módulo de inventario.
:::

## Visibilidad y límites

| Declaración | Acceso |
| --- | --- |
| `private` | Solo desde el archivo de la declaración. |
| `internal` | Desde el mismo paquete, con el módulo importado cuando corresponde. |
| `public` | Desde otros archivos o paquetes de código fuente que importen el módulo. |
| Sin modificador | En un módulo explícito se limita al paquete. Los archivos sin módulo mantienen las convenciones anteriores. |

Un archivo admite un único `module` y varios archivos pueden contribuir al mismo módulo. Las funciones de módulos distintos pueden tener el mismo nombre. Para llamarlas desde otro módulo usa `include nombre as alias` y `alias.funcion()`. Los [tipos y constantes](#type-namespaces) siguen la misma regla después de la versión 0.7.0. Los alias de módulos de la biblioteca estándar y paquetes externos conservan el ámbito compartido de la compilación. `public` por sí solo no crea una exportación de [ABI nativa](/es/guides/native-interop).

Prueba reemplazar `stock.reserve(12, 5)` por `stock.valid(5)` en una copia del programa. El compilador debe señalar el archivo del llamador con `VEL3043`. Los ciclos entre módulos producen `VEL3042`. Una operación inexistente en un módulo importado produce `VEL3044`.

## Repetir un nombre de tipo en varios módulos {#type-namespaces}

::: info Después de Vela 0.7.0
Esta sección necesita una CLI compilada desde el código actual. La versión 0.7.0 exige que los nombres de tipos y constantes sean únicos en la compilación, y su etiqueta no incluye este ejemplo.
:::

El paquete `examples/packages/orders` tiene dos registros llamados `Item`. Uno es una línea de un pedido y el otro cuenta las unidades de un estante del almacén. Cada módulo declara además su propio `Status` y su propio `LIMIT`.

<<< @/../examples/packages/orders/src/sales/orders.vela

<<< @/../examples/packages/orders/src/warehouse/stock.vela

El módulo `checkout` importa los dos y nombra cada tipo con su alias.

<<< @/../examples/packages/orders/src/checkout.vela

<<< @/../examples/packages/orders/src/main.vela

<<< @/../examples/packages/orders/tests/checkout.vela

~~~powershell
dotnet $vela run examples/packages/orders
dotnet $vela test examples/packages/orders
~~~

El programa imprime el total en centavos, el estante y la suma de los dos límites. Las tres pruebas terminan correctamente.

~~~text
9980
Item { product = Keyboard, units = 7 }
110
~~~

| Escribes | El compilador usa |
| --- | --- |
| `Item` en un módulo que lo declara | Esa declaración, aunque una importación exporte otro `Item`. |
| `Item` si lo exporta una sola importación | La declaración importada. |
| `Item` si lo exportan dos importaciones | Ninguna. `VEL3050` sugiere `orders.Item` y `stock.Item`. |
| `stock.Item`, `stock.LIMIT`, `stock.Status.SoldOut` | La declaración del módulo al que apunta el alias. |
| `case Accepted` o `case Status.Accepted` | El enum del valor del `match`. El módulo es opcional. |
| `calendar.Date` | El `Date` que declara `calendar`. Fuera de ese módulo, `Date` a secas sigue siendo el tipo integrado. |

En una copia, sustituye `stock.Item("Keyboard", 7)` por `Item("Keyboard", 7)` en `main.vela`. El primer error es `VEL3050`. Un tipo `private` no provoca ambigüedad en otros archivos. Dos tipos con el mismo nombre en un módulo producen `VEL3000`. Los esquemas OpenAPI usan `modulo.Nombre` como título solo para los nombres que comparten varios módulos.

## Verificar varios proyectos

El archivo `examples/packages/vela.workspace.json` agrupa el inventario, los [pedidos](#type-namespaces) y la [API de tareas](./tareas).

<<< @/../examples/packages/vela.workspace.json

~~~powershell
dotnet $vela workspace check examples/packages
dotnet $vela workspace test examples/packages
dotnet $vela workspace build examples/packages --mode framework-dependent
~~~

Los miembros se procesan secuencialmente en el orden declarado. Cada paquete conserva su manifiesto, su bloqueo, su directorio de trabajo y su salida. Usa rutas relativas separadas por `/`. El comando rechaza rutas absolutas, enlaces, segmentos `..` y nombres de paquete duplicados. Un fallo de compilación o de pruebas en un miembro hace fallar el comando.
