# Security records

These documents say what Vela protects, from whom, and which test proves it. Read them before you change a component that
receives data from somebody else.

| Document | What it has |
| --- | --- |
| [threat-models](threat-models) | One page for each component: what it protects, who can attack it, each threat with its control and its test, and the limits that are accepted |
| [asvs-registry.md](asvs-registry.md) | The requirements of OWASP ASVS 5.0.0, levels 1 and 2, for the registry server, with the evidence of each one and the accepted exceptions |
| [Security report](../../security_best_practices_report.md) | The findings of each review, with their severity, fix and test |
| [Security gates](../decisions/0004-security-gates.md) | The automatic checks of a pull request and of a release, and why each one exists |

## States of a threat

- **covered**: a control stops it, and the named test checks the control.
- **partial**: there is a control, but it does not stop every case, or no test proves all of it.
- **accepted**: it is a known limit. The page says why, or links to the guide that tells the user what to do.
- **open**: it has no control yet. A public page never describes a serious problem before its fix is published:
  [SECURITY.md](../../SECURITY.md) says how to report one.

## When you change something

1. If a component gets a new entrance (a command, a route, a file format, a message), add its threats to the page.
2. If you change a control, correct its file and its test here in the same pull request.
3. Line numbers get old. The names of the files and of the tests are what counts.

No external company has reviewed Vela. These documents come from the project itself.
