# Security policy

## Supported versions

Security fixes go into the latest minor version. Before 1.0, older minor versions receive no fixes, so update to the
latest release.

From 1.0, the previous minor version also receives security fixes for 3 months. The
[stability policy](https://stescobedo92.github.io/VelaMiniCompiler/reference/stability.html) lists the support of every
version.

## Report a vulnerability

Do not open a public issue. Use
[Report a vulnerability](https://github.com/stescobedo92/VelaMiniCompiler/security/advisories/new), which only the
maintainers can read. Include:

- the version that `vela --version` prints, and the operating system;
- a small program or the steps that show the problem;
- what an attacker could do with it.

The fix is published in a release together with an advisory that credits you, unless you prefer otherwise.

## What counts as a vulnerability

- The compiler, the command line, the language server or the package registry run code, read files or send data that the
  user did not ask for.
- A module of the language, such as `http`, `crypto` or `sqlite`, does not give the protection that its documentation
  describes.
- A check of the language is missing in a compiled program: an index out of range, an overflow or an invalid cast that
  goes unnoticed.

`vela build` and `vela run` execute the build of the packages that a project names. Only build projects that you trust.

The [security model](https://stescobedo92.github.io/VelaMiniCompiler/reference/security.html) describes the defaults.
