---
title: Ejemplos de Vela
description: Encuentra programas completos por tarea y ejecútalos con Vela 0.12.0. Compara salidas, diagnósticos previstos y requisitos de cada plataforma.
---

<script setup>
import ExampleFinder from '../../.vitepress/theme/ExampleFinder.vue'
</script>

# Ejemplos de Vela

Elige qué quieres construir. Cada guía incluye código, comandos y una forma de comprobar el resultado. Busca por tarea, característica del lenguaje o plataforma. [Descarga los ejemplos](#setup) o [empieza con un archivo](#lessons).

<ExampleFinder />

## Descargar los ejemplos de 0.12.0 {#setup}

Instala la [distribución completa de Vela](../getting-started/install) y el SDK que indica [global.json](https://github.com/stescobedo92/VelaMiniCompiler/blob/v0.12.0/global.json). Usa un directorio nuevo para experimentar. El instalador aporta las herramientas. Esta copia del repositorio incluye el código, los manifiestos, las migraciones, los clientes de prueba y las dependencias locales de las guías.

~~~sh
git clone --branch v0.12.0 https://github.com/stescobedo92/VelaMiniCompiler.git Vela-0.12.0
cd Vela-0.12.0
vela --version
vela doctor
vela run examples/hello.vela
~~~

Deberías ver `vela 0.12.0`, el runtime y sus adaptadores, y por último `Hello, Vela!`. También puedes [descargar el ZIP del código](https://github.com/stescobedo92/VelaMiniCompiler/archive/refs/tags/v0.12.0.zip) y abrir la carpeta descomprimida. Las pruebas de compatibilidad histórica requieren el historial de Git. Si tu CLI es anterior, [compila una copia local](../overview/modulos#preparar-la-cli) y sustituye `vela` por `dotnet $vela`.

Empieza cada ejercicio en la raíz del repositorio salvo que el primer paso cambie de carpeta. `vela check` comprueba el código, `vela test` ejecuta las pruebas y `vela run` llama a `main`. Los destinos nativos y de dispositivos requieren [herramientas adicionales](../overview/platforms).

## Lecciones paso a paso {#lessons}

### Nivel inicial {#beginner}

| Ejemplo | Qué aprenderás |
| --- | --- |
| [Saludo y flujo de control](/es/examples/hello-control-flow) | Variables, bucles, `switch` y recursión |
| [Registros, enumeraciones y match](/es/examples/records-enums-match) | Tipos con datos, `Option`, `Result` y patrones exhaustivos |
| [Colecciones avanzadas](/es/examples/advanced-collections) | `OrderedMap`, `MultiMap`, `LruCache`, `Trie` y `UnionFind` |
| [Informe JSON](/es/examples/json-file-report) | Archivos, JSON y constructores primarios |

### Nivel intermedio {#intermediate}

| Ejemplo | Qué aprenderás |
| --- | --- |
| [Notas con SQLite](/es/examples/sqlite-notes) | Parámetros `$1…$n` y almacenamiento del texto como datos |
| [Controlar los fallos](/es/guides/failures) | Una clave repetida, un archivo que falta, un servidor que no responde y un `assert` que no se cumple |
| [API REST con autorización](/es/examples/rest-api) | Rutas Kestrel, cabeceras y cliente local |
| [API con Swagger](/es/examples/swagger-api) | Interfaz integrada, OpenAPI, ejemplos y esquema Bearer |
| [Procesamiento concurrente](/es/examples/concurrent-pipeline) | Canales, grupos, mutex y cancelación |

### Nivel avanzado {#advanced}

| Ejemplo | Qué aprenderás |
| --- | --- |
| [Publicar y consumir un paquete](/es/examples/package-flow) | Buscar, agregar, actualizar y quitar bibliotecas de código fuente |
| [Formulario](/es/examples/gui-form) | Avalonia y ejecución sin pantalla |
| [Inyección de dependencias](/es/examples/dependency-injection) | Ciclos de vida, constructores, ámbitos y claves |
| [Ventana con pestañas y árbol](/es/examples/gui-workspace) | Paneles, pestañas, árbol, temporizadores y composición |
| [Biblioteca nativa y cliente C](/es/examples/native-library) | `public ffi fn`, biblioteca compartida y consumo desde C |
| [Depurar un programa](/es/examples/debug-session) | Puntos de interrupción, variables y evaluación con `vela-dap` |

La [galería](/es/getting-started/examples) incluye programas de eco TCP, atributos, contratos, genéricos y una interfaz de escritorio completa.
