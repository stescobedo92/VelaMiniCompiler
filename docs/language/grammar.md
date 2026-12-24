---
title: "Grammar"
description: "The complete grammar of Vela: tokens, contextual words, productions, precedence, and how the parser continues after an error."
---

# Grammar

This page is the reference for the syntax of Vela. [Language contracts](./specification) defines what each construct means, and the [tour](./tour) explains the language by example.

::: info Since Vela 0.8.0
This page describes Vela 0.11.0. Version 0.7.0 does not accept a line break in the middle of an expression, or a tuple or function type in the type arguments of a call.
:::

## Tokens {#tokens}

The compiler splits the source into tokens before it applies the grammar. It takes the longest token that fits: `>>=` is one token. Spaces and comments only separate tokens.

| Token | Form |
| --- | --- |
| `ID` | A letter or `_`, then letters, digits or `_`. Case matters. |
| `INTEGER` | Decimal digits, `0x` with hexadecimal digits, or `0b` with binary digits. Suffix `L` or `U`. |
| `REAL` | Digits with a fraction, an exponent, or both. Suffix `f`, `d` or `m`. An integer with one of these suffixes is also real. |
| `STRING` | Text between double quotes on one line. Escapes: `\n`, `\r`, `\t`, `\\` and `\"`. |
| `TEXT_START`, `TEXT_MIDDLE`, `TEXT_END` | The parts of an interpolated text. `$"a {x} b {y} c"` has the parts `$"a {`, `} b {` and `} c"`. Write <code v-pre>{{</code> and `}}` for a brace. |
| `NEWLINE` | The end of a line. |

A `_` can separate two digits of a number: `1_000_000`. An integer must fit in a `Long`.

`//` and `#` start a comment that ends with the line. `/*` and `*/` enclose a comment, which can contain others. `///` and `/** */` document the declaration that follows.

### Reserved words {#keywords}

These words cannot be names:

~~~text
as assert async await break case catch class const continue default defer
else enum false ffi finally fn for if implements in include interface let
match nil null public record return struct switch true try var while
~~~

### Contextual words {#contextual}

These words have a special meaning in one place only. Everywhere else they are names, so a program can have a variable called `step`.

| Word | Where it is special |
| --- | --- |
| `module` | At the start of a statement, when a name follows. |
| `private`, `internal` | Before a declaration or a member. A field can still be called `private`: a `:` follows its name. |
| `step` | After the end of a range. |
| `with` | After an expression, when `{`, a name and `:` follow. |
| `Fn` | At the start of a type. |
| `Some`, `None`, `Ok`, `Err` | At the start of a pattern. |

`self` is the name of the receiver in a method. `_` discards a value in a pattern. Both are names for the grammar.

## Line breaks {#lines}

Every statement ends with `;` or with a block, so a line break is the same as a space. An expression can continue on the next line without parentheses:

<<< @/../examples/line-breaks.vela{vela}

There is one exception. A line break can separate two members of an `enum`, in place of `,` or `;`.

`vela fmt` keeps your line breaks. It indents a line that continues the previous one, and aligns the block of a long condition with its first line.

## Notation {#notation}

| Form | Meaning |
| --- | --- |
| `"let"` | The token written between the quotes. |
| `ID` | A token of the table above. |
| `a b` | `a`, then `b`. |
| `a \| b` | `a` or `b`. |
| `[ a ]` | `a`, or nothing. |
| `{ a }` | `a` any number of times, including none. |
| `( a )` | A group. |
| `! a b` | `b`, when the tokens at this place do not start with `a`. |

## Productions {#productions}

A file is a `unit`.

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

### Ambiguities {#ambiguities}

Some tokens fit more than one production. These rules decide:

- **`<` after an expression.** It opens the type arguments of a call when a list of types, `>` and `(` follow. Anything else is a comparison. So `f<Int>(x)` is a call, and `a < b && c > (d)` compares.
- **`>` at the end of a list of types.** It can be the first character of `>>`, `>=` or `>>=`. `Vector<List<Int>>` needs no space.
- **`{` after a condition.** It opens the block. Only `with { name:` continues the expression.
- **`if`, `match` and `fn` at the start of a statement.** They start a statement or a declaration. Elsewhere, they are expressions with a value.

## Precedence {#precedence}

`binary` does not show the order of the operators. From the first to be applied to the last:

| Operators | Associativity |
| --- | --- |
| `.` `[ ]` `( )` `with` | Left |
| `-` `!` `~` `await` before a value | Right |
| `*` `/` `%` | Left |
| `+` `-` | Left |
| `<<` `>>` | Left |
| `<` `<=` `>` `>=` | Left |
| `==` `!=` | Left |
| `&` | Left |
| `^` | Left |
| `\|` | Left |
| `&&` | Left |
| `\|\|` | Left |
| `=` `+=` and the others | Right |
| `..` `..=` `step` | None |

## Rules after the grammar {#rules}

A program that fits the grammar must also follow these rules. The compiler checks them with the syntax, before the types.

| Code | Rule |
| --- | --- |
| `P006` | The left side of an assignment is a variable, a field or an element. |
| `P009` | An enum does not repeat a member. |
| `P014` | Parameters with a default value go last and names are not repeated. In a call, the arguments with a name go last. |
| `P016` | A tuple has from two to eight elements. A destructuring does not repeat a name, except `_`. |
| `P019` | A file has at most 500 nested levels. |

A level is a block, a pair of brackets, or an operator over what precedes it. `a + b + c` has two levels of operators. The limit is the same on every platform, so a very deep program is an error and never stops the compiler. To build a longer value, use a list or a loop.

## Errors {#recovery}

The compiler reports one message for each syntax error, and then looks for a place to continue. That is why it can report several independent errors at once.

1. **A token is missing.** It is reported after the previous token, and the parser continues as if it were there. Nothing is skipped.
2. **An expression is missing.** If the next token can follow an expression, such as `;` or `)`, it stays. Otherwise it is skipped, and the expression after it is used.
3. **A statement does not end.** The parser skips up to the first of these places: after a `;`, before a `}`, or before the first token of a line. A pair of brackets is skipped whole.
4. **A `}` is missing.** `include`, `record`, `class`, `struct`, `interface` and `enum` close the type that contains them. The message names the line of the `{` that is open. The indentation decides which one it is.
5. **The same place.** Until the parser reads another token, it does not report a second error.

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

A program with a syntax error is not compiled, and `vela fmt` leaves the file as it is.

## Conformance {#conformance}

`GrammarConformanceTests` reads the productions of this page and compares them with the compiler. It checks three things:

- The grammar accepts every example and package of the repository.
- The compiler accepts programs generated at random from the grammar.
- Both give the same answer for programs with a token removed, repeated, moved or replaced.

`ParserRecoveryTests` checks the messages, the place of each error and the limit of levels.
