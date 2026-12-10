using System;
using System.Threading;
using System.Threading.Tasks;

namespace UnityGitControl.Core
{
    // Tick and Invalidate belong to the consumer thread. Only the reader runs on a worker.
    public sealed class RepositoryCache : IDisposable
    {
        private readonly Func<CancellationToken, RepositoryState> read;
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private Task<RepositoryState> pending;
        private double nextRead;
        private long revision, readingRevision;
        private bool disposed;
        public RepositoryState State { get; private set; }
        public string Error { get; private set; }
        public event Action Changed;

        public RepositoryCache(Func<CancellationToken, RepositoryState> read) => this.read = read;

        public void Invalidate()
        {
            revision++;
            nextRead = 0;
        }

        public void Tick(double now)
        {
            if (disposed) return;
            if (pending != null)
            {
                if (!pending.IsCompleted) return;
                var completed = pending;
                pending = null;
                var failure = completed.Exception?.Flatten().InnerExceptions[0];
                if (readingRevision == revision)
                {
                    var state = completed.Status == TaskStatus.RanToCompletion ? completed.Result : null;
                    string error = failure?.Message;
                    bool changed = state != State || error != Error;
                    State = state;
                    Error = error;
                    nextRead = now + 5;
                    if (changed) Changed?.Invoke();
                }
            }

            if (now < nextRead || disposed) return;
            readingRevision = revision;
            var token = lifetime.Token;
            pending = Task.Run(() => read(token), token);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            lifetime.Cancel();
            lifetime.Dispose();
            Changed = null;
        }
    }
}
