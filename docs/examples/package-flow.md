---
title: Publish and consume a package
description: Scaffold a source-library package, find it in a registry, add it to an app, and keep it updated.
---

# Publish and consume a package

This walkthrough uses a local file registry, so every step works offline.
The same commands take the address of a server. To publish the library to one, follow
[Publish and consume packages](/guides/publish-packages).

## 1. Scaffold the library

```powershell
vela new package acme.math
cd acme.math
vela test .
```

The template already follows the export convention: consumers call
`math.greet(...)`, so the function is named with the package's last segment
as its prefix.

```vela
fn math_greet(name: Text) -> Text {
    return "Hello, " + name + "!";
}
```

## 2. Discover and add it from an app

```powershell
cd ..
vela new console demo
vela package search math --source file:///C:/registries/local
vela package add acme.math@^0.1.0 demo --source file:///C:/registries/local
```

`add` restores the newest allowed version into `~/.vela/cache`, writes the
dependency into `demo/vela.toml`, and rewrites `demo/vela.lock`:

```toml
[dependencies]
acme.math = { version = "^0.1.0", source = "file:///C:/registries/local" }
```

## 3. Consume it

```vela
include acme.math as math;

fn main() -> Int {
    print(math.greet("Ada"));
    return 0;
}
```

```powershell
vela run demo
```

Output: `Hello, Ada!`

## 4. Stay current

```powershell
vela package outdated demo
vela package update demo
vela package update acme.math --version ^1.0.0
vela package remove acme.math demo
```

`outdated` reports the declared range, the locked version, the newest
version the range allows, and the newest published version. On signed HTTP
registries every restore still flows through TUF verification — search
results never influence which version gets trusted, as the
[packages guide](/guides/packages) explains.

Next: [a desktop GUI form](/examples/gui-form).
