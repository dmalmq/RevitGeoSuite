using System;
using System.Collections.Generic;
using System.Linq;
using RevitGeoSuite.Verticals.Scope;
using Xunit;

namespace RevitGeoSuite.Verticals.Tests;

public sealed class LazyViewScopeTests
{
    private sealed class FakeView
    {
        public FakeView(long id)
        {
            Id = id;
        }

        public long Id { get; }
    }

    [Fact]
    public void UnusedScope_InvokesZeroFactoryCallsAndZeroDisposeCalls()
    {
        int createCalls = 0;
        int batchCalls = 0;
        int disposeCalls = 0;

        using (LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 101, 102, 103 },
            createSingleView: id =>
            {
                createCalls++;
                return new FakeView(id);
            },
            disposeViews: _ => disposeCalls++,
            createBatchViews: ids =>
            {
                batchCalls++;
                return ids.ToDictionary(id => id, id => new FakeView(id));
            }))
        {
            Assert.Equal(3, scope.RegisteredCount);
            Assert.Equal(0, scope.CreatedViewCount);
            Assert.False(scope.HasCreatedViews);
            Assert.Null(scope.TryGetCreatedView(101));
            Assert.Null(scope.TryGetCreatedView(102));
        }

        Assert.Equal(0, createCalls);
        Assert.Equal(0, batchCalls);
        Assert.Equal(0, disposeCalls);
    }

    [Fact]
    public void GetOrCreateView_CreatesOncePerKeyAndDisposesCleanlyAndIdempotently()
    {
        int createCalls = 0;
        int disposeCalls = 0;
        List<long> disposedIds = new List<long>();

        LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 10, 20 },
            createSingleView: id =>
            {
                createCalls++;
                return new FakeView(id);
            },
            disposeViews: views =>
            {
                disposeCalls++;
                disposedIds.AddRange(views.Select(v => v.Id));
            });

        FakeView? first = scope.GetOrCreateView(10);
        FakeView? second = scope.GetOrCreateView(10);

        Assert.NotNull(first);
        Assert.Same(first, second);
        Assert.Same(first, scope.TryGetCreatedView(10));
        Assert.Null(scope.TryGetCreatedView(20));
        Assert.Equal(1, createCalls);
        Assert.Equal(1, scope.CreatedViewCount);
        Assert.True(scope.HasCreatedViews);

        // Dispose once, then call Dispose a second time (must be idempotent).
        scope.Dispose();
        scope.Dispose();

        Assert.True(scope.IsDisposed);
        Assert.Equal(0, scope.CreatedViewCount);
        Assert.Equal(1, disposeCalls);
        Assert.Equal(new long[] { 10 }, disposedIds);

        // Accessing after dispose must fail fast on materializing calls, return null on peek.
        Assert.Null(scope.TryGetCreatedView(10));
        Assert.Throws<ObjectDisposedException>(() => scope.GetOrCreateView(10));
        Assert.Throws<ObjectDisposedException>(() => scope.EnsureCreated());
    }

    [Fact]
    public void EnsureCreated_MaterializesOnlyMissingRegisteredViewsOnce()
    {
        int singleCalls = 0;
        List<long> batchRequested = new List<long>();
        int disposeCalls = 0;
        List<long> disposedIds = new List<long>();

        using (LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 1, 2, 3, 2 },
            createSingleView: id =>
            {
                singleCalls++;
                return new FakeView(id);
            },
            disposeViews: views =>
            {
                disposeCalls++;
                disposedIds.AddRange(views.Select(v => v.Id).OrderBy(id => id));
            },
            createBatchViews: missing =>
            {
                batchRequested.AddRange(missing);
                return missing.ToDictionary(id => id, id => new FakeView(id));
            }))
        {
            Assert.Equal(3, scope.RegisteredCount);

            // Lazily materialize one view first, then EnsureCreated() should only batch-create the remaining 2.
            FakeView? v1 = scope.GetOrCreateView(1);
            Assert.NotNull(v1);
            Assert.Equal(1, singleCalls);

            scope.EnsureCreated();
            scope.EnsureCreated(); // Second call is a no-op.

            Assert.Equal(new long[] { 2, 3 }, batchRequested);
            Assert.Equal(3, scope.CreatedViewCount);
            Assert.Same(v1, scope.GetOrCreateView(1));
            Assert.NotNull(scope.TryGetCreatedView(2));
            Assert.NotNull(scope.TryGetCreatedView(3));
        }

        Assert.Equal(1, disposeCalls);
        Assert.Equal(new long[] { 1, 2, 3 }, disposedIds);
    }

    [Fact]
    public void FactoryException_LeavesNoLeakedStateAndDisposeStillCleansUpEarlierViews()
    {
        List<long> disposedIds = new List<long>();

        using (LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 1, 2 },
            createSingleView: id =>
            {
                if (id == 2)
                {
                    throw new InvalidOperationException("Simulated Revit view creation failure.");
                }

                return new FakeView(id);
            },
            disposeViews: views => disposedIds.AddRange(views.Select(v => v.Id))))
        {
            Assert.NotNull(scope.GetOrCreateView(1));
            Assert.Throws<InvalidOperationException>(() => scope.GetOrCreateView(2));
            Assert.Equal(1, scope.CreatedViewCount);
            Assert.Null(scope.TryGetCreatedView(2));
        }

        Assert.Equal(new long[] { 1 }, disposedIds);
    }

    [Fact]
    public void KeepViewsOnDispose_SkipsCleanupCallbackWhileMarkingDisposed()
    {
        int disposeCalls = 0;
        LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 7 },
            createSingleView: id => new FakeView(id),
            disposeViews: _ => disposeCalls++,
            keepViewsOnDispose: true);

        Assert.NotNull(scope.GetOrCreateView(7));
        scope.Dispose();

        Assert.True(scope.IsDisposed);
        Assert.Equal(0, scope.CreatedViewCount);
        Assert.Equal(0, disposeCalls);
    }

    [Fact]
    public void NullReturningFactory_DegradesGracefullyWithoutCachingOrDisposal()
    {
        int createCalls = 0;
        int batchCalls = 0;
        int disposeCalls = 0;

        using (LazyViewScope<long, FakeView> scope = new LazyViewScope<long, FakeView>(
            registeredKeys: new long[] { 11, 22 },
            createSingleView: _ =>
            {
                createCalls++;
                return null;
            },
            disposeViews: _ => disposeCalls++,
            createBatchViews: _ =>
            {
                batchCalls++;
                return new Dictionary<long, FakeView>();
            }))
        {
            Assert.Null(scope.GetOrCreateView(11));
            Assert.Null(scope.TryGetCreatedView(11));
            Assert.Equal(0, scope.CreatedViewCount);
            Assert.False(scope.HasCreatedViews);

            scope.EnsureCreated();
            Assert.Equal(0, scope.CreatedViewCount);
            Assert.False(scope.HasCreatedViews);
        }

        Assert.Equal(1, createCalls);
        Assert.Equal(1, batchCalls);
        Assert.Equal(0, disposeCalls);
    }
}
