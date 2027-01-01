using System.Threading;
using Vela.Runtime;

namespace Vela.Runtime.Tests;

public sealed class DependencyInjectionTests
{
    [Fact]
    public void Lifetimes_FollowMicrosoftDiSemantics()
    {
        var services = new VelaServiceCollection();
        services.AddSingleton<SingletonService>(_ => new SingletonService());
        services.AddScoped<ScopedService>(_ => new ScopedService());
        services.AddTransient<TransientService>(_ => new TransientService());
        using var provider = services.BuildServiceProvider();
        using var firstScope = provider.CreateScope();
        using var secondScope = provider.CreateScope();
        var first = firstScope.ServiceProvider;
        var second = secondScope.ServiceProvider;

        Assert.Same(provider.GetRequiredService<SingletonService>(), first.GetRequiredService<SingletonService>());
        Assert.Same(first.GetRequiredService<ScopedService>(), first.GetRequiredService<ScopedService>());
        Assert.NotSame(first.GetRequiredService<ScopedService>(), second.GetRequiredService<ScopedService>());
        Assert.NotSame(first.GetRequiredService<TransientService>(), first.GetRequiredService<TransientService>());
        Assert.Same(first, first.GetRequiredService<VelaServiceProvider>());
    }

    [Fact]
    public void ScopedService_CannotBeResolvedFromRootOrCapturedBySingleton()
    {
        var services = new VelaServiceCollection();
        services.AddScoped<ScopedService>(_ => new ScopedService());
        services.AddSingleton<CaptiveService>(provider => new CaptiveService(provider.GetRequiredService<ScopedService>()));
        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();

        var rootError = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<ScopedService>());
        Assert.Contains("root provider", rootError.Message, StringComparison.Ordinal);
        var captiveError = Assert.Throws<VelaDependencyInjectionException>(() => scope.ServiceProvider.GetRequiredService<CaptiveService>());
        Assert.Contains("Cannot consume scoped service", captiveError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SingleResolutionUsesLastRegistration_AndManyPreservesOrder()
    {
        var services = new VelaServiceCollection();
        services.AddTransient<IGreeter>(_ => new Greeter("first"));
        services.AddTransient<IGreeter>(_ => new Greeter("second"));
        using var provider = services.BuildServiceProvider();

        Assert.Equal("second", provider.GetRequiredService<IGreeter>().Name);
        Assert.Equal(["first", "second"], provider.GetServices<IGreeter>().Select(static greeter => greeter.Name).ToArray());
        Assert.True(provider.TryGetService<MissingService>().IsNone);
        Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<MissingService>());
    }

