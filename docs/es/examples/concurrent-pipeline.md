---
title: "Procesamiento concurrente"
description: "Coordina productores mediante un canal acotado, un mutex y un grupo de tareas."
---

# Procesamiento concurrente

Dos productores escriben en un canal de capacidad limitada. Un mutex protege la sección crítica. El grupo de tareas garantiza que ambos terminen o fallen juntos antes de la lectura del consumidor. El programa imprime `42` en cada ejecución.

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

```powershell
vela run concurrent-pipeline.vela
```

1. `concurrent.create()` crea la señal de cancelación que observa cada espera.
2. `Channel<Int>(2)` tiene dos posiciones. `try_send` informa si no se puede enviar de inmediato y `receive_async` espera con cancelación.
3. El grupo controla las tareas que crea. El primer fallo cancela la otra tarea y `task_group_join_async` espera a que ambas terminen.
4. Las funciones que comparten el mutex lo capturan como cualquier otro valor.

La [guía de concurrencia](/es/guides/concurrency) explica los bloqueos de lectura y escritura y `sleep_async`.

Siguiente paso · [Publicar y consumir un paquete](/es/examples/package-flow).
