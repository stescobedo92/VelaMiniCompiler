---
title: Structured concurrency
description: Typed channels, task groups, mutexes, reader/writer locks, and cooperative cancellation.
---

# Structured concurrency

Vela concurrency is built around three pieces: typed `Channel<T>` values for
communication, task groups that own the lifetime of spawned work, and an
explicit `Cancellation` token that flows to every await point.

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

Output: `42`.

## Channels

`Channel<T>(capacity)` is bounded when the capacity is positive and unbounded
otherwise. `try_send`/`try_receive` never block (receive returns an option),
`send_async`/`receive_async` await capacity under cancellation, and `close`
ends the stream so receivers finish deterministically.

## Task groups

A task group is created from a parent cancellation token. The first failure
inside the group cancels its siblings, and `task_group_join_async` waits for
every spawned item before returning, so background work cannot outlive the
scope that created it.

## Locks and sleep

`vela.concurrent` also provides `mutex_create`/`mutex_lock`/`mutex_try_lock`/
`mutex_unlock`, reader/writer locks, and `sleep_async(ms, cancellation)`.
Locks are explicit values: pass them to the closures that share state instead
of relying on ambient synchronization.

See the [concurrent pipeline example](/examples/concurrent-pipeline) for a
producer/consumer shape built from these pieces.
