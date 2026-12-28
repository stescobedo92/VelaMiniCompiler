# Threat model: compiler and command line

Scope: `src/Vela.Core` (lexer, parser, analysis, formatter), `src/Vela.Backend` (C# emitters, project generation, `VelaBuildService`, LLVM/portable/firmware/app targets, templates — excluding the package client), `src/Vela.Cli`.

## What it protects
The developer's machine and account while they build, check, format, document, lint or run Vela code, and the integrity of the code generated for a project. SECURITY.md promise: `check`, `fmt`, `doc` and editor use must not run code, read unrelated files or write outside the project; `build`/`run` are accepted to execute the named packages' build.

## Who can attack and from where
| Entry point | Trust boundary | Attacker |
| --- | --- | --- |
| A `.vela` file / `vela.toml` that is only checked, formatted, documented, linted | source/manifest → front end, no code may run | hostile file author |
| The current working directory when a `vela` command runs | cwd → process launch, output paths | another local user; a hostile clone |
| A dependency's source files and manifest | dependency → consuming build | hostile package author |
| Parent directories of the build folder | ancestor config (MSBuild/NuGet) → build | whoever can write above `VELA_BUILD_DIR` |
| The terminal / editor output pane | compiler output → user's terminal | hostile file/manifest author |

## Threats and controls
| Threat | STRIDE | Control | Test | State |
| --- | --- | --- | --- | --- |
| A `dotnet`, `clang`, `ld.lld` or `vela` planted in the current folder runs | Elevation | only the absolute folders of `PATH` and the usual places of an installation (`VelaTools.cs`) | `ARunUsesTheSdkOfThePath`, `TheLinkerOfAKernelComesFromThePath`, `TheUsualCompilerComesFromThePath` | covered (COMP-01) |
| C# injection through the name of a source file | Tampering | the name is written with escapes in every place, and a build does not read it as code (`CSharpEmitter.cs`, `CodeWriter.cs`) | `ASourceFileCanHaveAnyName`, `CoverageCountsTheStatementsOfAFileWithAnyName` | covered (COMP-05) |
| `check` writes `vela.lock`, or a command writes it through a link | Tampering | `check` and `vet` do not write it, and a link is an error (`VelaPackageResolver.cs`) | `ALockFileThatIsALinkIsNotWritten` | covered (COMP-02) |
| `doc` and `portable` write through a link | Tampering | a link inside the working folder is an error | `TheLinksOfOtherFoldersBelongToTheUser`, `AnotherPathToTheWorkingFolderDoesNotChangeTheRule` | covered (COMP-03) |
| A file needs much more time or memory than its size suggests | DoS | the levels of a file have a limit (`DeepSyntax`, `P019`). It does not cover every case | `TheCompilerReachesTheLimitOfLevels`, the `source` fuzz target | partial (COMP-04) |
| Control characters of a file, a manifest or a registry reach the terminal | Tampering/Spoofing | they are shown as visible characters, and the second line of an error is indented | `PlainChangesOnlyWhatATerminalObeys`, `ALineOfASourceIsText`, `TheLinesOfAnErrorDoNotLookLikeOtherMessages` | covered (COMP-08) |
| Text of a package changes the generated C header | Tampering | the functions and the types have names that are identifiers of C. Not all the rest is checked | `AbiHeaderWriterEmitsTextAndDecimalTypes` | partial (COMP-06) |
| Shell/arg injection in child processes | Injection | always `ArgumentList`, no shell (`VelaBuildService.cs`, `PlatformBuild.cs`) | process tests | covered |
| Overflow / out-of-bounds in optimized loops | Tampering | unsigned bound + independence + overflow guards (`VelaLoops.cs:46-177`, `KeptElements.cs:64-86`, `CSharpEmitter.Batches.cs`, `ValueRange.cs:66-75`) | `CollectionPerformanceSafetyTests`, `KeptElementsTests`, `Random*` | covered |
| Deep nesting → StackOverflow / hang | DoS | `DeepSyntax` depth>80 on 16 MB thread; `P019` at 500 | `TheCompilerReachesTheLimitOfLevels` | covered |
| Literal/identifier reaching C# unescaped | Injection | control chars → `\uXXXX`; names escaped; NuGet/HTML/JSON validated/encoded (`CSharpEmitter.Names.cs`, `CSharpEmitter.NuGet.cs`) | `GeneratedNameTests`, `JsonTests` | covered |
| Dependency path `..` / absolute / symlink | Tampering | relative-only, rooted rejected (`VelaPackageResolver.cs`); members reject `..`/links | `PackageGraphTests` | covered |
| Write/cache in a world-writable temp dir | Tampering | 0700 dirs; build dir rejected if other-writable (`VelaBuildService.cs:488-533`) | — | partial |
| A `NuGet.Config` above the build folder or the compiler changes a build | Tampering/Elevation | NuGet starts to look for settings in the folder of the user, so only the ones of the user, of the computer and of the folders above that one count (`VelaBuildService.cs`) | `TheSettingsAboveTheBuildFolderDoNotCount`, `ABuildDoesNotChangeTheWorkloadsOfTheSdk` | covered (COMP-N2) |
| MSBuild files above the build folder or the compiler change a build | Tampering | an own `Directory.Build.*`, `Directory.Packages.props`, `.rsp` and `.editorconfig` in the build folder, and the same isolation for the runtime projects (`VelaBuildService.cs`) | `ProjectTests`, `SdkFilesAboveTheCompilerDoNotAffectItsRuntime` | covered |
| The compiler uses runtime projects that it finds in the current folder | Elevation | only the ones installed with it; the repository counts in development builds only | `OnlyADevelopmentBuildUsesTheRepository`, `ACompilerWithoutItsRuntimeSaysSo` | covered (SUP-08) |

## Accepted limits
- NuGet reads the `NuGet.Config` files from the folder of the user up to the root of the drive, as [the security page](../../../docs/reference/security.md#supply-chain) says. Whoever can write in those folders can change a build.
- `build`/`run`/`test`/`bench`/`profile`/`repl` execute the project's and its packages' build (SECURITY.md) — code execution there is what the user asked for, not a defect.
- The audit ran on Linux. The tests of the tools and of the links also run on Windows in CI, and macOS was not tried.
