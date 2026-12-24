namespace Vela.Runtime;

/// <summary>Controls how long a container-created service instance lives.</summary>
public enum VelaServiceLifetime
{
    /// <summary>One instance is created for the root provider and reused everywhere.</summary>
    Singleton,

    /// <summary>One instance is created per service scope.</summary>
    Scoped,

    /// <summary>A new instance is created on every resolution.</summary>
    Transient,
}

/// <summary>Thrown when dependency registrations or resolutions are invalid.</summary>
/// <param name="message">The dependency-injection failure.</param>
/// <param name="innerException">The factory or constructor failure.</param>
/// <param name="sourceLocation">The originating Vela source location.</param>
public sealed class VelaDependencyInjectionException(string message, Exception? innerException = null, string? sourceLocation = null)
    : VelaRuntimeException(message, sourceLocation, innerException)
{
    /// <summary>Gives the same failure with the line of the program that asked for the service.</summary>
    internal VelaDependencyInjectionException At(string sourceLocation) => new(Message, InnerException, sourceLocation);
}

/// <summary>Describes one constructor dependency declared by the compiler for build-time graph validation.</summary>
public sealed record VelaServiceDependency(Type ServiceType, object? Key, bool IsOptional, bool IsMany)
{
    /// <summary>Creates a required single-service dependency.</summary>
    /// <param name="serviceType">The service type.</param>
    /// <returns>The dependency descriptor.</returns>
    public static VelaServiceDependency Required(Type serviceType) => new(serviceType, null, false, false);

    /// <summary>Creates an optional single-service dependency.</summary>
    /// <param name="serviceType">The service type.</param>
    /// <returns>The dependency descriptor.</returns>
    public static VelaServiceDependency Optional(Type serviceType) => new(serviceType, null, true, false);

    /// <summary>Creates a dependency on every registration of a service type.</summary>
    /// <param name="serviceType">The element service type.</param>
    /// <returns>The dependency descriptor.</returns>
    public static VelaServiceDependency Many(Type serviceType) => new(serviceType, null, true, true);
}

/// <summary>An immutable service registration in a <see cref="VelaServiceCollection"/>.</summary>
public sealed class VelaServiceDescriptor
{
    internal VelaServiceDescriptor(
        Type serviceType,
        Type implementationType,
        object? key,
        VelaServiceLifetime lifetime,
        Func<VelaServiceProvider, object?>? factory,
        object? instance,
        IReadOnlyList<VelaServiceDependency> dependencies)
    {
        ServiceType = serviceType;
        ImplementationType = implementationType;
        Key = key;
        Lifetime = lifetime;
        Factory = factory;
        Instance = instance;
        Dependencies = dependencies;
    }

    /// <summary>Gets the type used to resolve the service.</summary>
    public Type ServiceType { get; }

    /// <summary>Gets the implementation type when the compiler or a typed factory supplies one.</summary>
    public Type ImplementationType { get; }

    /// <summary>Gets the keyed-service key, or null for the unkeyed registration.</summary>
    public object? Key { get; }

    /// <summary>Gets the service lifetime.</summary>
    public VelaServiceLifetime Lifetime { get; }

    /// <summary>Gets constructor dependencies declared by the compiler for automatic registrations.</summary>
    public IReadOnlyList<VelaServiceDependency> Dependencies { get; }

    internal Func<VelaServiceProvider, object?>? Factory { get; }

    internal object? Instance { get; }

    internal bool IsExternalInstance => Factory is null;
}

/// <summary>Contains the special key that matches every keyed-service lookup, following Microsoft DI semantics.</summary>
public static class VelaServiceKey
{
    /// <summary>Gets the sentinel key used to register or query fallback keyed services.</summary>
    public static object AnyKey { get; } = new AnyKeyMarker();

    private sealed class AnyKeyMarker
    {
        public override string ToString() => "AnyKey";
    }
}

