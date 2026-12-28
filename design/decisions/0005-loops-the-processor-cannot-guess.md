# Decision 0005: Two versions of the loops that the processor cannot guess

Date: 2026-12-28. Status: accepted.

## Context

`quicksort` was 14% slower than Go and `queens` 10% slower. The checks were not
the main cause: `queens` without the bounds checks of .NET was only about 6%
faster. Most of the difference was in branches that the processor guesses wrong,
in two shapes that are common in any program:

- a `while` that only moves an index until an element ends it;
- a chain of `&&` or `||` on several elements, which has a jump for each one.

.NET does not turn a branch inside a loop into an instruction without a jump.
Code without those jumps does more work, so it is slower when the processor
guesses well. The compiler cannot know which case a program has: it depends on
the data.

## Choice

1. **Facts from reads** (`CSharpEmitter.Ranges.cs`). A statement that has read
   `a[i]` proves `0 <= i < int.MaxValue`, so `i += 1` needs no check.
2. **Two versions of a loop** (`CSharpEmitter.LoopVersions.cs`). A loop with one
   or two of the shapes above gets a second version. The normal version is the
   code of today, and the second one is in a function of its own, so the normal
   one keeps its registers.
3. **A forecast** (`VelaForecast`) that chooses while the program runs, in one of
   two ways. See [How the forecast chooses](#how-the-forecast-chooses).
4. **Scans** (`CSharpEmitter.Scans.cs`, `VelaScan`). In the second version, the
   program compares a group of elements with `Vector128` and skips the ones that
   pass. The normal `while` stays after it, so it decides where to stop and
   reports every failure.
5. **Flat conditions** (`CSharpEmitter.FlatConditions.cs`). In the second
   version, guards test first that all the elements exist and that no index
   overflows. Then the condition reads them and joins the results with `&` or
   `|`. If a guard fails, the normal condition runs.

No rule knows the benchmarks. The forecast only changes which version runs, and
both give the same results and the same failures in the same places.

### Where the forecasts live

Each function has one static field for its loops, and each thread has its own
copy. The function finds it in its first line. A forecast that the threads share
made programs with threads up to several times slower, because they share a line
of memory. Finding it in the loop, or after the arguments are read, made easy
loops 1.3 to 1.4 times slower, because the call takes registers from the code
around it. The field is part of the text of the function because
`VelaSyntaxCache` can reuse that text in another program.

### How the forecast chooses

The first design only counted the tests that look hard: the ones that do not end
like one of the last four. That is not enough, because the processor also learns
data that comes again. It learns a board of 100 × 100 cells that is walked again
and again, and there the second version was up to 4 times slower. No count of
the tests found every case. So there are two answers:

- **Flat conditions race.** The loop starts with the normal version, for 131,072
  iterations, so that the processor learns what it can. Then the versions take
  turns of 4,096 iterations or more with the clock of the system, and the faster
  one goes on. The next race comes after one to four million iterations if the
  second version won, and after 4 to 67 million if it lost. While the second
  version runs, the count of hard tests can take the loop back to the normal one
  before that.
- **Scans count.** A scan starts with the second version and looks at 128
  iterations. If few tests are hard, or they end like the first ones of the
  previous time that the loop started, it goes back to the normal version, and
  looks again after 1, 3, 7 and finally 1,023 starts. If not, it looks again after
  8,192 iterations. Scans do not race because the number of iterations is not
  known before the loop, and the parts of a `quicksort` are too different to
  compare their times. They need 256 elements in front of the loop.
- **Loops of 65,536 iterations or more count too**, because a processor does not
  learn them and many programs run them once.

The clock changes which version runs, never what the program does.

The decision is outside the normal version. The function only compares the length
with 4 and reads one number, and the rest is in the function of the second
version. A turn of the normal version runs that code and not the copy that ends
the second one, because the processor has not learned the copy.

## What was tried and rejected

| Variant | Result |
| --- | --- |
| Reads without the bounds check of .NET in `queens` | About 6% faster, but a mistake in the compiler would read other memory |
| Only the second version, without a forecast | Up to 2.9 times slower in loops that the processor guesses well |
| Both versions of the condition inside one loop, with a history for each | Easy loops up to 1.5 times slower, because .NET runs out of registers |
| Flat conditions on `List` | 2 times slower on average with spans, and 1.2 times with direct reads, because the list can change its array |
| Flat indexes with `VelaElements.Exact` | The conditional move put 8 ms back into `queens` |
| A table of forecasts chosen by the address of the stack | It could read outside the table |
| Only the count of hard tests, for flat conditions | Up to 4 times slower with data that comes again, such as a small board |
| A race that starts with the second version | The processor had not learned the normal one when its turn came, so the wrong one won |
| A race for the scans too | The parts of a `quicksort` have different sizes, so their times say little: it gained 5% and not 20% |
| Real numbers in the loop | 0.6 times the time with hard data, but up to 1.29 with easy data |

## Consequences

- A loop of 5 to 10 iterations that starts very often takes about 5% more time,
  because it looks at the forecast each time.
- A function that has one of these loops and leaves before it takes up to one
  nanosecond more for each call.
- A function that calls itself inside one of these loops has both versions in
  it, so each call takes more of the stack: one test reached 50,000 calls and not
  80,000 with a stack of 8 MB.
- A flat condition gains nothing in the first 131,072 iterations, unless the
  loop has 65,536 or more.
- Adding code to a function moves its loops, and a loop of a few instructions can
  take 20% more or less time only for that. The normal version is the same code,
  so its times have to be compared with several positions of it.
- Two runs of a program can choose different versions when both take almost the
  same time.
- Scans need SSE2. On ARM64, `VelaScan` returns the same index and the normal
  `while` does all the work.
- The code of a loop with two versions is written three times: the second
  version, the normal code that finishes what it leaves, and the normal version.
  A loop with more than 200 nodes, a `break`, a `return` or another loop keeps
  one version. A function has 7 at most, and only 64 loops look for one, because
  each one reads the code of the function again.
- Generic functions, `async` functions, functions with lambdas and the builds
  for the debugger, the profiler and the coverage keep one version. So does a
  `while` whose condition calls a function, because the condition runs once more
  when the second version ends the loop.
- The function of the second version receives the variables of the loop, so each
  one has to be in a C# variable of its own type. A loop keeps one version when
  it uses a view of a text, a small array of the stack, an array of Bool that has
  one bit for each element, or a list inside a table of lists.

## What would reverse it

.NET converting data-dependent branches in loops by itself, or a measurement of
real programs where the bad cases above are common.
