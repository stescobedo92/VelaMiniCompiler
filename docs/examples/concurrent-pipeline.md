---
title: Concurrent pipeline
description: Two producers coordinate through a bounded channel and a mutex inside a task group.
---

# Concurrent pipeline

Two producers send through a bounded channel while a mutex serializes the
critical section, and a task group guarantees both finish (or fail together)
before the consumer reads. This program prints `42` on every run.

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

Concepts, in order of appearance:

1. `concurrent.create()` mints the root `Cancellation` token every await
   point observes.
2. `Channel<Int>(2)` is bounded: `try_send` would rather report than block,
   and `receive_async` awaits under cancellation.
3. The task group owns its spawns: the first failure cancels the sibling, and
   `task_group_join_async` never returns with work still running.
4. The mutex is an ordinary value passed into the closures that share it.

The [concurrency guide](/guides/concurrency) documents reader/writer locks
and `sleep_async` on top of the same primitives.

Next: [publish and consume a package](/examples/package-flow).
