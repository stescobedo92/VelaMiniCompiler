using System.Text;
using Vela.Backend;

namespace Vela.Fuzz;

/// <summary>Both readers of <c>vela.toml</c>: the compiler's and the one of the package client and registry.</summary>
internal sealed class ManifestTarget : FuzzTarget
{
    public override void Run(ReadOnlySpan<byte> data)
    {
        try
        {
            using var reader = new StringReader(Encoding.UTF8.GetString(data));
            _ = Packages.VelaPackageManifest.Read(reader, "vela.toml");
        }
        catch (InvalidDataException)
        {
        }

        // The compiler also needs the source file that belongs to the kind of the package.
        using var package = new ScratchFolder();
        package.Write("src/main.vela", []);
        package.Write("src/lib.vela", []);
        try
        {
            _ = VelaPackageResolver.LoadManifest(package.Write("vela.toml", data));
        }
        catch (VelaPackageException)
        {
        }
    }

    public override IEnumerable<byte[]> Seeds(string repository) => Files(repository, "vela.toml", maximumBytes: 4 * 1024);
}

/// <summary><c>vela.lock</c>, which arrives with a cloned repository.</summary>
internal sealed class LockTarget : FuzzTarget
{
    public override void Run(ReadOnlySpan<byte> data)
    {
        using var package = new ScratchFolder();
        package.Write("vela.lock", data);
        try
        {
            _ = VelaPackageResolver.ReadLock(Path.Combine(package.Path, "vela.toml"));
        }
        catch (VelaPackageException)
        {
        }
    }

    public override IEnumerable<byte[]> Seeds(string repository) => Files(repository, "vela.lock", maximumBytes: 8 * 1024);
}
