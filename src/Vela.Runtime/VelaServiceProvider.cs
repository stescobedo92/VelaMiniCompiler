using System.Threading;

namespace Vela.Runtime;

/// <summary>A disposable scope whose provider owns one instance of each scoped service.</summary>
public sealed class VelaServiceScope : IDisposable, IAsyncDisposable
{
    internal VelaServiceScope(VelaServiceProvider provider) => ServiceProvider = provider;

    /// <summary>Gets the provider scoped to this scope.</summary>
    public VelaServiceProvider ServiceProvider { get; }

    /// <summary>Disposes scoped and transient services created through this scope in reverse creation order.</summary>
    public void Dispose() => ServiceProvider.Dispose();

    /// <summary>Asynchronously disposes scoped and transient services created through this scope.</summary>
    /// <returns>A task that completes when disposal finishes.</returns>
    public ValueTask DisposeAsync() => ServiceProvider.DisposeAsync();
}

/// <summary>Resolves services from an immutable registration snapshot with Microsoft DI lifetime semantics.</summary>
public sealed class VelaServiceProvider : IServiceProvider, IDisposable, IAsyncDisposable
{
    private static readonly AsyncLocal<VelaServiceDescriptor[]?> ResolutionStack = new();

    private readonly VelaServiceProvider _root;
    private readonly VelaServiceDescriptor[] _allDescriptors;
    private readonly IReadOnlyDictionary<ServiceIdentity, VelaServiceDescriptor[]> _descriptorsByIdentity;
    private readonly bool _validateScopes;
    private readonly object _sync = new();
    private readonly Dictionary<VelaServiceDescriptor, object> _singletonCache = [];
    private readonly Dictionary<VelaServiceDescriptor, object> _scopedCache = [];
    private readonly List<object> _disposables = [];
    private readonly HashSet<object> _trackedDisposables = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<VelaServiceProvider> _openScopes = new(ReferenceEqualityComparer.Instance);
    private int _disposed;

    internal VelaServiceProvider(VelaServiceDescriptor[] descriptors, bool validateScopes, bool validateOnBuild)
    {
        _root = this;
        IsScope = false;
        _validateScopes = validateScopes;
        _allDescriptors = descriptors;
        _descriptorsByIdentity = BuildIndex(descriptors);
        if (validateOnBuild)
        {
            ValidateGraph(descriptors, _descriptorsByIdentity, validateScopes);
        }
    }

    private VelaServiceProvider(VelaServiceProvider root)
    {
        _root = root;
        IsScope = true;
        _validateScopes = root._validateScopes;
        _allDescriptors = root._allDescriptors;
        _descriptorsByIdentity = root._descriptorsByIdentity;
    }

    /// <summary>Gets whether this provider represents a scope rather than the root.</summary>
    public bool IsScope { get; }

    /// <summary>Gets the root provider that owns singleton services.</summary>
    public VelaServiceProvider Root => _root;

    /// <summary>Creates a new scope. Scopes created from another scope share the same root.</summary>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>A disposable service scope.</returns>
    public VelaServiceScope CreateScope(string? sourceLocation = null)
    {
        ThrowIfDisposed(sourceLocation);
        _root.ThrowIfDisposed(sourceLocation);
        var provider = new VelaServiceProvider(_root);
        lock (_root._sync)
        {
            _ = _root._openScopes.Add(provider);
        }

        return new VelaServiceScope(provider);
    }

    /// <summary>Resolves the last unkeyed registration or throws when none exists.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The resolved service.</returns>
    public TService GetRequiredService<TService>(string? sourceLocation = null) => (TService)ResolveSingle(typeof(TService), null, required: true, sourceLocation)!;

    /// <summary>Resolves the last keyed registration or throws when none exists.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The resolved service.</returns>
    public TService GetRequiredKeyedService<TService>(object? key, string? sourceLocation = null) => (TService)ResolveSingle(typeof(TService), key, required: true, sourceLocation)!;

    /// <summary>Resolves the last unkeyed registration without throwing when none exists.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The resolved service, or an empty option.</returns>
    public Option<TService> TryGetService<TService>(string? sourceLocation = null) => TryGetKeyedService<TService>(null, sourceLocation);

