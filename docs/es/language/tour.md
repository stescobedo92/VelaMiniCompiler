---
title: "Recorrido por el lenguaje"
description: "Aprende los tipos, expresiones, patrones, genéricos, concurrencia y pruebas de Vela."
---

# Recorrido por el lenguaje

Vela usa llaves, constructores primarios obligatorios en clases, aritmética comprobada y `match` exhaustivo para enumeraciones, `Option` y `Result`.

```vela
record Point {
    x: Int;
    y: Int;
}

fn length_sq(p: Point) -> Int {
    return p.x * p.x + p.y * p.y;
}
```

- Tipos numéricos `Int`, `UInt`, `Long`, `Float`, `Double` y `Decimal`. Puedes escribir `0xFF`, `0b1010`, `1_000_000`, `1e-9` y sufijos `L`, `U`, `f`, `d` y `m`.
- Texto, booleanos y colecciones como `Text`, `Bool`, `List`, `Vector` y `HashMap`.
- Concurrencia mediante `async fn`, `await` y `Cancellation`.
- Importaciones como `include vela.core.<module> as alias;`.
- Lambdas como `fn(x: Int) -> Int { return x * x; }` de tipo `Fn<(Int), Int>`.
- Enumeraciones con datos, genéricos con restricciones y pruebas `@test`.

## Expresiones y flujo de control {#expressions-and-control-flow}

```vela
const LIMIT: Int = 60 * 60;

fn main() -> Void {
    var total: Int = 0;
    for i in 0..LIMIT step 5 {
        if i % 2 == 0 && i != 10 || i > 100 {
            total += i;
        }
    }

    let size: Text = if total > 1000 { "large" } else if total > 0 { "small" } else { "empty" };
    let found: Int? = some<Int>(7);
    let next: Int = match found {
        case Some(value) => value + 1,
        case None => 0,
    };

    print($"total={total} size={size} next={next}");
}
```

- `&&` y `||` usan cortocircuito, `!` niega y `%` calcula el resto truncado.
- `&`, `|`, `^`, `~`, `<<` y `>>` admiten `Int`, `UInt` y `Long` con precedencia similar a C. Los tres primeros también operan sobre `Bool` sin cortocircuito. El desplazamiento se valida.
- Las asignaciones compuestas `+=`, `-=`, `*=`, `/=`, `%=`, `&=`, `|=`, `^=`, `<<=` y `>>=` son instrucciones.
- Los mapas se recorren como tuplas con `for (key, value) in map { }`. `PriorityQueue` usa una instantánea ordenada y conserva sus elementos. `BitSet` recorre índices activos.
- `for i in a..b`, `a..=b` y `step n` se compilan a bucles sin asignaciones de memoria adicionales.
- `if … else if … else` es una instrucción o una expresión, por ejemplo `let x = if c { a } else { b };`. Una expresión `match` usa ramas `case patrón => valor`.
- `$"…{expression}…"` usa formato independiente de la configuración regional.
- `const` se evalúa en compilación y se sustituye en cada uso.

## Copiar un registro {#copy-a-record}

`with` copia un registro y cambia los campos que indiques. El original conserva sus valores, así que una función puede devolver un estado nuevo sin repetir todos los campos.

```vela
let home = Point(3, 4);
let moved = home with { x: 10 };   // Point(10, 4)
```

Los valores nuevos se evalúan en el orden en que los escribes. Para un registro anidado, usa otro `with` dentro. Un nombre que no es un campo produce `VEL3009`, y una clase o una estructura producen `VEL3002`. La palabra `with` sigue siendo válida como nombre en otros lugares.

::: info Después de Vela 0.7.0
`with` y el uso de una variante como función necesitan una CLI compilada con el código actual. Ejecuta `vela run examples/record-updates.vela` para probar ambos.
:::

## Enumeraciones con datos {#enums-with-data}

Las variantes admiten campos y argumentos posicionales o con nombre. `match` vincula campos por posición y comprueba que se manejen todas las variantes.

