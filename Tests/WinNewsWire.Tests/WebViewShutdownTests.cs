using WinNewsWire.AppRuntime;
using Xunit;

namespace WinNewsWire.AppShared.Tests;

public sealed class WebViewShutdownTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ResponseCallbackUnwindsBeforeEitherWebViewCloses(bool responseFails)
    {
        var previous = SynchronizationContext.Current;
        var dispatcher = new QueuedContext();
        SynchronizationContext.SetSynchronizationContext(dispatcher);
        try
        {
            // Model WebView2 completing its managed task inline on the UI thread.
            var response = new TaskCompletionSource();
            var failure = new InvalidOperationException("CDP response failed");
            var closed = new List<string>();
            bool insideResponse = false;
            int uiThread = Environment.CurrentManagedThreadId;
            void Close(string view)
            {
                Assert.False(insideResponse);
                Assert.Equal(uiThread, Environment.CurrentManagedThreadId);
                Assert.Same(dispatcher, SynchronizationContext.Current);
                closed.Add(view);
            }
            async Task Shutdown()
            {
                try { await response.Task; }
                finally { await WebViewShutdown.CloseAsync(() => Close("page"), () => Close("reader")); }
            }

            var shutdown = Shutdown();
            insideResponse = true;
            if (responseFails) response.SetException(failure);
            else response.SetResult();
            insideResponse = false;

            Assert.False(shutdown.IsCompleted);
            Assert.Empty(closed);
            dispatcher.Drain();
            Assert.True(shutdown.IsCompleted);
            if (responseFails)
                Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await shutdown));
            else await shutdown;
            Assert.Equal(new[] { "page", "reader" }, closed);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ClosureIsDeferredEvenWithoutPendingWorkAndPreservesCloseFailures(bool pageFails, bool readerFails)
    {
        var previous = SynchronizationContext.Current;
        var dispatcher = new QueuedContext();
        SynchronizationContext.SetSynchronizationContext(dispatcher);
        try
        {
            var closed = new List<string>();
            var failure = new InvalidOperationException("Close failed");
            void Close(string view, bool fails)
            {
                closed.Add(view);
                if (fails) throw failure;
            }
            var shutdown = WebViewShutdown.CloseAsync(() => Close("page", pageFails), () => Close("reader", readerFails));
            Assert.False(shutdown.IsCompleted);
            Assert.Empty(closed);
            dispatcher.Drain();
            Assert.True(shutdown.IsCompleted);
            if (pageFails || readerFails)
                Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await shutdown));
            else await shutdown;
            Assert.Equal(new[] { "page", "reader" }, closed);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    private sealed class QueuedContext : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Callback, object? State)> _callbacks = new();

        public override void Post(SendOrPostCallback callback, object? state) => _callbacks.Enqueue((callback, state));

        internal void Drain()
        {
            while (_callbacks.TryDequeue(out var work)) work.Callback(work.State);
        }
    }
}
