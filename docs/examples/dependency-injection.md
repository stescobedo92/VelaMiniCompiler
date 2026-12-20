---
title: Dependency injection composition root
description: Singleton, scoped, transient, automatic constructor injection, and a keyed instance in one program.
---

# Dependency injection composition root

From `examples/dependency-injection.vela`. Registration is the only place that knows both an interface and its implementation. `FriendlyGreeter` simply asks for an `IClock` in its primary constructor.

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

Output:

```text
Welcome
[2026-01-01] Hello, Ada!
True
```

What to notice:

- `suffix` is optional because its constructor parameter has a default. Registering an unkeyed `Text` service would override that default.
- `RequestContext` is the same object inside one scope. Resolving it from the root provider would throw.
- The keyed `Text` instance does not become the default for every `Text` dependency.
- `build_provider(..., true)` validates automatic constructor graphs before the first service is created.

The [DI guide](/guides/dependency-injection) covers factories, multi-resolution, AnyKey, disposal, and captive dependencies.

Next: [a Swagger-enabled API](/examples/swagger-api).