    /// <summary>Resolves the last keyed registration without throwing when none exists.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>The resolved service, or an empty option.</returns>
    public Option<TService> TryGetKeyedService<TService>(object? key, string? sourceLocation = null)
    {
        var value = ResolveSingle(typeof(TService), key, required: false, sourceLocation);
        return value is null ? Option.None<TService>() : Option.Some((TService)value);
    }

    /// <summary>Resolves a service, invoking a fallback only when no registration exists.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="fallback">The default value factory used by optional constructor parameters.</param>
    /// <returns>The resolved or default service.</returns>
    public TService GetServiceOrElse<TService>(Func<TService> fallback)
    {
        ArgumentNullException.ThrowIfNull(fallback);
        return TryGetService<TService>().Match(static value => value, fallback);
    }

    /// <summary>Resolves every unkeyed registration in registration order.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <returns>All resolved services.</returns>
    public IReadOnlyList<TService> GetServices<TService>() => GetKeyedServices<TService>(null);

    /// <summary>Resolves every matching keyed registration in registration order.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key; AnyKey returns every keyed registration.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>All resolved services.</returns>
    public IReadOnlyList<TService> GetKeyedServices<TService>(object? key, string? sourceLocation = null) => [.. ResolveMany(typeof(TService), key, sourceLocation).Cast<TService>()];

    /// <summary>Resolves every unkeyed registration as a Vela list.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>All resolved services.</returns>
    public VelaVector<TService> GetServicesVector<TService>(string? sourceLocation = null) => new(GetKeyedServices<TService>(null, sourceLocation));

    /// <summary>Resolves every matching keyed registration as a Vela list.</summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="key">The keyed-service key.</param>
    /// <param name="sourceLocation">The originating Vela source location.</param>
    /// <returns>All resolved services.</returns>
    public VelaVector<TService> GetKeyedServicesVector<TService>(object? key, string? sourceLocation = null) => new(GetKeyedServices<TService>(key, sourceLocation));

