---
title: Structured concurrency
description: Typed channels, task groups, mutexes, reader/writer locks, and cooperative cancellation.
---

# Structured concurrency

Vela concurrency is built around three pieces: typed `Channel<T>` values for
communication, task groups that own the lifetime of spawned work, and an
explicit `Cancellation` token that flows to every await point.

To divide a calculation between the cores of the processor, use a [parallel loop](./parallel). There, the compiler finds the changes that two iterations share.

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

::: info Since Vela 0.8.0
`next_async` is the simplest way to read a whole channel. It waits for a value and returns nothing when the channel is closed and empty, so the loop ends without an exception.
:::

```vela
var next = await channel.next_async(cancellation);
while next.has_value {
    print(next.value);
    next = await channel.next_async(cancellation);
}
```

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

Tasks that wait for a mutex do not get it in the order in which they arrived. A
task that is running can take it before one that has to wake up. So that a busy
task cannot keep it for itself, a release sometimes gives the mutex directly to
one that waits. This happens once every ten milliseconds at most, because it is slower.

## Share data between tasks {#share-data}

Two tasks may use the same variable, field or collection only when something orders them. Choose one of these ways:

- **Give each task its own data.** Variables declared inside the lambda belong to one task.
- **Send the data.** After `try_send` or `send_async`, only the receiver uses the value.
- **Protect it with a mutex.** Take the lock for every read and every write.
- **Wait for the tasks.** After `task_group_join_async`, everything that they wrote is visible.

This program uses all four. The workers add up their own orders, and take the lock once to add the result:

<<< @/../examples/shared-state.vela{vela}

Output: `1000 orders, total 1001000`.

Without the mutex, two workers could read the same total and one result would be lost. The compiler does not detect this error in a task. It does in a [parallel loop](./parallel#rules), so prefer one when every task does the same calculation. The [language contracts](/language/specification#memory) list every operation that orders two tasks.

See the [concurrent pipeline example](/examples/concurrent-pipeline) for a
producer/consumer shape built from these pieces.
