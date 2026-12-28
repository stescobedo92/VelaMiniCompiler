# Third-party notices

The executables of a Vela release contain the following components. Each one keeps its own license.

| Component | Copyright | License |
| --- | --- | --- |
| [.NET runtime and libraries](https://github.com/dotnet/runtime) | © .NET Foundation and Contributors | MIT |
| [System.Security.Cryptography.ProtectedData](https://www.nuget.org/packages/System.Security.Cryptography.ProtectedData) | © Microsoft Corporation | MIT |
| [Spectre.Console](https://github.com/spectreconsole/spectre.console) | © Patrik Svensson, Phil Scott, Nils Andresen, Cédric Luthi | MIT |

The .NET runtime contains code of other projects, which its own
[notices](https://github.com/dotnet/runtime/blob/main/THIRD-PARTY-NOTICES.TXT) list.

A program that you build with Vela contains the .NET runtime. It also contains the NuGet packages of the modules
that it uses: for example, SQLite, Npgsql, DuckDB, gRPC, YamlDotNet or Avalonia. `vela build` downloads those
packages from NuGet, and they are not part of a Vela release. Check their licenses before you distribute the program.

The registry server, which you build from this repository, also contains a list of common passwords from
[SecLists](https://github.com/danielmiessler/SecLists), © 2018 Daniel Miessler, under the MIT license.

## MIT License

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
