---
title: Dependency injection
description: Microsoft DI-style service registration, constructor injection, lifetimes, scopes, keyed services, validation, and disposal in vela.core.di.
---

# Dependency injection

`vela.core.di` follows the same composition model as Microsoft.Extensions.DependencyInjection:

1. Register abstractions and implementations on a mutable service collection at the composition root.
2. Build an immutable root provider from a snapshot of the collection.
3. Let classes declare dependencies as primary-constructor parameters.
4. Resolve application entry points from the root provider or from a scope—not from business logic scattered through the program.

The implementation is reflection-free. Automatic registrations are compiled into typed constructor factories, which keeps generated programs friendly to trimming and Native AOT.

## A complete composition root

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

fn main() -> Int {
    let services = di.create_collection();
    di.add_singleton<IClock, FakeClock>(services);
    di.add_transient<IGreeter, FriendlyGreeter>(services);

    let provider = di.build_provider(services, true);
    let greeter = di.get_required<IGreeter>(provider);
    print(greeter.greet("Ada"));
    di.dispose(provider);
    return 0;
}
```

`FriendlyGreeter` never constructs a clock and never asks a global container for one. Its primary constructor is the dependency contract.

## Registration forms

| Form | Example | Use it when |
| --- | --- | --- |
| Automatic constructor | `di.add_scoped<IOrders, Orders>(services)` | The implementation is a Vela class whose primary constructor declares all dependencies |
| Concrete automatic | `di.add_singleton<AppCache>(services)` | The service and implementation are the same class |
| Factory | `di.add_singleton_factory<IConfig>(services, fn(provider: ServiceProvider) -> IConfig { ... })` | Construction needs configuration, a record, a runtime handle, or conditional logic |
| Existing instance | `di.add_singleton_instance<Text>(services, "prod")` | The composition root already owns the object |
| Keyed | `di.add_keyed_transient<IStorage, DiskStorage>(services, "disk")` | Several implementations are selected by name |
| Try-add factory | `di.try_add_scoped_factory<...>(...)` | A library wants a default only when the application has not registered the service |

Singleton instances supplied from outside are externally owned: the provider does not dispose them. Instances created by factories and automatic constructors are container-owned.

## Lifetimes

| Lifetime | Created | Stored | Typical use |
| --- | --- | --- | --- |
| Singleton | Lazily, once per root provider | Root provider | Thread-safe caches, clocks, configuration, shared clients |
| Scoped | Once per scope | Resolving scope | Request context, unit-of-work state, per-operation state |
| Transient | Every resolution | Not cached | Lightweight commands, handlers, stateless workers |

Singleton creation is thread-safe. A singleton factory always receives the root provider, even when the first resolution happens inside a scope. That rule prevents a long-lived singleton from accidentally capturing short-lived scoped state.

## Scopes

```vela
let scope = di.create_scope(provider);
let scoped_provider = di.scope_provider(scope);
let context = di.get_required<RequestContext>(scoped_provider);
di.dispose_scope(scope);
```

Resolving a scoped service from the root throws by default. A singleton that directly or transitively consumes a scoped service is a captive dependency and also throws. `di.build_provider_with_options(services, false, false)` mirrors Microsoft DI's ability to disable scope validation, but applications should keep validation on; without it, scoped services resolved from root behave like root-owned services.

## Constructor parameters

Automatic construction handles four parameter shapes specially:

- A required service is resolved with `get_required` semantics.
- An `Option<T>` receives `try_get<T>` and may be empty.
- A `List<T>` receives every registration for `T`, in registration order.
- A parameter with a Vela default value resolves a registered service when present and evaluates the default only when no registration exists.
- A `ServiceProvider` parameter receives the provider that owns the current creation. Prefer explicit dependencies; reserve this for factories and infrastructure adapters.

Primitive and configuration values still need an explicit registration or default. For example, a class with `port: Int` should normally be registered by factory or receive a typed configuration object rather than relying on an ambient `Int` service.

## Resolution

| Call | Missing service | Result |
| --- | --- | --- |
| `di.get_required<T>(provider)` | Throws with the resolution chain | Last registration |
| `di.try_get<T>(provider)` | Returns an empty `Option<T>` | Last registration |
| `di.get_all<T>(provider)` | Returns an empty list | Every registration in order |
| `di.get_required_keyed<T>(provider, key)` | Throws | Last exact-key registration |
| `di.try_get_keyed<T>(provider, key)` | Empty option | Last exact-key registration |
| `di.get_all_keyed<T>(provider, key)` | Empty list | Every exact-key registration |

At the runtime layer, keyed services also support Microsoft DI's `AnyKey` sentinel: an `AnyKey` registration is the fallback for an unknown key, querying `AnyKey` returns all keyed registrations, and using it for single resolution is an error. The Vela surface currently exposes text keys.

## Build validation

The second argument to `build_provider` enables graph validation for automatic registrations:

```vela
let provider = di.build_provider(services, true);
```

Validation reports missing required dependencies, circular constructor graphs, and singleton-to-scoped captive dependencies without invoking factories. Factory bodies are opaque to the graph, so dependencies resolved manually inside factories are checked when the factory runs. Runtime checks still detect circular resolution, scoped-from-root access, captive scoped consumption, and null factory results.

## Disposal

The container tracks disposable services it creates:

- Singletons and root-created transients are disposed by the root provider.
- Scoped services and scope-created transients are disposed by their scope.
- Disposal runs in reverse creation order.
- Disposing the root first disposes any scopes that are still open.

Call `di.dispose_scope(scope)` at the end of a logical operation and `di.dispose(provider)` before the process exits.

## Design guidance

- Register at one composition root near `main`; do not pass `ServiceProvider` through domain code as a service locator.
- Depend on interfaces for replaceable infrastructure and concrete classes for simple internal collaborators.
- Keep constructors cheap and free of I/O. Do starting work in an explicit lifecycle method.
- Avoid resolving scoped services inside singleton constructors or singleton factories.
- Avoid many boolean or primitive constructor parameters. Introduce a small configuration class or register with a factory.
- Do not register a mutable service collection after providers are built; providers use the snapshot taken by `build_provider`.

Open-generic registrations and asynchronous factories are not part of the current Vela surface. Register each closed generic type explicitly, or use a typed factory for the closed types your program actually resolves.

Next: run the complete [`dependency-injection.vela`](https://github.com/stescobedo92/VelaMiniCompiler/blob/feat/vela-0.5-features/examples/dependency-injection.vela) example.