    /// <inheritdoc />
    public object? GetService(Type serviceType)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(VelaServiceProvider) || serviceType == typeof(IServiceProvider)
            ? this
            : ResolveSingle(serviceType, null, required: false, null);
    }
    private object? ResolveSingle(Type serviceType, object? key, bool required, string? sourceLocation)
    {
        try
        {
            return ResolveSingle(serviceType, key, required);
        }
        catch (VelaDependencyInjectionException failure) when (failure.SourceLocation is null && sourceLocation is not null)
        {
            throw failure.At(sourceLocation);
        }
    }

    private object? ResolveSingle(Type serviceType, object? key, bool required)
    {
        if (serviceType == typeof(VelaServiceProvider) || serviceType == typeof(IServiceProvider))
        {
            return this;
        }

        var descriptors = FindDescriptors(serviceType, key, forMany: false);
        if (descriptors.Length == 0)
        {
            return required ? throw MissingService(serviceType, key) : null;
        }

        return ResolveDescriptor(descriptors[^1]);
    }

    private object[] ResolveMany(Type serviceType, object? key, string? sourceLocation)
    {
        try
        {
            return ResolveMany(serviceType, key);
        }
        catch (VelaDependencyInjectionException failure) when (failure.SourceLocation is null && sourceLocation is not null)
        {
            throw failure.At(sourceLocation);
        }
    }

    private object[] ResolveMany(Type serviceType, object? key)
    {
        var descriptors = FindDescriptors(serviceType, key, forMany: true);
        var services = new object[descriptors.Length];
        for (var index = 0; index < descriptors.Length; index++)
        {
            services[index] = ResolveDescriptor(descriptors[index]);
        }

        return services;
    }

    private VelaServiceDescriptor[] FindDescriptors(Type serviceType, object? key, bool forMany)
    {
        if (ReferenceEquals(key, VelaServiceKey.AnyKey))
        {
            if (!forMany)
            {
                throw new VelaDependencyInjectionException("AnyKey cannot be used to resolve a single service. Resolve all keyed services or use an exact key.");
            }

            return _allDescriptors.Where(descriptor => descriptor.ServiceType == serviceType && descriptor.Key is not null).ToArray();
        }

        if (_descriptorsByIdentity.TryGetValue(new ServiceIdentity(serviceType, key), out var exact))
        {
            return exact;
        }

        return key is not null
            && _descriptorsByIdentity.TryGetValue(new ServiceIdentity(serviceType, VelaServiceKey.AnyKey), out var fallback)
                ? fallback
                : [];
    }

    private object ResolveDescriptor(VelaServiceDescriptor descriptor)
    {
        ThrowIfDisposed();
        _root.ThrowIfDisposed();
        if (descriptor.IsExternalInstance)
        {
            return descriptor.Instance!;
        }

        var stack = ResolutionStack.Value ?? [];
        if (stack.Contains(descriptor))
        {
            throw new VelaDependencyInjectionException($"Circular dependency detected: {FormatChain(stack, descriptor)}.");
        }

        if (_validateScopes && descriptor.Lifetime == VelaServiceLifetime.Scoped)
        {
            var singleton = stack.LastOrDefault(static item => item.Lifetime == VelaServiceLifetime.Singleton);
            if (singleton is not null)
            {
                throw new VelaDependencyInjectionException(
                    $"Cannot consume scoped service '{FormatType(descriptor.ServiceType)}' from singleton '{FormatType(singleton.ServiceType)}'.");
            }

            if (!IsScope)
            {
                throw new VelaDependencyInjectionException(
                    $"Cannot resolve scoped service '{FormatType(descriptor.ServiceType)}' from the root provider. Create a scope first.");
            }
        }

        return descriptor.Lifetime switch
        {
            VelaServiceLifetime.Singleton => ResolveSingleton(descriptor),
            VelaServiceLifetime.Scoped => ResolveScoped(descriptor),
            _ => CreateTracked(descriptor, this, this),
        };
    }

    private object ResolveSingleton(VelaServiceDescriptor descriptor)
    {
        lock (_root._sync)
        {
            if (_root._singletonCache.TryGetValue(descriptor, out var cached))
            {
                return cached;
            }

            var created = CreateTracked(descriptor, _root, _root);
            _root._singletonCache[descriptor] = created;
            return created;
        }
    }

    private object ResolveScoped(VelaServiceDescriptor descriptor)
    {
        var owner = IsScope ? this : _root;
        lock (_root._sync)
        {
            if (owner._scopedCache.TryGetValue(descriptor, out var cached))
            {
                return cached;
            }

            var created = CreateTracked(descriptor, owner, owner);
            owner._scopedCache[descriptor] = created;
            return created;
        }
    }

    private static object CreateTracked(VelaServiceDescriptor descriptor, VelaServiceProvider factoryProvider, VelaServiceProvider disposalOwner)
    {
        var created = CreateInstance(descriptor, factoryProvider);
        disposalOwner.TrackDisposable(created);
        return created;
    }

    private static object CreateInstance(VelaServiceDescriptor descriptor, VelaServiceProvider factoryProvider)
    {
        var previous = ResolutionStack.Value;
        ResolutionStack.Value = [.. previous ?? [], descriptor];
        try
        {
            var created = descriptor.Factory!(factoryProvider);
            return created ?? throw new VelaDependencyInjectionException(
                $"The factory for service '{FormatType(descriptor.ServiceType)}' returned null.");
        }
        catch (Exception exception) when (exception is not (VelaRuntimeException or OutOfMemoryException))
        {
            // A Vela failure, such as a database that cannot be opened, already says what happened and where.
            throw new VelaDependencyInjectionException(
                $"Failed to create service '{FormatType(descriptor.ServiceType)}' with implementation '{FormatType(descriptor.ImplementationType)}'.",
                exception);
        }
        finally
        {
            ResolutionStack.Value = previous;
        }
    }

    private void TrackDisposable(object instance)
    {
        if (instance is not (IDisposable or IAsyncDisposable) || ReferenceEquals(instance, this))
        {
            return;
        }

        lock (_root._sync)
        {
            if (_trackedDisposables.Add(instance))
            {
                _disposables.Add(instance);
            }
        }
    }

    private static VelaDependencyInjectionException MissingService(Type serviceType, object? key)
    {
        var stack = ResolutionStack.Value ?? [];
        var chain = stack.Length == 0 ? string.Empty : $" Resolution chain: {string.Join(" -> ", stack.Select(static descriptor => FormatType(descriptor.ServiceType)))} -> {FormatType(serviceType)}.";
        var keyText = key is null ? string.Empty : $" with key '{key}'";
        return new VelaDependencyInjectionException($"No service for type '{FormatType(serviceType)}'{keyText} has been registered.{chain}");
    }

    private void ThrowIfDisposed(string? sourceLocation = null)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            throw new VelaDependencyInjectionException($"The service {(IsScope ? "scope" : "provider")} is closed.", null, sourceLocation);
        }
    }

    private static Dictionary<ServiceIdentity, VelaServiceDescriptor[]> BuildIndex(VelaServiceDescriptor[] descriptors) =>
        descriptors
            .GroupBy(static descriptor => new ServiceIdentity(descriptor.ServiceType, descriptor.Key))
            .ToDictionary(static group => group.Key, static group => group.ToArray());

    private static string FormatChain(IEnumerable<VelaServiceDescriptor> stack, VelaServiceDescriptor next) =>
        string.Join(" -> ", stack.Append(next).Select(static descriptor => FormatType(descriptor.ServiceType)));

    private static string FormatType(Type type)
    {
        if (!type.IsGenericType)
        {
            return (type.FullName ?? type.Name).Replace(type.Name, VelaTypeName.Of(type), StringComparison.Ordinal);
        }

        var name = VelaTypeName.Of(type);
        var tick = name.IndexOf('`', StringComparison.Ordinal);
        if (tick >= 0)
        {
            name = name[..tick];
        }

        return $"{type.Namespace}.{name}<{string.Join(", ", type.GetGenericArguments().Select(FormatType))}>";
    }

    private readonly record struct ServiceIdentity(Type ServiceType, object? Key);
    private static void ValidateGraph(
        VelaServiceDescriptor[] descriptors,
        IReadOnlyDictionary<ServiceIdentity, VelaServiceDescriptor[]> index,
        bool validateScopes)
    {
        var errors = new List<string>();
        var graph = new Dictionary<VelaServiceDescriptor, VelaServiceDescriptor[]>(ReferenceEqualityComparer.Instance);
        foreach (var descriptor in descriptors)
        {
            var targets = new List<VelaServiceDescriptor>();
            foreach (var dependency in descriptor.Dependencies)
            {
                if (dependency.ServiceType == typeof(VelaServiceProvider) || dependency.ServiceType == typeof(IServiceProvider))
                {
                    continue;
                }

                var matches = FindValidationDescriptors(descriptors, index, dependency);
                if (matches.Length == 0)
                {
                    if (!dependency.IsOptional && !dependency.IsMany)
                    {
                        errors.Add($"Service '{FormatType(descriptor.ServiceType)}' requires missing service '{FormatType(dependency.ServiceType)}'.");
                    }

                    continue;
                }

                targets.AddRange(dependency.IsMany ? matches : [matches[^1]]);
            }

            graph[descriptor] = [.. targets.Distinct()];
        }

        DetectCycles(graph, errors);
        if (validateScopes)
        {
            foreach (var singleton in descriptors.Where(static descriptor => descriptor.Lifetime == VelaServiceLifetime.Singleton && !descriptor.IsExternalInstance))
            {
                var visited = new HashSet<VelaServiceDescriptor>(ReferenceEqualityComparer.Instance);
                var pending = new Stack<VelaServiceDescriptor>(graph[singleton]);
                while (pending.TryPop(out var current))
                {
                    if (!visited.Add(current))
                    {
                        continue;
                    }

                    if (current.Lifetime == VelaServiceLifetime.Scoped)
                    {
                        errors.Add($"Singleton '{FormatType(singleton.ServiceType)}' captures scoped service '{FormatType(current.ServiceType)}'.");
                        continue;
                    }

                    foreach (var next in graph[current])
                    {
                        pending.Push(next);
                    }
                }
            }
        }

        if (errors.Count > 0)
        {
            throw new VelaDependencyInjectionException("Service validation failed:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Distinct(StringComparer.Ordinal)));
        }
    }

    private static VelaServiceDescriptor[] FindValidationDescriptors(
        VelaServiceDescriptor[] all,
        IReadOnlyDictionary<ServiceIdentity, VelaServiceDescriptor[]> index,
        VelaServiceDependency dependency)
    {
        if (ReferenceEquals(dependency.Key, VelaServiceKey.AnyKey))
        {
            return dependency.IsMany
                ? all.Where(descriptor => descriptor.ServiceType == dependency.ServiceType && descriptor.Key is not null).ToArray()
                : throw new VelaDependencyInjectionException("AnyKey cannot identify a single constructor dependency.");
        }

        if (index.TryGetValue(new ServiceIdentity(dependency.ServiceType, dependency.Key), out var exact))
        {
            return exact;
        }

        return dependency.Key is not null
            && index.TryGetValue(new ServiceIdentity(dependency.ServiceType, VelaServiceKey.AnyKey), out var fallback)
                ? fallback
                : [];
    }

    private static void DetectCycles(IReadOnlyDictionary<VelaServiceDescriptor, VelaServiceDescriptor[]> graph, List<string> errors)
    {
        var state = new Dictionary<VelaServiceDescriptor, int>(ReferenceEqualityComparer.Instance);
        var path = new List<VelaServiceDescriptor>();

        void Visit(VelaServiceDescriptor descriptor)
        {
            state[descriptor] = 1;
            path.Add(descriptor);
            foreach (var target in graph[descriptor])
            {
                if (!state.TryGetValue(target, out var targetState))
                {
                    Visit(target);
                }
                else if (targetState == 1)
                {
                    var start = path.IndexOf(target);
                    errors.Add($"Circular dependency detected: {FormatChain(path.Skip(start), target)}.");
                }
            }

            path.RemoveAt(path.Count - 1);
            state[descriptor] = 2;
        }

        foreach (var descriptor in graph.Keys)
        {
            if (!state.ContainsKey(descriptor))
            {
                Visit(descriptor);
            }
        }
    }

    /// <summary>Disposes container-created services owned by this provider in reverse creation order.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var errors = new List<Exception>();
        if (!IsScope)
        {
            foreach (var scope in SnapshotOpenScopes().Reverse())
            {
                try
                {
                    scope.Dispose();
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }
        }
        else
        {
            lock (_root._sync)
            {
                _ = _root._openScopes.Remove(this);
            }
        }

        foreach (var disposable in SnapshotDisposables().Reverse())
        {
            try
            {
                if (disposable is IDisposable syncDisposable)
                {
                    syncDisposable.Dispose();
                }
                else if (disposable is IAsyncDisposable asyncDisposable)
                {
                    asyncDisposable.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        ClearCaches();
        Disposal.ThrowIfAny(errors);
    }

    /// <summary>Asynchronously disposes container-created services owned by this provider in reverse creation order.</summary>
    /// <returns>A task that completes when disposal finishes.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        var errors = new List<Exception>();
        if (!IsScope)
        {
            foreach (var scope in SnapshotOpenScopes().Reverse())
            {
                try
                {
                    await scope.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }
        }
        else
        {
            lock (_root._sync)
            {
                _ = _root._openScopes.Remove(this);
            }
        }

        foreach (var disposable in SnapshotDisposables().Reverse())
        {
            try
            {
                if (disposable is IAsyncDisposable asyncDisposable)
                {
                    await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                }
                else if (disposable is IDisposable syncDisposable)
                {
                    syncDisposable.Dispose();
                }
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }

        ClearCaches();
        Disposal.ThrowIfAny(errors);
    }

    private VelaServiceProvider[] SnapshotOpenScopes()
    {
        lock (_sync)
        {
            return [.. _openScopes];
        }
    }

    private object[] SnapshotDisposables()
    {
        lock (_root._sync)
        {
            var snapshot = _disposables.ToArray();
            _disposables.Clear();
            _trackedDisposables.Clear();
            return snapshot;
        }
    }

    private void ClearCaches()
    {
        lock (_root._sync)
        {
            _scopedCache.Clear();
            if (!IsScope)
            {
                _singletonCache.Clear();
                _openScopes.Clear();
            }
        }
    }
}
