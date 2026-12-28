using Xunit;

namespace Vela.Cli.Tests;

public sealed class RestoreOptionsTests
{
    [Fact]
    public void RestoreRequiresTrustByDefault()
    {
        var options = CommandOptions.Parse(["package", "restore", "example.lib"]);
        Assert.False(options.AllowUnsigned);
        Assert.Null(options.TrustedRootPath);
    }

    [Fact]
    public void TrustedRootIsAnExplicitLocalPath()
    {
        var options = CommandOptions.Parse(["package", "restore", "example.lib", "--trusted-root", "trusted-root.json"]);
        Assert.Equal(Path.GetFullPath("trusted-root.json"), options.TrustedRootPath);
        Assert.False(options.AllowUnsigned);
    }

    [Fact]
    public void UnsignedRestoreMustBeExplicit()
    {
        var options = CommandOptions.Parse(["package", "restore", "example.lib", "--allow-unsigned"]);
        Assert.True(options.AllowUnsigned);
        Assert.Null(options.TrustedRootPath);
    }

    [Theory]
    [InlineData("add")]
    [InlineData("update")]
    public void CommandsThatDownloadPackagesAcceptTrustOptions(string command)
    {
        Assert.True(CommandOptions.Parse(["package", command, "example.lib", "--allow-unsigned"]).AllowUnsigned);
        Assert.NotNull(CommandOptions.Parse(["package", command, "example.lib", "--trusted-root", "root.json"]).TrustedRootPath);
    }

    [Fact]
    public void CommandsThatReadALockAcceptLocked()
    {
        Assert.True(CommandOptions.Parse(["package", "restore", "--locked"]).Locked);
        Assert.False(CommandOptions.Parse(["package", "restore"]).Locked);
        foreach (var command in new[] { "check", "vet", "run", "profile", "test", "build", "publish", "watch" })
        {
            Assert.True(CommandOptions.Parse([command, ".", "--locked"]).Locked);
        }

        Assert.True(CommandOptions.Parse(["workspace", "test", "--locked"]).Locked);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", "update", "--locked"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["nuget-lock", ".", "--locked"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["fmt", ".", "--locked"]));
    }

    [Fact]
    public void OnlyARestoreAcceptsOffline()
    {
        Assert.True(CommandOptions.Parse(["package", "restore", ".", "--offline"]).Offline);
        Assert.False(CommandOptions.Parse(["package", "restore"]).Offline);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", "update", "--offline"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["build", ".", "--offline"]));
    }

    [Fact]
    public void OnlyTrustAcceptsAFingerprint()
    {
        Assert.Equal("ab", CommandOptions.Parse(["package", "trust", "--source", "https://registry.example/v3/index.json", "--fingerprint", "ab"]).Fingerprint);
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", "restore", "example.lib", "--fingerprint", "ab"]));
    }

    [Theory]
    [InlineData("check")]
    [InlineData("build")]
    [InlineData("run")]
    public void TrustOptionsAreRejectedOutsideRestore(string command)
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse([command, "main.vela", "--allow-unsigned"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse([command, "main.vela", "--trusted-root", "root.json"]));
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("push")]
    [InlineData("login")]
    [InlineData("logout")]
    public void TrustOptionsAreRejectedByOtherPackageCommands(string command)
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", command, "--allow-unsigned"]));
    }

    [Fact]
    public void ContradictoryTrustModesAreRejected()
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(
            ["package", "restore", "example.lib", "--trusted-root", "root.json", "--allow-unsigned"]));
    }

    [Fact]
    public void TrustedRootRequiresAValue()
    {
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", "restore", "example.lib", "--trusted-root"]));
        Assert.Throws<ArgumentException>(() => CommandOptions.Parse(["package", "restore", "example.lib", "--trusted-root", "--allow-unsigned"]));
    }
}
