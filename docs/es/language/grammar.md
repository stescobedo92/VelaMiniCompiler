---
title: "Gramática"
description: "La gramática completa de Vela: tokens, palabras contextuales, producciones, precedencia y cómo continúa el parser después de un error."
---

# Gramática

Esta página es la referencia de la sintaxis de Vela. [Contratos del lenguaje](./specification) define qué significa cada construcción y el [recorrido](./tour) explica el lenguaje con ejemplos.

::: info Desde Vela 0.8.0
Esta página describe Vela 0.11.0. La versión 0.7.0 no acepta un salto de línea en medio de una expresión, ni una tupla o un tipo de función en los argumentos de tipo de una llamada.
:::

## Tokens {#tokens}

El compilador divide el código en tokens antes de aplicar la gramática. Toma el token más largo que encaje: `>>=` es un solo token. Los espacios y los comentarios solo separan tokens.

| Token | Forma |
| --- | --- |
| `ID` | Una letra o `_`, y después letras, dígitos o `_`. Distingue mayúsculas. |
| `INTEGER` | Dígitos decimales, `0x` con dígitos hexadecimales o `0b` con dígitos binarios. Sufijo `L` o `U`. |
| `REAL` | Dígitos con fracción, con exponente o con ambos. Sufijo `f`, `d` o `m`. Un entero con uno de estos sufijos también es real. |
| `STRING` | Texto entre comillas dobles en una sola línea. Escapes: `\n`, `\r`, `\t`, `\\` y `\"`. |
| `TEXT_START`, `TEXT_MIDDLE`, `TEXT_END` | Las partes de un texto interpolado. `$"a {x} b {y} c"` tiene las partes `$"a {`, `} b {` y `} c"`. Escribe <code v-pre>{{</code> y `}}` para una llave. |
| `NEWLINE` | El final de una línea. |

Un `_` puede separar dos dígitos de un número: `1_000_000`. Un entero debe caber en un `Long`.

`//` y `#` empiezan un comentario que termina con la línea. `/*` y `*/` encierran un comentario, que puede contener otros. `///` y `/** */` documentan la declaración que sigue.

### Palabras reservadas {#keywords}

Estas palabras no pueden ser nombres:

~~~text
as assert async await break case catch class const continue default defer
else enum false ffi finally fn for if implements in include interface let
match nil null public record return struct switch true try var while
~~~

### Palabras contextuales {#contextual}

Estas palabras tienen un significado especial en un solo lugar. En el resto son nombres, así que un programa puede tener una variable llamada `step`.

| Palabra | Dónde es especial |
| --- | --- |
| `module` | Al principio de una instrucción, cuando sigue un nombre. |
| `private`, `internal` | Antes de una declaración o de un miembro. Un campo puede llamarse `private`: lo sigue un `:`. |
| `step` | Después del final de un rango. |
| `with` | Después de una expresión, cuando siguen `{`, un nombre y `:`. |
| `Fn` | Al principio de un tipo. |
| `Some`, `None`, `Ok`, `Err` | Al principio de un patrón. |

`self` es el nombre del receptor en un método. `_` descarta un valor en un patrón. Para la gramática, los dos son nombres.

## Saltos de línea {#lines}

Toda instrucción termina con `;` o con un bloque, así que un salto de línea equivale a un espacio. Una expresión puede seguir en la línea siguiente sin paréntesis:

<<< @/../examples/line-breaks.vela{vela}

Hay una excepción. Un salto de línea puede separar dos miembros de un `enum`, en lugar de `,` o `;`.

`vela fmt` conserva tus saltos de línea. Da una sangría a la línea que continúa la anterior y alinea el bloque de una condición larga con su primera línea.

## Notación {#notation}

| Forma | Significado |
| --- | --- |
| `"let"` | El token escrito entre las comillas. |
| `ID` | Un token de la tabla anterior. |
| `a b` | `a` y después `b`. |
| `a \| b` | `a` o `b`. |
| `[ a ]` | `a` o nada. |
| `{ a }` | `a` cualquier número de veces, incluso ninguna. |
| `( a )` | Un grupo. |
| `! a b` | `b`, cuando los tokens de ese lugar no empiezan por `a`. |

## Producciones {#productions}

Un archivo es un `unit`.

~~~ebnf
unit        = { statement } ;
block       = "{" { statement } "}" ;

statement   = import | constant | declaration | binding
            | conditional | while | for | try | switch | match
            | "return" [ expr ] ";"
            | "assert" expr [ "," expr ] ";"
            | "defer" call ";"
            | "break" ";" | "continue" ";"
            | ! ( "if" | "match" | "fn" ) expr ";" ;

import      = ( "include" | "module" ) ID { "." ID } [ "as" ID ] ";" ;
constant    = [ visibility ] "const" ID [ ":" type ] "=" expr ";" ;
binding     = ( "let" | "var" ) ID [ ":" type ] "=" expr ";"
            | "let" ( "(" names ")" | ID "{" names "}" ) "=" expr ";" ;
names       = ID { "," ID } [ "," ] ;

declaration = { attribute } ( [ visibility [ "ffi" ] ] signature block
            | [ visibility ] ( record | object | interface | enum ) ) ;
attribute   = "@" ID [ "(" [ exprs ] ")" ] ;
visibility  = "public" | "internal" | "private" ;
signature   = [ "async" ] "fn" ID [ generics ] params [ "->" type ] ;
generics    = "<" generic { "," generic } [ "," ] ">" ;
generic     = ID [ ":" type ] ;
params      = "(" [ param { "," param } [ "," ] ] ")" ;
param       = ID ":" type [ "=" expr ] ;

record      = "record" ID [ generics ] "{" { { attribute } ( method | field ";" ) } "}" ;
object      = ( "class" ID [ generics ] params | "struct" ID [ generics ] )
              [ "implements" type { "," type } ]
              "{" { { attribute } ( method | property ";" ) } "}" ;
interface   = "interface" ID [ generics ] "{" { { attribute } signature ";" } "}" ;
method      = [ visibility ] signature block ;
field       = [ visibility ] ID ":" type ;
property    = [ visibility ] [ "var" ] ID ":" type [ "=" expr ] ;
enum        = "enum" ID "{" variant { separator variant } [ separator ] "}" ;
separator   = "," | ";" | NEWLINE ;
variant     = { attribute } ID [ "(" [ value { "," value } [ "," ] ] ")" ] ;
value       = ID ":" type ;

type        = ! "Fn" ID [ "." ID ] [ types ] [ "?" ]
            | "(" type "," type { "," type } [ "," ] ")" [ "?" ]
            | "Fn" "<" "(" [ type { "," type } [ "," ] ] ")" "," type ">" [ "?" ] ;
types       = "<" type { "," type } [ "," ] ">" ;

conditional = "if" expr block [ "else" ( block | conditional ) ] ;
while       = "while" expr block ;
for         = "for" ( ID | "(" names ")" ) "in" expr block ;
try         = "try" block ( catch { catch } [ "finally" block ] | "finally" block ) ;
catch       = "catch" type ID block ;
switch      = "switch" expr "{" { choice } [ "default" block { choice } ] "}" ;
choice      = "case" expr block ;
match       = "match" expr "{" { "case" pattern block } [ "default" block ] "}" ;
pattern     = [ [ ID "." ] ID "." ] ID "(" [ names ] ")" | result
            | ! ( result | ID [ "." ID [ "." ID ] ] "(" ) expr ;
result      = "Some" | "None" | "Ok" | "Err" ;

exprs       = expr { "," expr } [ "," ] ;
expr        = assignment [ ( ".." | "..=" ) assignment [ "step" assignment ] ] ;
assignment  = binary [ assign assignment ] ;
binary      = prefix { operator prefix } ;
prefix      = { "-" | "!" | "~" | "await" } primary { postfix } ;
postfix     = "." ID | "[" expr "]" | [ types ] arguments | copy ;
arguments   = "(" [ argument { "," argument } [ "," ] ] ")" ;
argument    = [ ID ":" ] expr ;
copy        = "with" "{" ID ":" expr { "," ID ":" expr } [ "," ] "}" ;
call        = primary { postfix } [ types ] arguments ;

primary     = literal | ID | text | lambda | choose | select
            | "(" expr ")" | "(" expr "," expr { "," expr } [ "," ] ")"
            | "[" [ exprs ] "]" ;
literal     = INTEGER | REAL | STRING | "true" | "false" | "nil" | "null" ;
text        = TEXT_START expr { TEXT_MIDDLE expr } TEXT_END ;
lambda      = "fn" params "->" type block ;
choose      = "if" expr "{" expr "}" "else" ( "{" expr "}" | choose ) ;
select      = "match" expr "{" [ arm { "," arm } [ "," ] ] "}" ;
arm         = ( "case" pattern | "default" ) "=>" expr ;

operator    = "||" | "&&" | "|" | "^" | "&" | "==" | "!=" | "<" | "<=" | ">" | ">="
            | "<<" | ">>" | "+" | "-" | "*" | "/" | "%" ;
assign      = "=" | "+=" | "-=" | "*=" | "/=" | "%=" | "&=" | "|=" | "^=" | "<<=" | ">>=" ;
~~~

### Ambigüedades {#ambiguities}

Algunos tokens encajan en más de una producción. Estas reglas deciden:

- **`<` después de una expresión.** Abre los argumentos de tipo de una llamada cuando siguen una lista de tipos, `>` y `(`. En cualquier otro caso es una comparación. Así, `f<Int>(x)` es una llamada y `a < b && c > (d)` compara.
- **`>` al final de una lista de tipos.** Puede ser el primer carácter de `>>`, `>=` o `>>=`. `Vector<List<Int>>` no necesita un espacio.
- **`{` después de una condición.** Abre el bloque. Solo `with { nombre:` continúa la expresión.
- **`if`, `match` y `fn` al principio de una instrucción.** Empiezan una instrucción o una declaración. En los demás lugares son expresiones con un valor.

## Precedencia {#precedence}

`binary` no muestra el orden de los operadores. Del primero que se aplica al último:

| Operadores | Asociatividad |
| --- | --- |
| `.` `[ ]` `( )` `with` | Izquierda |
| `-` `!` `~` `await` antes de un valor | Derecha |
| `*` `/` `%` | Izquierda |
| `+` `-` | Izquierda |
| `<<` `>>` | Izquierda |
| `<` `<=` `>` `>=` | Izquierda |
| `==` `!=` | Izquierda |
| `&` | Izquierda |
| `^` | Izquierda |
| `\|` | Izquierda |
| `&&` | Izquierda |
| `\|\|` | Izquierda |
| `=` `+=` y los demás | Derecha |
| `..` `..=` `step` | Ninguna |

## Reglas después de la gramática {#rules}

Un programa que encaja en la gramática también debe cumplir estas reglas. El compilador las comprueba con la sintaxis, antes que los tipos.

| Código | Regla |
| --- | --- |
| `P006` | El lado izquierdo de una asignación es una variable, un campo o un elemento. |
| `P009` | Un enum no repite un miembro. |
| `P014` | Los parámetros con valor por defecto van al final y los nombres no se repiten. En una llamada, los argumentos con nombre van al final. |
| `P016` | Una tupla tiene de dos a ocho elementos. Una desestructuración no repite un nombre, salvo `_`. |
| `P019` | Un archivo tiene como máximo 500 niveles anidados. |

Un nivel es un bloque, un par de paréntesis, corchetes o llaves, o un operador sobre lo que lo precede. `a + b + c` tiene dos niveles de operadores. El límite es el mismo en todas las plataformas, así que un programa muy profundo es un error y nunca detiene el compilador. Para construir un valor más largo, usa una lista o un bucle.

## Errores {#recovery}

El compilador da un mensaje por cada error de sintaxis y después busca un lugar donde continuar. Por eso puede informar de varios errores independientes a la vez.

1. **Falta un token.** Se informa después del token anterior y el parser continúa como si estuviera. No se salta nada.
2. **Falta una expresión.** Si el token siguiente puede ir después de una expresión, como `;` o `)`, se queda. Si no, se salta, y se usa la expresión que lo sigue.
3. **Una instrucción no termina.** El parser salta hasta el primero de estos lugares: después de un `;`, antes de un `}` o antes del primer token de una línea. Un par de paréntesis, corchetes o llaves se salta entero.
4. **Falta un `}`.** `include`, `record`, `class`, `struct`, `interface` y `enum` cierran el tipo que los contiene. El mensaje indica la línea del `{` que quedó abierto. La sangría decide cuál es.
5. **El mismo lugar.** Hasta que el parser lee otro token, no informa de un segundo error.

~~~vela
fn total(prices: List<Int>) -> Int {
    var sum = 0
    for price in prices {
        sum += price * ;
    }
    return sum;
}
~~~

~~~text
error P002: Expected the end of the statement. at total.vela:2:16
error P004: Expected an expression, found ';'. at total.vela:4:24
~~~

Un programa con un error de sintaxis no se compila, y `vela fmt` deja el archivo como está.

## Conformidad {#conformance}

`GrammarConformanceTests` lee las producciones de esta página y las compara con el compilador. Comprueba tres cosas:

- La gramática acepta todos los ejemplos y paquetes del repositorio.
- El compilador acepta programas generados al azar a partir de la gramática.
- Ambos dan la misma respuesta para programas con un token eliminado, repetido, movido o sustituido.

`ParserRecoveryTests` comprueba los mensajes, el lugar de cada error y el límite de niveles.
