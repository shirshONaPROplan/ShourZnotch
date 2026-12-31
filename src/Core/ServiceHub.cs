namespace ShourZnotch.Core;

sealed class ServiceHub : IServiceHub
{
    readonly object _gate = new();
    readonly Dictionary<Type, object> _map = new();

    public void Add<T>(T service) where T : class { lock (_gate) _map[typeof(T)] = service; }

    public void Remove<T>(T service) where T : class
    {
        lock (_gate)
            if (_map.TryGetValue(typeof(T), out var current) && ReferenceEquals(current, service)) _map.Remove(typeof(T));
    }

    public T? Get<T>() where T : class { lock (_gate) return _map.TryGetValue(typeof(T), out var s) ? (T)s : null; }
}