```vela
enum Shape {
    Circle(radius: Double),
    Rect(width: Double, height: Double),
    Empty,
}

fn area(shape: Shape) -> Double {
    return match shape {
        case Circle(r) => 3.14159 * r * r,
        case Shape.Rect(w, h) => w * h,
        case Shape.Empty => 0.0,
    };
}

fn main() -> Void {
    let square = Shape.Rect(width: 2.0, height: 2.0);
    print(area(square));
    print(square == Shape.Rect(2.0, 2.0));
}
```

- `_` omite un campo como en `case Shape.Rect(w, _)`. Se puede omitir el nombre de la enumeración en `case Empty` o `case Red`. Un miembro tiene prioridad sobre una constante homónima.
- La representación usa una estructura de solo lectura con una etiqueta de un byte y campos compartidos por tipo. La igualdad y el hash se calculan por valor. Se admiten `==`, `!=` y claves de `HashMap`.
- Una enumeración no puede incluirse a sí misma por valor (`VEL3036`). Usa una lista o clase. Los campos de variante carecen de valores predeterminados. Para variantes con datos utiliza `match`.
- Sin sus argumentos, una variante con datos es la función que la crea. `Shape.Circle` es un valor de tipo `Fn<(Double), Shape>` y puedes pasarlo a una función que espere uno.

## Genéricos, interfaces y lambdas {#generics-interfaces-and-lambdas}
Cada parámetro admite una restricción. `Comparable` habilita comparaciones, `Equatable` igualdad, `Numeric` aritmética y comparaciones, y una interfaz habilita sus métodos. `==` y `!=` también se permiten sin restricción.

```vela
interface Named {
    fn name() -> Text;
}

class Dog(label: Text) implements Named {
    fn name() -> Text {
        return label;
    }
}

fn largest<T: Comparable>(a: T, b: T) -> T {
    if a > b {
        return a;
    }

    return b;
}

fn sum<T: Numeric>(values: List<T>) -> T {
    var total: T = 0;
    for value in values {
        total += value;
    }

    return total;
}

fn describe<T: Named>(item: T) -> Text {
    return $"I am {item.name()}";
}

fn main() -> Void {
    let reals: List<Double> = [0.5, 0.25];
    print(largest("pear", "apple"));
    print(sum(reals));
    print(describe(Dog("Rex")));

    let named: Named = Dog("Fido");
    let repeat: Fn<(Named, Int), Text> = fn(item: Named, times: Int) -> Text {
        return $"{item.name()} x{times}";
    };
    print(repeat(named, 3));
}
```

- Las restricciones se verifican al llamar a la función o construir el tipo (`VEL3037`).
- Con `Numeric`, los literales y valores numéricos se convierten a `T` con comprobación de desbordamiento, como en `var total: T = 0;`.
- Las clases y estructuras se convierten implícitamente a sus interfaces, cuyos métodos pueden invocarse mediante el tipo de interfaz.
- Una lambda admite hasta 16 parámetros y cualquier tipo de retorno. Las que no capturan valores se almacenan en caché.

## Concurrencia {#concurrency}
Consulta los canales, grupos, mutex y cancelación cooperativa en la [guía de concurrencia](/es/guides/concurrency) y el [ejemplo ejecutable](/es/examples/concurrent-pipeline).

## Pruebas {#tests}
Marca las funciones de nivel superior con `@test` y usa [vela test](/es/reference/cli#tests). No reciben parámetros, devuelven `Void` y pueden ser asíncronas. Fallan al incumplirse `assert` o si se propaga un error.

```vela
fn add(a: Int, b: Int) -> Int {
    return a + b;
}

@test
fn adds_small_numbers() -> Void {
    assert add(2, 2) == 4, "2 + 2 must be 4";
}

@test
fn adds_negative_numbers() -> Void {
    assert add(-2, -3) == -5;
}
```

El mensaje de `assert` es opcional y solo se evalúa si falla la comprobación. En su ausencia se muestra la condición. La gramática ampliada se conserva en `docs/Vela-language.md`.
