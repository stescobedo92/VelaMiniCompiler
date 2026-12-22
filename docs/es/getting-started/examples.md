---
title: Primeros proyectos con Vela
description: Ejecuta una prueba de consola, inicia una API y elige entre ocho plantillas.
---

# Primeros proyectos con Vela

Para estos dos ejercicios basta con la [distribución 0.7.0 instalada](./install). Abre un directorio vacío. Para proyectos con varios archivos, migraciones, clientes nativos y pruebas automatizadas, usa la [colección completa de ejemplos](../examples/).

## Probar una aplicación de consola {#console}

~~~sh
vela --version
vela doctor
vela new console Hello
vela check Hello
vela test Hello
vela run Hello
~~~

Espera una prueba aprobada y `Hello, Vela!`. Abre `Hello/src/main.vela`. Dentro de `main` cambia solo el argumento de `greet` por `"Ada"`. Repite los dos últimos comandos. La prueba sigue pasando y la salida cambia a `Hello, Ada!`.

## Enviar la primera petición HTTP {#api}

~~~sh
vela new api Orders
vela run Orders
~~~

Mantén abierta la terminal. Visita [Swagger](http://127.0.0.1:8080/swagger) o ejecuta estos comandos en otra sesión de PowerShell.

~~~powershell
$url = 'http://127.0.0.1:8080'
(Invoke-RestMethod "$url/health").ok
$body = @{ item = 'book'; quantity = 2 } | ConvertTo-Json
$order = Invoke-RestMethod "$url/echo" -Method Post -ContentType 'application/json' -Body $body
$order.quantity
~~~

Espera `True` y `2`. Pulsa Ctrl+C en la primera terminal. Esta plantilla devuelve la petición recibida y no incluye pruebas automatizadas. Para añadir persistencia, pruebas, DI y errores tipados, continúa con la [API de tareas en el puerto 8081](../overview/tareas).

## Elegir una plantilla {#templates}

| Crear | Primera comprobación | Guía completa |
| --- | --- | --- |
| `vela new console Hello` | `vela test Hello` | [Lenguaje](../examples/language-lab) |
| `vela new api Orders` | `vela run Orders` | [Servicios HTTP](../examples/network-services) |
| `vela new library MathKit` | `vela build MathKit` | [Cliente C](../examples/native-library) |
| `vela new package Labels` | `vela test Labels` | [Bibliotecas de código fuente](../examples/project-tools#packages) |
| `vela new gui Editor` | `vela run Editor` | [Ventanas de escritorio](../examples/desktop) |
| `vela new app Stock` | `vela build Stock --target web` | [Escritorio, web y Android](../overview/platforms#app) |
| `vela new kernel Terminal` | `vela build Terminal --target kernel-x86` | [Kernel experimental](../overview/platforms#kernel) |
| `vela new realtime Filter` | `vela build Filter --target realtime-avr` | [Controlador simulado](../overview/platforms#time) |

Cada fila es independiente. Omite la creación si ya usaste ese nombre. Revisa los [requisitos de plataforma](../overview/platforms) antes de compilar para web, kernel o dispositivos.
