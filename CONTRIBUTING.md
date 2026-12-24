# Contributing to Vela

## Before you start

Open an issue before a large change, such as new syntax or a new module, so that its design can be discussed first. Send
small fixes directly as a pull request. Report vulnerabilities as [SECURITY.md](SECURITY.md) explains.

## Build and test

You need the .NET SDK that `global.json` names. Native builds also need the C++ linker of your system, which
`vela doctor` checks.

```bash
dotnet build Vela.slnx -c Release
dotnet test Vela.slnx -c Release
dotnet run --project src/Vela.Cli -c Release -- run examples/hello.vela
```

## Expectations for a change

- Add a test that fails without the change.
- The build has no warnings. They count as errors.
- Changes to the compiler or the runtime keep every check of the language, and do not allocate memory without a reason.
  Include measurements before and after when a change affects speed.
- Document what a user notices in `docs/` and `docs/es/`, and add an entry to `CHANGELOG.md`.
- Run `node eng/packages/core-packages.mjs` when you change a module of the language.
- Use [conventional commits](https://www.conventionalcommits.org), such as `fix(parser): accept an empty block`.

## License of contributions

Vela uses the [Apache License 2.0](LICENSE). As section 5 of the license says, a contribution that you submit is under
the same license unless you state otherwise.