/// <summary>A composition-root collection of service registrations, modeled on Microsoft's IServiceCollection.</summary>
#pragma warning disable CA1711 // ServiceCollection intentionally mirrors Microsoft DI terminology.
public sealed class VelaServiceCollection
#pragma warning restore CA1711
{
    private readonly List<VelaServiceDescriptor> _descriptors = [];

    /// <summary>Gets registrations in insertion order.</summary>
    public IReadOnlyList<VelaServiceDescriptor> Descriptors => _descriptors;

    /// <summary>Gets the number of registrations.</summary>
    public int Count => _descriptors.Count;

    /// <summary>Adds an externally owned singleton instance. The container does not dispose it.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="instance">The existing instance.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddSingleton<TService>(TService instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return AddInstance(null, instance);
    }

    /// <summary>Adds a keyed externally owned singleton instance. The container does not dispose it.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="instance">The existing instance.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedSingleton<TService>(object? key, TService instance)
    {
        ArgumentNullException.ThrowIfNull(instance);
        return AddInstance(key, instance);
    }

    /// <summary>Adds a singleton created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory receiving the root provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddSingleton<TService>(Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Singleton, null, factory);

    /// <summary>Adds a scoped service created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory receiving the resolving scope provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddScoped<TService>(Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Scoped, null, factory);

    /// <summary>Adds a transient service created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory receiving the resolving provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddTransient<TService>(Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Transient, null, factory);

    /// <summary>Adds a keyed singleton created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The factory receiving the root provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedSingleton<TService>(object? key, Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Singleton, key, factory);

    /// <summary>Adds a keyed scoped service created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The factory receiving the resolving scope provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedScoped<TService>(object? key, Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Scoped, key, factory);

    /// <summary>Adds a keyed transient service created by a factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The factory receiving the resolving provider.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedTransient<TService>(object? key, Func<VelaServiceProvider, TService> factory) =>
        AddFactory(VelaServiceLifetime.Transient, key, factory);

    /// <summary>Adds a singleton implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddSingleton<TService, TImplementation>(
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Singleton, null, factory, dependencies);

    /// <summary>Adds a scoped implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddScoped<TService, TImplementation>(
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Scoped, null, factory, dependencies);

    /// <summary>Adds a transient implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddTransient<TService, TImplementation>(
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Transient, null, factory, dependencies);

    /// <summary>Adds a keyed singleton implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedSingleton<TService, TImplementation>(
        object? key,
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Singleton, key, factory, dependencies);

    /// <summary>Adds a keyed scoped implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedScoped<TService, TImplementation>(
        object? key,
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Scoped, key, factory, dependencies);

    /// <summary>Adds a keyed transient implementation using a compiler-generated constructor factory.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <typeparam name="TImplementation">The implementation type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="factory">The generated constructor factory.</param>
    /// <param name="dependencies">Declared constructor dependencies.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection AddKeyedTransient<TService, TImplementation>(
        object? key,
        Func<VelaServiceProvider, TImplementation> factory,
        params VelaServiceDependency[] dependencies)
        where TImplementation : TService => AddImplementation<TService, TImplementation>(VelaServiceLifetime.Transient, key, factory, dependencies);

    /// <summary>Adds a singleton factory only when the unkeyed service has no registration.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection TryAddSingleton<TService>(Func<VelaServiceProvider, TService> factory) =>
        TryAddFactory(VelaServiceLifetime.Singleton, factory);

    /// <summary>Adds a scoped factory only when the unkeyed service has no registration.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection TryAddScoped<TService>(Func<VelaServiceProvider, TService> factory) =>
        TryAddFactory(VelaServiceLifetime.Scoped, factory);

    /// <summary>Adds a transient factory only when the unkeyed service has no registration.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="factory">The factory.</param>
    /// <returns>This collection.</returns>
    public VelaServiceCollection TryAddTransient<TService>(Func<VelaServiceProvider, TService> factory) =>
        TryAddFactory(VelaServiceLifetime.Transient, factory);

    /// <summary>Removes every registration for a service type and key.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key, or null for unkeyed services.</param>
    /// <returns>The number of removed registrations.</returns>
    public int RemoveAll<TService>(object? key = null) => _descriptors.RemoveAll(descriptor =>
        descriptor.ServiceType == typeof(TService) && Equals(descriptor.Key, key));

    /// <summary>Removes all registrations.</summary>
    public void Clear() => _descriptors.Clear();

    /// <summary>Builds an immutable root provider from a snapshot of this collection.</summary>
    /// <param name="validateScopes">Whether scoped resolution from root and captive scoped dependencies are rejected.</param>
    /// <param name="validateOnBuild">Whether declared constructor graphs are checked for missing services, cycles, and captive dependencies.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The root service provider.</returns>
    public VelaServiceProvider BuildServiceProvider(bool validateScopes = true, bool validateOnBuild = false, string? sourceLocation = null)
    {
        try
        {
            return new([.. _descriptors], validateScopes, validateOnBuild);
        }
        catch (VelaDependencyInjectionException failure) when (failure.SourceLocation is null && sourceLocation is not null)
        {
            throw failure.At(sourceLocation);
        }
    }

    private VelaServiceCollection AddInstance<TService>(object? key, TService instance)
    {
        _descriptors.Add(new VelaServiceDescriptor(
            typeof(TService),
            instance!.GetType(),
            key,
            VelaServiceLifetime.Singleton,
            null,
            instance,
            []));
        return this;
    }

    private VelaServiceCollection AddFactory<TService>(
        VelaServiceLifetime lifetime,
        object? key,
        Func<VelaServiceProvider, TService> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        _descriptors.Add(new VelaServiceDescriptor(
            typeof(TService),
            typeof(TService),
            key,
            lifetime,
            provider => factory(provider),
            null,
            []));
        return this;
    }

    private VelaServiceCollection AddImplementation<TService, TImplementation>(
        VelaServiceLifetime lifetime,
        object? key,
        Func<VelaServiceProvider, TImplementation> factory,
        VelaServiceDependency[] dependencies)
        where TImplementation : TService
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(dependencies);
        _descriptors.Add(new VelaServiceDescriptor(
            typeof(TService),
            typeof(TImplementation),
            key,
            lifetime,
            provider => factory(provider),
            null,
            [.. dependencies]));
        return this;
    }

    private VelaServiceCollection TryAddFactory<TService>(
        VelaServiceLifetime lifetime,
        Func<VelaServiceProvider, TService> factory) =>
        _descriptors.Exists(static descriptor => descriptor.ServiceType == typeof(TService) && descriptor.Key is null)
            ? this
            : AddFactory(lifetime, null, factory);
}
