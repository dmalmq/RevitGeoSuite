using System;
using System.Collections.Generic;

namespace RevitGeoSuite.Verticals.Scope;

/// <summary>
/// Generic, Revit-API-free lazy view/resource scope contract enforcing:
/// <list type="bullet">
/// <item><description>Zero factory invocations until <see cref="GetOrCreateView"/> or <see cref="EnsureCreated"/> is explicitly called.</description></item>
/// <item><description>At most one creation per key, cached for subsequent lookups.</description></item>
/// <item><description>Safe, idempotent disposal that cleans up only materialized views and never leaks on exceptions.</description></item>
/// </list>
/// </summary>
public sealed class LazyViewScope<TKey, TView> : IDisposable
    where TKey : notnull
    where TView : class
{
    private readonly List<TKey> _registeredKeys = new List<TKey>();
    private readonly HashSet<TKey> _registeredKeySet;
    private readonly Dictionary<TKey, TView> _createdViews;
    private readonly Func<TKey, TView?> _createSingleView;
    private readonly Func<IReadOnlyList<TKey>, IReadOnlyDictionary<TKey, TView>>? _createBatchViews;
    private readonly Action<IReadOnlyCollection<TView>> _disposeViews;
    private readonly bool _keepViewsOnDispose;
    private bool _disposed;

    public LazyViewScope(
        IEnumerable<TKey> registeredKeys,
        Func<TKey, TView?> createSingleView,
        Action<IReadOnlyCollection<TView>> disposeViews,
        bool keepViewsOnDispose = false,
        Func<IReadOnlyList<TKey>, IReadOnlyDictionary<TKey, TView>>? createBatchViews = null,
        IEqualityComparer<TKey>? comparer = null)
    {
        if (registeredKeys is null)
        {
            throw new ArgumentNullException(nameof(registeredKeys));
        }

        _createSingleView = createSingleView ?? throw new ArgumentNullException(nameof(createSingleView));
        _disposeViews = disposeViews ?? throw new ArgumentNullException(nameof(disposeViews));
        _keepViewsOnDispose = keepViewsOnDispose;
        _createBatchViews = createBatchViews;

        IEqualityComparer<TKey> effectiveComparer = comparer ?? EqualityComparer<TKey>.Default;
        _registeredKeySet = new HashSet<TKey>(effectiveComparer);
        _createdViews = new Dictionary<TKey, TView>(effectiveComparer);

        foreach (TKey key in registeredKeys)
        {
            if (_registeredKeySet.Add(key))
            {
                _registeredKeys.Add(key);
            }
        }
    }

    /// <summary>Number of views registered for lazy creation.</summary>
    public int RegisteredCount => _registeredKeys.Count;

    /// <summary>Number of views actually materialized so far.</summary>
    public int CreatedViewCount => _createdViews.Count;

    /// <summary>True once at least one view has been materialized.</summary>
    public bool HasCreatedViews => _createdViews.Count > 0;

    /// <summary>True after <see cref="Dispose"/> has completed.</summary>
    public bool IsDisposed => _disposed;

    /// <summary>Whether disposal preserves created views (e.g. debug inspection mode) instead of invoking the cleanup callback.</summary>
    public bool KeepViewsOnDispose => _keepViewsOnDispose;

    /// <summary>
    /// Non-materializing lookup: returns the cached view for <paramref name="key"/> if already created,
    /// or <c>null</c> without invoking any factory.
    /// </summary>
    public TView? TryGetCreatedView(TKey key)
    {
        if (_disposed)
        {
            return null;
        }

        return _createdViews.TryGetValue(key, out TView? view) ? view : null;
    }

    /// <summary>
    /// Returns the cached view for <paramref name="key"/>, lazily creating and caching it on first request.
    /// </summary>
    public TView? GetOrCreateView(TKey key)
    {
        ThrowIfDisposed();

        if (_createdViews.TryGetValue(key, out TView? existing))
        {
            return existing;
        }

        TView? created = _createSingleView(key);
        if (created != null)
        {
            _createdViews[key] = created;
        }

        return created;
    }

    /// <summary>
    /// Lazily materializes all registered keys that have not yet been created.
    /// No-op if every registered key is already created or no keys were registered.
    /// </summary>
    public void EnsureCreated()
    {
        ThrowIfDisposed();

        if (_registeredKeys.Count == 0)
        {
            return;
        }

        List<TKey> missing = new List<TKey>();
        for (int i = 0; i < _registeredKeys.Count; i++)
        {
            TKey key = _registeredKeys[i];
            if (!_createdViews.ContainsKey(key))
            {
                missing.Add(key);
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        if (_createBatchViews != null)
        {
            IReadOnlyDictionary<TKey, TView> batchCreated = _createBatchViews(missing);
            if (batchCreated != null)
            {
                foreach (KeyValuePair<TKey, TView> kvp in batchCreated)
                {
                    if (kvp.Value != null)
                    {
                        _createdViews[kvp.Key] = kvp.Value;
                    }
                }
            }

            return;
        }

        for (int i = 0; i < missing.Count; i++)
        {
            TKey key = missing[i];
            TView? created = _createSingleView(key);
            if (created != null)
            {
                _createdViews[key] = created;
            }
        }
    }

    /// <summary>
    /// Idempotently disposes any materialized views. Performs zero cleanup calls when no view was created
    /// or when <see cref="KeepViewsOnDispose"/> is enabled.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_createdViews.Count == 0)
        {
            return;
        }

        List<TView> snapshot = new List<TView>(_createdViews.Values);
        _createdViews.Clear();

        if (_keepViewsOnDispose)
        {
            return;
        }

        _disposeViews(snapshot);
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(LazyViewScope<TKey, TView>));
        }
    }
}
