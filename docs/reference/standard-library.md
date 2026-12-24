---
title: Standard library
description: Source-linked vela.std.* packages.
---

# Standard library

Source packages under `packages/` compile with the application. They do not ship
as separate native binaries.

Prefer `vela.core.http` for servers and for TLS, redirect handling, response
headers, or streamed downloads. Keep `vela.std.http` for the small plaintext
GET/POST helpers over TCP. `vela.std.test` also provides deterministic
property-based helpers (`test_forall_int` and `test_forall_text`) with seeded
replay and counter-example shrinking.

| Package | Example |
| --- | --- |
| `vela.std.cli` | [Parse `--name`, defaults and flags](../examples/project-tools#cli) |
| `vela.std.config` | [Read typed settings with defaults](../examples/project-tools#config) |
| `vela.std.log` | [Attach fields and emit JSON logs](../examples/project-tools#config) |
| `vela.std.test` | [Assert configuration values](../examples/project-tools#config) |
| `vela.std.http` | [Call a local plaintext server](../examples/network-services#tcp) |
| `vela.std.db.sqlite` | Short names for the basic functions of [`vela.core.sqlite`](../examples/sql-engines#sqlite), which also has typed queries. |
