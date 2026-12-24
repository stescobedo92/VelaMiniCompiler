---
title: "Biblioteca estándar"
description: "Bibliotecas que se compilan desde el código fuente junto con tu aplicación."
---

# Biblioteca estándar

Los paquetes de `packages/` se compilan dentro de la aplicación. No requieren binarios nativos separados.

Elige `vela.core.http` para servidores, TLS, redirecciones, cabeceras y descargas por bloques. `vela.std.http` ofrece operaciones GET y POST sencillas sobre TCP sin cifrado. Para pruebas de propiedades, `vela.std.test` incluye `test_forall_int` y `test_forall_text`, con semilla reproducible y reducción de contraejemplos.

| Paquete | Ejemplo |
| --- | --- |
| `vela.std.cli` | [Leer `--name`, opciones y valores predeterminados](../examples/project-tools#cli) |
| `vela.std.config` | [Leer opciones tipadas con valores predeterminados](../examples/project-tools#config) |
| `vela.std.log` | [Añadir campos y emitir registros JSON](../examples/project-tools#config) |
| `vela.std.test` | [Verificar valores de configuración](../examples/project-tools#config) |
| `vela.std.http` | [Consultar un servidor local sin cifrado](../examples/network-services#tcp) |
| `vela.std.db.sqlite` | Nombres cortos para las funciones básicas de [`vela.core.sqlite`](../examples/sql-engines#sqlite), que además tiene consultas tipadas. |
