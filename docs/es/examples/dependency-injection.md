---
title: "Raíz de composición con inyección de dependencias"
description: "Configura interfaces, ámbitos y servicios con clave."
---

# Raíz de composición con inyección de dependencias

En `examples/dependency-injection.vela` el registro relaciona la interfaz con su implementación. El constructor primario de `FriendlyGreeter` pide un `IClock`.

```vela
include vela.core;
include vela.core.di as di;

interface IClock { fn label() -> Text; }
class FakeClock() implements IClock {
    fn label() -> Text { return "2026-01-01"; }
}

interface IGreeter { fn greet(name: Text) -> Text; }
class FriendlyGreeter(clock: IClock, suffix: Text = "!") implements IGreeter {
    fn greet(name: Text) -> Text {
        return "[" + clock.label() + "] Hello, " + name + suffix;
    }
}

class RequestContext() {
    fn marker() -> Text { return "request"; }
}

fn main() -> Int {
    let services = di.create_collection();
    di.add_singleton<IClock, FakeClock>(services);
    di.add_transient<IGreeter, FriendlyGreeter>(services);
    di.add_scoped<RequestContext>(services);
    di.add_keyed_singleton_instance<Text>(services, "banner", "Welcome");

    let provider = di.build_provider(services, true);
    let scope = di.create_scope(provider);
    let scoped_provider = di.scope_provider(scope);
    let greeter = di.get_required<IGreeter>(scoped_provider);
    let first_context = di.get_required<RequestContext>(scoped_provider);
    let second_context = di.get_required<RequestContext>(scoped_provider);

    print(di.get_required_keyed<Text>(scoped_provider, "banner"));
    print(greeter.greet("Ada"));
    print(first_context == second_context);
    di.dispose_scope(scope);
    di.dispose(provider);
    return 0;
}
```

La salida muestra la composición y la identidad de los servicios.

```text
Welcome
[2026-01-01] Hello, Ada!
True
```

- `suffix` tiene un valor predeterminado. Registrar un servicio `Text` sin clave sustituye ese valor.
- `RequestContext` conserva la identidad dentro del mismo ámbito. Resolverlo desde el proveedor raíz produce un error.
- Una instancia de `Text` con clave solo se usa cuando se solicita esa clave.
- `build_provider(..., true)` valida el grafo de constructores automáticos antes de crear servicios.

La [guía de DI](/es/guides/dependency-injection) explica las fábricas, la resolución múltiple, AnyKey, la liberación de recursos y las dependencias cautivas.

Siguiente paso · [Crear una API con Swagger](/es/examples/swagger-api).
