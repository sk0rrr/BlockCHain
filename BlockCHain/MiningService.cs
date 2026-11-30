using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BlockCHain
{
    public sealed class MiningResult
    {
        public long Nonce { get; set; }
        public string Hash { get; set; }
        public long Attempts { get; set; }
        public TimeSpan Duration { get; set; }
        public int Workers { get; set; }
    }

    public sealed class MiningService
    {
        public Task<MiningResult> MineAsync(string payload, int difficulty, int workers,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            if (difficulty < 1 || difficulty > 6) throw new ArgumentOutOfRangeException(nameof(difficulty));
            if (workers < 1) throw new ArgumentOutOfRangeException(nameof(workers));

            return Task.Run(() => Mine(payload, difficulty, workers, cancellationToken), cancellationToken);
        }

        private static MiningResult Mine(string payload, int difficulty, int workers, CancellationToken token)
        {
            var stopwatch = Stopwatch.StartNew();
            long attempts = 0;
            long nextNonce = -1;
            long winningNonce = -1;
            string winningHash = null;
            var prefix = new string('0', difficulty);
            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                var tasks = new Task[workers];
                for (var worker = 0; worker < workers; worker++)
                {
                    tasks[worker] = Task.Run(() =>
                    {
                        while (!cancellation.IsCancellationRequested)
                        {
                            var nonce = Interlocked.Increment(ref nextNonce);
                            var hash = Hash(payload + "|" + nonce);
                            Interlocked.Increment(ref attempts);
                            if (hash.StartsWith(prefix, StringComparison.Ordinal))
                            {
                                if (Interlocked.CompareExchange(ref winningNonce, nonce, -1) == -1)
                                {
                                    winningHash = hash;
                                    cancellation.Cancel();
                                }
                                break;
                            }
                        }
                    });
                }
                try { Task.WaitAll(tasks); }
                catch (AggregateException ex)
                {
                    if (!token.IsCancellationRequested) throw ex.Flatten();
                    token.ThrowIfCancellationRequested();
                }
            }
            token.ThrowIfCancellationRequested();
            stopwatch.Stop();
            return new MiningResult { Nonce = winningNonce, Hash = winningHash, Attempts = attempts,
                Duration = stopwatch.Elapsed, Workers = workers };
        }

        private static string Hash(string value)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value)))
                    .Replace("-", "").ToLowerInvariant();
            }
        }
    }
}
