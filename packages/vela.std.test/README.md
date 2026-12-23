# vela.std.test

Comparisons with a clear message, and tests that try many generated values.

```vela
include vela.std.test as test;

@test
fn adds() -> Void {
    test.equal_int(4, 2 + 2, "sum");
}

@test
fn order_does_not_matter() -> Void {
    test.forall_int(42L, 100, 0, 1000, fn(value: Int) -> Bool { return value + 1 == 1 + value; }, "sum");
}
```

Run them with `vela test`.

| Function | Result |
| --- | --- |
| `test.equal_int(expected, actual, name)`, `test.equal_text(...)` | Fails and names the comparison when the values differ |
| `test.forall_int(seed, iterations, min, max, property, name)` | Tries a property with generated numbers and reports a small one that fails |
| `test.forall_text(seed, iterations, max_length, property, name)` | The same with lower-case text |
| `test.start_timer()`, `test.assert_elapsed(start, end, name)` | Checks that time went forward |
