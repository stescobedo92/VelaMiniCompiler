---
title: "Concurrencia estructurada"
description: "Comunica tareas mediante canales tipados y controla su ciclo de vida y cancelación."
---

# Concurrencia estructurada

Vela combina canales `Channel<T>`, grupos que controlan la duración de las tareas y una señal `Cancellation` explícita para cada punto de espera.

Para repartir un cálculo entre los núcleos del procesador, usa un [bucle paralelo](./parallel). En él, el compilador encuentra los cambios que comparten dos iteraciones.

```vela
include vela.core;
include vela.concurrent as concurrent;

async fn main() -> Int {
    let cancellation = concurrent.create();
    let channel = Channel<Int>(2);
    let group = concurrent.task_group_create(cancellation);
    let mutex = concurrent.mutex_create();
    concurrent.task_group_spawn(group, fn() -> Void {
        concurrent.mutex_lock(mutex);
        channel.try_send(20);
        concurrent.mutex_unlock(mutex);
    });
    concurrent.task_group_spawn(group, fn() -> Void {
        concurrent.mutex_lock(mutex);
        channel.try_send(22);
        concurrent.mutex_unlock(mutex);
    });
    await concurrent.task_group_join_async(group, cancellation);
    var total = channel.try_receive().value;
    total += await channel.receive_async(cancellation);
    channel.close();
    print(total);
    return 0;
}
```

El programa imprime `42`.

## Canales {#channels}
Una capacidad positiva limita `Channel<T>(capacity)`. En los demás casos el canal no tiene límite. `try_send` y `try_receive` regresan de inmediato y la recepción devuelve un valor opcional. `send_async` y `receive_async` esperan con cancelación. `close` señala el final del flujo.

::: info Desde Vela 0.8.0
`next_async` es la forma más sencilla de leer un canal completo. Espera un valor y no devuelve ninguno cuando el canal está cerrado y vacío, así que el bucle termina sin una excepción.
:::

```vela
var next = await channel.next_async(cancellation);
while next.has_value {
    print(next.value);
    next = await channel.next_async(cancellation);
}
```

## Grupos de tareas {#task-groups}
Cada grupo parte de una señal de cancelación superior. El primer fallo cancela a las tareas hermanas. `task_group_join_async` espera a que todas terminen antes de devolver el control.

## Bloqueos y pausas {#locks-and-sleep}
`vela.concurrent` ofrece `mutex_create`, `mutex_lock`, `mutex_try_lock`, `mutex_unlock`, bloqueos para lectores y escritores y `sleep_async(ms, cancellation)`. Pasa los bloqueos a las funciones que comparten el estado.

Las tareas que esperan un mutex no lo reciben en el orden en que llegaron. Una tarea en marcha puede tomarlo antes que otra que tiene que despertar. Para que una tarea muy activa no se quede con él, a veces `mutex_unlock` lo entrega directamente a una de las que esperan. Esto ocurre como mucho una vez cada diez milisegundos, porque es más lento.

## Compartir datos entre tareas {#share-data}

Dos tareas solo pueden usar la misma variable, campo o colección cuando algo las ordena. Elige una de estas formas:

- **Da a cada tarea sus propios datos.** Las variables declaradas dentro de la lambda pertenecen a una sola tarea.
- **Envía los datos.** Después de `try_send` o `send_async`, solo el receptor usa el valor.
- **Protégelos con un mutex.** Toma el bloqueo en cada lectura y en cada escritura.
- **Espera a las tareas.** Después de `task_group_join_async`, todo lo que escribieron es visible.

Este programa usa las cuatro. Los trabajadores suman sus propios pedidos y toman el bloqueo una vez para añadir el resultado:

<<< @/../examples/shared-state.vela{vela}

Salida: `1000 orders, total 1001000`.

Sin el mutex, dos trabajadores podrían leer el mismo total y se perdería un resultado. El compilador no detecta este error en una tarea. Sí lo hace en un [bucle paralelo](./parallel#rules), así que elige uno cuando todas las tareas hacen el mismo cálculo. Los [contratos del lenguaje](/es/language/specification#memory) enumeran todas las operaciones que ordenan dos tareas.

Consulta el [ejemplo de productores y consumidores](/es/examples/concurrent-pipeline).
