using System;
using System.Collections.Generic;
using System.Linq;

namespace BlockCHain
{
    public sealed class MerkleStep
    {
        public string SiblingHash { get; set; }
        public bool SiblingOnLeft { get; set; }
    }

    public sealed class MerkleProof
    {
        public int BlockIndex { get; set; }
        public string TransactionId { get; set; }
        public List<MerkleStep> Steps { get; set; } = new List<MerkleStep>();
    }

    public sealed class CorruptedTransaction
    {
        public string TransactionId { get; set; }
        public int Position { get; set; }
        public string OriginalHash { get; set; }
        public string CurrentHash { get; set; }
    }

    public sealed class MerkleService
    {
        private readonly HashingService _hashing = new HashingService();

        public string ComputeRoot(IEnumerable<Transaction> transactions)
        {
            var level = (transactions ?? Enumerable.Empty<Transaction>()).Select(tx => _hashing.ComputeHash(tx.Id ?? string.Empty)).ToList();
            if (level.Count == 0) return _hashing.ComputeHash(string.Empty);
            while (level.Count > 1) level = NextLevel(level);
            return level[0];
        }

        public MerkleProof GetMerkleProof(Block block, string transactionId)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            var transactions = block.Transactions ?? new List<Transaction>();
            var index = transactions.FindIndex(tx => tx.Id == transactionId);
            if (index < 0) return null;

            var level = transactions.Select(tx => _hashing.ComputeHash(tx.Id ?? string.Empty)).ToList();
            var proof = new MerkleProof { BlockIndex = block.Index, TransactionId = transactionId };
            var position = index;
            while (level.Count > 1)
            {
                var sibling = position % 2 == 0 ? Math.Min(position + 1, level.Count - 1) : position - 1;
                proof.Steps.Add(new MerkleStep { SiblingHash = level[sibling], SiblingOnLeft = sibling < position });
                level = NextLevel(level);
                position /= 2;
            }
            return proof;
        }

        public bool VerifyMerkleProof(Transaction transaction, MerkleProof proof, string expectedRoot)
        {
            if (transaction == null || proof == null || expectedRoot == null) return false;
            if (transaction.Id != proof.TransactionId || TransactionService.ComputeId(transaction) != transaction.Id) return false;
            var current = _hashing.ComputeHash(transaction.Id);
            foreach (var step in proof.Steps)
                current = step.SiblingOnLeft ? _hashing.ComputeHash(step.SiblingHash + current) : _hashing.ComputeHash(current + step.SiblingHash);
            return string.Equals(current, expectedRoot, StringComparison.Ordinal);
        }

        public List<CorruptedTransaction> FindCorruptedTransactions(Block block)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            var current = block.Transactions ?? new List<Transaction>();
            var expectedHashes = block.TransactionReferenceHashes ?? new List<string>();
            var expectedIds = block.TransactionReferenceIds ?? new List<string>();
            var issues = new List<CorruptedTransaction>();
            var count = Math.Max(current.Count, expectedHashes.Count);
            for (var i = 0; i < count; i++)
            {
                var currentHash = i < current.Count ? _hashing.ComputeHash(current[i].GetCommitment()) : "missing";
                var originalHash = i < expectedHashes.Count ? expectedHashes[i] : "unexpected";
                if (currentHash == originalHash) continue;
                var id = i < expectedIds.Count ? expectedIds[i] : i < current.Count ? current[i].Id : "unknown";
                issues.Add(new CorruptedTransaction { TransactionId = id, Position = i,
                    OriginalHash = originalHash, CurrentHash = currentHash });
            }
            return issues;
        }

        private List<string> NextLevel(List<string> hashes)
        {
            var next = new List<string>();
            for (var i = 0; i < hashes.Count; i += 2)
            {
                var right = i + 1 < hashes.Count ? hashes[i + 1] : hashes[i];
                next.Add(_hashing.ComputeHash(hashes[i] + right));
            }
            return next;
        }
    }
}
