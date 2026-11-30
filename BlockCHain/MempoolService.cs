using System;
using System.Collections.Generic;
using System.Linq;

namespace BlockCHain
{
    public sealed class MempoolSubmissionResult
    {
        public bool Accepted { get; set; }
        public string Reason { get; set; }
    }

    public sealed class MempoolRemoval
    {
        public string TransactionId { get; set; }
        public string Reason { get; set; }
    }

    public sealed class MempoolService
    {
        private sealed class Entry
        {
            public Transaction Transaction { get; set; }
            public DateTime EnqueuedAt { get; set; }
        }

        private readonly BlockChain _chain;
        private readonly TransactionService _transactions;
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly object _sync = new object();

        public int MaxUnconfirmedPerWallet { get; set; } = 3;
        public TimeSpan Lifetime { get; set; } = TimeSpan.FromMinutes(2);
        public List<MempoolRemoval> LastRemovals { get; } = new List<MempoolRemoval>();

        public MempoolService(BlockChain chain, TransactionService transactions = null)
        {
            _chain = chain ?? throw new ArgumentNullException(nameof(chain));
            _transactions = transactions ?? new TransactionService();
        }

        public MempoolSubmissionResult Submit(Transaction transaction)
        {
            lock (_sync)
            {
                Prune();
                var verification = _transactions.Verify(transaction);
                if (!verification.IsValid) return Rejected(verification.Reason);
                if (_chain.IsAlreadyInChain(transaction.Id)) return Rejected("Transaction already exists in Blockchain.");
                if (_entries.Any(entry => entry.Transaction.Id == transaction.Id)) return Rejected("Duplicate transaction in Mempool.");
                var available = _chain.GetBalance(transaction.FromAddress) + _entries.Sum(entry =>
                    (entry.Transaction.ToAddress == transaction.FromAddress ? entry.Transaction.Amount : 0m)
                    - (entry.Transaction.FromAddress == transaction.FromAddress ? entry.Transaction.Amount : 0m));
                if (available < transaction.Amount) return Rejected("Insufficient available balance.");
                if (_entries.Count(entry => entry.Transaction.FromAddress == transaction.FromAddress) >= MaxUnconfirmedPerWallet)
                    return Rejected("Wallet already has the maximum of 3 unconfirmed transactions.");
                _entries.Add(new Entry { Transaction = transaction, EnqueuedAt = DateTime.UtcNow });
                return new MempoolSubmissionResult { Accepted = true, Reason = "Queued in Mempool." };
            }
        }

        public IReadOnlyList<Transaction> GetPendingTransactions()
        {
            lock (_sync)
            {
                Prune();
                return _entries.Select(entry => entry.Transaction).ToList().AsReadOnly();
            }
        }

        public decimal GetAvailableBalance(string address)
        {
            lock (_sync)
            {
                Prune();
                return _chain.GetBalance(address) + _entries.Sum(entry =>
                    (entry.Transaction.ToAddress == address ? entry.Transaction.Amount : 0m)
                    - (entry.Transaction.FromAddress == address ? entry.Transaction.Amount : 0m));
            }
        }

        /// <summary>Called after a chain replacement to drop entries now confirmed or invalid.</summary>
        public int Revalidate()
        {
            lock (_sync) return Prune();
        }

        public IReadOnlyList<Transaction> TakeForMining(int maximum)
        {
            if (maximum < 0) throw new ArgumentOutOfRangeException(nameof(maximum));
            lock (_sync)
            {
                Prune();
                return _entries.Take(maximum).Select(entry => entry.Transaction).ToList().AsReadOnly();
            }
        }

        public int RemoveConfirmed(IEnumerable<string> transactionIds)
        {
            var ids = new HashSet<string>(transactionIds ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            lock (_sync)
            {
                var confirmed = _entries.Where(entry => ids.Contains(entry.Transaction.Id)).ToList();
                foreach (var entry in confirmed)
                {
                    _entries.Remove(entry);
                    LastRemovals.Add(new MempoolRemoval { TransactionId = entry.Transaction.Id, Reason = "Confirmed in a mined block." });
                }
                Prune();
                return confirmed.Count;
            }
        }

        public int Sweep() { lock (_sync) return Prune(); }

        private int Prune()
        {
            var removals = new List<MempoolRemoval>();
            var available = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var entry in _entries.ToList())
            {
                string reason = null;
                if (_chain.IsAlreadyInChain(entry.Transaction.Id)) reason = "Already confirmed in Blockchain.";
                else if (DateTime.UtcNow - entry.EnqueuedAt >= Lifetime) reason = $"Expired from Mempool after its {Lifetime.TotalMinutes:G} minute lifetime.";
                else
                {
                    var result = _transactions.Verify(entry.Transaction);
                    if (!result.IsValid) reason = "Removed because transaction became invalid: " + result.Reason;
                    else
                    {
                        var sender = entry.Transaction.FromAddress;
                        var recipient = entry.Transaction.ToAddress;
                        if (!available.ContainsKey(sender)) available[sender] = _chain.GetBalance(sender);
                        if (!available.ContainsKey(recipient)) available[recipient] = _chain.GetBalance(recipient);
                        if (available[sender] < entry.Transaction.Amount) reason = "Removed because chain replacement made the transaction unaffordable or conflicting.";
                        else
                        {
                            available[sender] -= entry.Transaction.Amount;
                            available[recipient] += entry.Transaction.Amount;
                        }
                    }
                }
                if (reason == null) continue;
                _entries.Remove(entry);
                removals.Add(new MempoolRemoval { TransactionId = entry.Transaction.Id, Reason = reason });
            }
            LastRemovals.AddRange(removals);
            return removals.Count;
        }

        private static MempoolSubmissionResult Rejected(string reason) => new MempoolSubmissionResult { Accepted = false, Reason = reason };
    }
}
