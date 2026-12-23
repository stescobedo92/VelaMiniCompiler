# Receipt text

Prices in cents as text, and lines aligned in columns.

```vela
include examples.receipt as receipt;

fn main() -> Int {
    print(receipt.line("Coffee", 250, 20));
    return 0;
}
```

Prints `Coffee .........2.50`.

| Function | Result |
| --- | --- |
| `receipt.price(cents)` | `1250` becomes `12.50` |
| `receipt.line(name, cents, width)` | The name, dots and the price, `width` characters long |
