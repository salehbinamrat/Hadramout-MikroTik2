namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// Minimal zero-dependency DI container for Desktop services and ViewModels.
/// </summary>
public sealed class DesktopServiceContainer : IDisposable
{
    private readonly Dictionary<Type, Func<DesktopServiceContainer, object>> factories = [];
    private readonly Dictionary<Type, object> singletons = [];
    private readonly List<IDisposable> ownedDisposables = [];
    private readonly Lock sync = new();
    private bool disposed;

    public void RegisterSingleton<TService>(TService instance) where TService : class
    {
        ArgumentNullException.ThrowIfNull(instance);
        lock (sync)
        {
            ThrowIfDisposed();
            singletons[typeof(TService)] = instance;
            if (instance is IDisposable disposable)
            {
                ownedDisposables.Add(disposable);
            }
        }
    }

    public void RegisterSingleton<TService>(Func<DesktopServiceContainer, TService> factory) where TService : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (sync)
        {
            ThrowIfDisposed();
            factories[typeof(TService)] = c =>
            {
                if (c.singletons.TryGetValue(typeof(TService), out object? existing))
                {
                    return existing;
                }

                TService created = factory(c);
                c.singletons[typeof(TService)] = created;
                if (created is IDisposable disposable)
                {
                    c.ownedDisposables.Add(disposable);
                }

                return created;
            };
        }
    }

    public void RegisterTransient<TService>(Func<DesktopServiceContainer, TService> factory) where TService : class
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (sync)
        {
            ThrowIfDisposed();
            factories[typeof(TService)] = c => factory(c);
        }
    }

    public TService Resolve<TService>() where TService : class
    {
        lock (sync)
        {
            ThrowIfDisposed();

            if (singletons.TryGetValue(typeof(TService), out object? instance))
            {
                return (TService)instance;
            }

            if (factories.TryGetValue(typeof(TService), out Func<DesktopServiceContainer, object>? factory))
            {
                return (TService)factory(this);
            }

            throw new InvalidOperationException($"Service '{typeof(TService).FullName}' is not registered.");
        }
    }

    public void Dispose()
    {
        lock (sync)
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            for (int i = ownedDisposables.Count - 1; i >= 0; i--)
            {
                ownedDisposables[i].Dispose();
            }

            ownedDisposables.Clear();
            singletons.Clear();
            factories.Clear();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
    }
}
