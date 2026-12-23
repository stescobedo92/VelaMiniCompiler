---
title: "Concurrencia estructurada"
description: "Comunica tareas mediante canales tipados y controla su ciclo de vida y cancelación."
---

# Concurrencia estructurada

Vela combina canales `Channel<T>`, grupos que controlan la duración de las tareas y una señal `Cancellation` explícita para cada punto de espera.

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

::: info Después de Vela 0.7.0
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

Consulta el [ejemplo de productores y consumidores](/es/examples/concurrent-pipeline).