    [Fact]
    public void KeyedServices_SupportExactKeysAnyKeyFallbackAndAnyKeyQueries()
    {
        var services = new VelaServiceCollection();
        services.AddTransient<IGreeter>(_ => new Greeter("unkeyed"));
        services.AddKeyedTransient<IGreeter>(VelaServiceKey.AnyKey, _ => new Greeter("fallback"));
        services.AddKeyedTransient<IGreeter>("primary", _ => new Greeter("primary"));
        using var provider = services.BuildServiceProvider();

        Assert.Equal("primary", provider.GetRequiredKeyedService<IGreeter>("primary").Name);
        Assert.Equal("fallback", provider.GetRequiredKeyedService<IGreeter>("other").Name);
        Assert.Equal(["fallback", "primary"], provider.GetKeyedServices<IGreeter>(VelaServiceKey.AnyKey).Select(static greeter => greeter.Name).ToArray());
        Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredKeyedService<IGreeter>(VelaServiceKey.AnyKey));
    }

    [Fact]
    public void CircularFactoryDependencies_AreReported()
    {
        var services = new VelaServiceCollection();
        services.AddTransient<CycleA>(provider => new CycleA(provider.GetRequiredService<CycleB>()));
        services.AddTransient<CycleB>(provider => new CycleB(provider.GetRequiredService<CycleA>()));
        using var provider = services.BuildServiceProvider();

        var error = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<CycleA>());
        Assert.Contains("Circular dependency", error.Message, StringComparison.Ordinal);
    }

    /// <summary>The compiler writes its own name for a type whose name C# also uses.</summary>
    [Fact]
    public void AMessageHasTheNameThatTheProgramGivesToTheService()
    {
        using var provider = new VelaServiceCollection().BuildServiceProvider();

        var error = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<__t0__Task>());
        Assert.Contains("DependencyInjectionTests+Task'", error.Message, StringComparison.Ordinal);
        error = Assert.Throws<VelaDependencyInjectionException>(() => provider.GetRequiredService<__t0__Lazy<__t0__Task[]>>());
        Assert.Contains(".Lazy<", error.Message, StringComparison.Ordinal);
        Assert.Contains("DependencyInjectionTests+Task[]>'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ValidateOnBuild_ReportsMissingAndCaptiveDependenciesWithoutCreatingServices()
    {
        var created = 0;
        var missing = new VelaServiceCollection();
        missing.AddTransient<IGreeter, Greeter>(
            _ =>
            {
                created++;
                return new Greeter("unused");
            },
            VelaServiceDependency.Required(typeof(MissingService)));
        var missingError = Assert.Throws<VelaDependencyInjectionException>(() => missing.BuildServiceProvider(validateOnBuild: true));
        Assert.Contains("requires missing service", missingError.Message, StringComparison.Ordinal);
        Assert.Equal(0, created);

        var captive = new VelaServiceCollection();
        captive.AddScoped<ScopedService>(_ => new ScopedService());
        captive.AddSingleton<CaptiveService, CaptiveService>(
            provider => new CaptiveService(provider.GetRequiredService<ScopedService>()),
            VelaServiceDependency.Required(typeof(ScopedService)));
        var captiveError = Assert.Throws<VelaDependencyInjectionException>(() => captive.BuildServiceProvider(validateOnBuild: true));
        Assert.Contains("captures scoped service", captiveError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ContainerCreatedDisposables_AreDisposedInReverseOrder_ExternalInstancesAreNotDisposed()
    {
        var disposed = new List<string>();
        var external = new DisposableService("external", disposed);
        var services = new VelaServiceCollection();
        services.AddSingleton<DisposableService>(external);
        services.AddScoped<ScopedDisposable>(_ => new ScopedDisposable(disposed));
        services.AddTransient<TransientDisposable>(_ => new TransientDisposable(disposed));
        var provider = services.BuildServiceProvider();
        var scope = provider.CreateScope();
        _ = scope.ServiceProvider.GetRequiredService<ScopedDisposable>();
        _ = scope.ServiceProvider.GetRequiredService<TransientDisposable>();

        scope.Dispose();
        Assert.Equal(["transient", "scoped"], disposed);
        provider.Dispose();
        Assert.False(external.Disposed);
    }

    [Fact]
    public void SingletonCreation_IsThreadSafe()
    {
        var created = 0;
        var services = new VelaServiceCollection();
        services.AddSingleton<SingletonService>(_ =>
        {
            Interlocked.Increment(ref created);
            Thread.Sleep(10);
            return new SingletonService();
        });
        using var provider = services.BuildServiceProvider();

        var results = new SingletonService[32];
        Parallel.For(0, results.Length, index => results[index] = provider.GetRequiredService<SingletonService>());
        Assert.Equal(1, created);
        Assert.All(results, result => Assert.Same(results[0], result));
    }

    private interface IGreeter
    {
        string Name { get; }
    }

    private sealed class Greeter(string name) : IGreeter
    {
        public string Name { get; } = name;
    }

    private sealed class SingletonService;

    private sealed class ScopedService;

    private sealed class TransientService;

    private sealed class MissingService;

    private sealed class __t0__Task;

    private sealed class __t0__Lazy<T>;

    private sealed class CaptiveService(ScopedService scoped)
    {
        public ScopedService Scoped { get; } = scoped;
    }

    private sealed class CycleA(CycleB other)
    {
        public CycleB Other { get; } = other;
    }

    private sealed class CycleB(CycleA other)
    {
        public CycleA Other { get; } = other;
    }

    private class DisposableService(string name, List<string> disposed) : IDisposable
    {
        public bool Disposed { get; private set; }

        public void Dispose()
        {
            Disposed = true;
            disposed.Add(name);
        }
    }

    private sealed class ScopedDisposable(List<string> disposed) : DisposableService("scoped", disposed);

    private sealed class TransientDisposable(List<string> disposed) : DisposableService("transient", disposed);
}
