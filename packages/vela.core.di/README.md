# vela.core.di

Dependency injection with singleton, scoped, transient and keyed services.

```vela
include vela.core.di as di;

interface IClock {
    fn now() -> Text;
}

class FixedClock() implements IClock {
    fn now() -> Text {
        return "2026-01-01";
    }
}

fn main() -> Void {
    let services = di.create_collection();
    di.add_singleton<IClock, FixedClock>(services);
    let provider = di.build_provider(services, true);
    print(di.get_required<IClock>(provider).now());
    di.dispose(provider);
}
```

The compiler contains this module, so a program can use it **without installing a package**. This package has the reference of the module in Vela 0.12.0 and no code. Installing it changes nothing in your program. It needs Vela 0.8.0 or later.

## Functions

| Function |
| --- |
| `di.create_scope(ServiceProvider) -> ServiceScope` |
| `di.scope_provider(ServiceScope) -> ServiceProvider` |
| `di.dispose(ServiceProvider) -> Void` |
| `di.dispose_scope(ServiceScope) -> Void` |

The guide explains the arguments of these functions: `di.create_collection`, `di.build_provider`, `di.build_provider_with_options`, `di.add_singleton`, `di.add_scoped`, `di.add_transient`, `di.add_keyed_singleton`, `di.add_keyed_scoped`, `di.add_keyed_transient`, `di.add_singleton_factory`, `di.add_scoped_factory`, `di.add_transient_factory`, `di.add_keyed_singleton_factory`, `di.add_keyed_scoped_factory`, `di.add_keyed_transient_factory`, `di.try_add_singleton_factory`, `di.try_add_scoped_factory`, `di.try_add_transient_factory`, `di.add_singleton_instance`, `di.add_keyed_singleton_instance`, `di.get_required`, `di.try_get`, `di.get_all`, `di.get_required_keyed`, `di.try_get_keyed`, `di.get_all_keyed`.

Read the [guide with complete examples](https://stescobedo92.github.io/VelaMiniCompiler/guides/dependency-injection.html).
