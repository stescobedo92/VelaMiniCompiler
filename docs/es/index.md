---
layout: home
hero:
  name: Vela
  text: Lenguaje y compilador nativo
  tagline: Crea aplicaciones de escritorio y API con comprobación de tipos, Native AOT, paquetes, servidor de lenguaje y depurador.
  actions:
    - theme: brand
      text: Primer programa
      link: /es/getting-started/first-program
    - theme: alt
      text: Panorama general
      link: /es/overview/
    - theme: alt
      text: Ver en GitHub
      link: https://github.com/stescobedo92/VelaMiniCompiler
    - theme: alt
      text: Instalar
      link: /es/getting-started/install
features:
  - icon: 🛡️
    title: Comprobaciones integradas
    details: Detecta problemas de aritmética, índices, conversiones y acceso a nulos con ubicaciones en el código. Los adaptadores admiten SQL parametrizado y control de credenciales HTTP.
  - icon: ⚙️
    title: Publicación Native AOT
    details: El compilador genera C# sobre un runtime compacto. Elige entre Native AOT, archivo único y una salida dependiente del framework.
  - icon: 🧩
    title: Módulos opcionales
    details: Importa los adaptadores que necesitas para interfaces gráficas, HTTP, Swagger, inyección de dependencias, GraphQL, gRPC, SQLite, PostgreSQL y JSON.
  - icon: 📦
    title: Paquetes y registros firmados
    details: Admite rutas locales, registros de código fuente .vlpkg con verificación TUF, gestión desde la CLI y un archivo vela.lock determinista.
  - icon: 🐞
    title: Servidor de lenguaje y depurador
    details: Navega y renombra símbolos con vela-lsp. Usa vela-dap para puntos de interrupción, ejecución paso a paso, inspección de variables y evaluación de solo lectura.
  - icon: 🚀
    title: Herramientas de desarrollo
    details: Crea proyectos de consola, API, bibliotecas, interfaces y paquetes con vela new. Comprueba, prueba, formatea, documenta y publica desde la terminal.
---

## ¿Por qué Vela? {#why-vela}

Vela combina una sintaxis con llaves, `match` exhaustivo, colecciones tipadas y concurrencia estructurada. El compilador genera C# y utiliza un runtime que admite recorte. Los adaptadores de interfaz, HTTP, gRPC y bases de datos se activan al importarlos. Así, un programa pequeño puede conservar un binario nativo compacto.

```vela
include vela.core.http as http;
include vela.core.console as console;

fn main() -> Int {
    let server = http.create_server("127.0.0.1", 8080);
    http.get(server, "/health", fn() -> Text {
        return "{\"ok\":true}";
    });
    console.write_line("Listening on http://127.0.0.1:8080");
    return http.run(server);
}
```

## Empezar en un minuto {#start-in-one-minute}

```powershell
vela new console hello
cd hello
vela test .
vela run .
```

## Qué incluye {#what-s-in-the-box}

- **Lenguaje.** Registros, clases con constructores primarios, enumeraciones con datos, genéricos con restricciones, lambdas, async/await, contratos y funciones `@test`.
- **CLI.** `check`, `run`, `test --coverage`, `fmt`, `doc`, `watch`, `new`, `build`, `targets` y `clean`.
- **Paquetes.** Flujos locales, bibliotecas de código fuente y galería con `vela.lock`.
- **Herramientas.** `vela-lsp`, `vela-dap`, formateador y generador de documentación.
- **Interoperabilidad.** Exportaciones nativas `public ffi fn` con ABI v3 e importaciones tipadas.

## Aprender con ejemplos {#learn-by-example}

Los [tutoriales](/es/examples/) van desde un saludo hasta colecciones avanzadas, SQLite, rutas REST con Swagger, inyección de dependencias, procesos concurrentes, publicación de paquetes, ventanas, llamadas desde C y depuración.

::: info Estado del proyecto
Vela es experimental. Consulta el [estado de soporte y las pruebas reproducibles](/es/overview/support) para distinguir la versión publicada de los cambios de desarrollo.
:::
