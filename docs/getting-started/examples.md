---
title: First projects with Vela
description: Run a console test, start an API and select one of eight templates.
---

# First projects with Vela

These two exercises use the [installed 0.7.0 distribution](./install). Open an empty directory. For multi-file projects with migrations, native clients and automated checks, use [the complete example collection](../examples/).

## Test a console application {#console}

~~~sh
vela --version
vela doctor
vela new console Hello
vela check Hello
vela test Hello
vela run Hello
~~~

Expect one passing test and `Hello, Vela!`. Open `Hello/src/main.vela`. In `main` change only the argument of `greet` to `"Ada"`. Run the last two commands again. The test stays green and the output changes to `Hello, Ada!`.

## Send the first HTTP request {#api}

~~~sh
vela new api Orders
vela run Orders
~~~

Keep the terminal open. Visit [Swagger](http://127.0.0.1:8080/swagger) or run these commands in a second PowerShell session.

~~~powershell
$url = 'http://127.0.0.1:8080'
(Invoke-RestMethod "$url/health").ok
$body = @{ item = 'book'; quantity = 2 } | ConvertTo-Json
$order = Invoke-RestMethod "$url/echo" -Method Post -ContentType 'application/json' -Body $body
$order.quantity
~~~

Expect `True` and `2`. Press Ctrl+C in the first terminal. This starter echoes the request and includes no automated tests. For persistence, tests, DI and typed errors, continue with the [Tasks API on port 8081](../overview/tareas).

## Choose a template {#templates}

| Create | First check | Complete guide |
| --- | --- | --- |
| `vela new console Hello` | `vela test Hello` | [Language basics](../examples/language-lab) |
| `vela new api Orders` | `vela run Orders` | [HTTP services](../examples/network-services) |
| `vela new library MathKit` | `vela build MathKit` | [C client](../examples/native-library) |
| `vela new package Labels` | `vela test Labels` | [Source libraries](../examples/project-tools#packages) |
| `vela new gui Editor` | `vela run Editor` | [Desktop windows](../examples/desktop) |
| `vela new app Stock` | `vela build Stock --target web` | [Desktop, web and Android](../overview/platforms#app) |
| `vela new kernel Terminal` | `vela build Terminal --target kernel-x86` | [Experimental kernel](../overview/platforms#kernel) |
| `vela new realtime Filter` | `vela build Filter --target realtime-avr` | [Simulated controller](../overview/platforms#time) |

Each row is independent. Skip creation for names you already used. Check [platform prerequisites](../overview/platforms) before the web, kernel and device builds.
