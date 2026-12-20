---
title: "Inyección de dependencias"
description: "Configura servicios por constructor, fábricas, ámbitos y claves con vela.core.di."
---

# Inyección de dependencias

`vela.core.di` sigue el modelo de composición de Microsoft.Extensions.DependencyInjection.

1. Registra abstracciones e implementaciones en una colección mutable en la raíz de composición.
2. Construye el proveedor raíz inmutable a partir de una copia de la colección.
3. Declara las dependencias en el constructor primario de cada clase.
4. Resuelve los puntos de entrada desde la raíz o un ámbito. Mantén la lógica de negocio independiente del contenedor.

El compilador convierte los registros automáticos en fábricas tipadas sin reflexión. Esto facilita el recorte y la publicación Native AOT.

## Una raíz de composición completa {#a-complete-composition-root}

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

El constructor primario de `FriendlyGreeter` define su contrato. La aplicación le entrega el reloj.

## Formas de registro {#registration-forms}

| Forma | Ejemplo | Uso |
| --- | --- | --- |
| Constructor automático | `di.add_scoped<IOrders, Orders>(services)` | La clase declara todas las dependencias en su constructor primario |
| Clase concreta | `di.add_singleton<AppCache>(services)` | El servicio coincide con su implementación |
| Fábrica | `di.add_singleton_factory<IConfig>(services, fn(provider: ServiceProvider) -> IConfig { ... })` | La creación requiere configuración, un registro, un recurso o lógica condicional |
| Instancia existente | `di.add_singleton_instance<Text>(services, "prod")` | La raíz de composición controla el objeto |
| Con clave | `di.add_keyed_transient<IStorage, DiskStorage>(services, "disk")` | Se elige una implementación por nombre |
| Fábrica condicional | `di.try_add_scoped_factory<...>(...)` | La biblioteca registra un valor solo si falta el servicio |

Quien aporta una instancia externa conserva la responsabilidad de liberarla. El contenedor administra las instancias creadas por fábricas y constructores automáticos.

## Ciclos de vida {#lifetimes}

| Ciclo | Creación | Dónde se conserva | Uso habitual |
| --- | --- | --- | --- |
| Singleton | Una vez por proveedor raíz, bajo demanda | Raíz | Cachés seguras para concurrencia, relojes, configuración y clientes compartidos |
| Scoped | Una vez por ámbito | Ámbito que lo resuelve | Contexto de petición o unidad de trabajo |
| Transient | En cada resolución | Sin caché | Comandos y manejadores sin estado |

La creación de un singleton admite acceso concurrente. Su fábrica recibe siempre el proveedor raíz, incluso durante la primera resolución dentro de un ámbito. Esto evita capturar accidentalmente el estado de una operación breve.

## Ámbitos {#scopes}

```vela
let scope = di.create_scope(provider);
let scoped_provider = di.scope_provider(scope);
let context = di.get_required<RequestContext>(scoped_provider);
di.dispose_scope(scope);
```

Por defecto se rechaza resolver un servicio scoped desde la raíz. También se rechaza que un singleton capture un servicio scoped directa o indirectamente. `di.build_provider_with_options(services, false, false)` permite desactivar las validaciones. Conviene mantenerlas, pues sin ellas los servicios scoped obtenidos en la raíz pueden durar toda la aplicación.

## Parámetros de constructor {#constructor-parameters}

- Una dependencia obligatoria se resuelve como `get_required`.
- `Option<T>` recibe el resultado de `try_get<T>` y puede estar vacío.
- `List<T>` recibe todos los registros de `T` en orden.
- Si hay un valor predeterminado, solo se evalúa cuando falta el registro.
- `ServiceProvider` recibe el proveedor responsable de la creación. Resérvalo para fábricas e infraestructura.

Los valores primitivos y la configuración necesitan registro o valor predeterminado. Para un parámetro `port: Int` suele convenir una fábrica o un objeto de configuración tipado.

## Resolución {#resolution}

| Llamada | Si falta el servicio | Si existe |
| --- | --- | --- |
| `di.get_required<T>(provider)` | Error con la cadena de resolución | Último registro |
| `di.try_get<T>(provider)` | `Option<T>` vacío | Último registro |
| `di.get_all<T>(provider)` | Lista vacía | Todos en orden |
| `di.get_required_keyed<T>(provider, key)` | Error | Último con la clave exacta |
| `di.try_get_keyed<T>(provider, key)` | Opción vacía | Último con la clave exacta |
| `di.get_all_keyed<T>(provider, key)` | Lista vacía | Todos con la clave exacta |

El runtime admite el valor especial `AnyKey` de Microsoft DI. Como registro, sirve de alternativa para una clave desconocida. Al solicitar todos los servicios con esa clave se devuelven todos los registros con clave. Usarlo para una resolución individual produce un error. La API de Vela expone claves de texto.

## Validación al construir {#build-validation}
El segundo argumento de `build_provider` activa la validación del grafo automático.

```vela
let provider = di.build_provider(services, true);
```

Detecta dependencias obligatorias ausentes, ciclos de constructores y dependencias cautivas sin ejecutar fábricas. Las resoluciones manuales de una fábrica se comprueban al invocarla. El runtime también detecta ciclos, acceso a servicios scoped desde la raíz, dependencias cautivas y resultados nulos de fábricas.

## Liberación de recursos {#disposal}

- La raíz libera los singleton y los transient que crea.
- Cada ámbito libera sus servicios scoped y transient.
- Los objetos se liberan en orden inverso al de creación.
- Al liberar la raíz se cierran primero los ámbitos pendientes.

Llama a `di.dispose_scope(scope)` al terminar una operación y a `di.dispose(provider)` antes de salir.

## Recomendaciones de diseño {#design-guidance}

- Centraliza el registro cerca de `main` y solicita dependencias explícitas en el dominio.
- Prefiere interfaces para infraestructura intercambiable y clases concretas para colaboradores internos sencillos.
- Evita E/S en constructores. Inicia el trabajo en un método de ciclo de vida.
- Evita resolver servicios scoped en constructores o fábricas singleton.
- Agrupa primitivas y booleanos en objetos de configuración o usa una fábrica.
- Completa los registros antes de construir el proveedor. Cada proveedor conserva su propia copia.

La API actual requiere registrar cada tipo genérico cerrado o proporcionar su fábrica tipada. Los registros genéricos abiertos y las fábricas asíncronas están pendientes.

Prueba el [ejemplo completo de DI](https://github.com/stescobedo92/VelaMiniCompiler/blob/master/examples/dependency-injection.vela) o revisa la [API con repositorio inyectado](/es/overview/tareas).
