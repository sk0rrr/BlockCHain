using System;
using System.Diagnostics;
using System.Linq;
using System.Collections.Generic;

namespace BlockCHain
{
    public sealed class InvalidBlockResult
    {
        public int Index { get; set; }
        public string Reason { get; set; }
        public string TransactionId { get; set; }
    }

    public sealed class RepairResult
    {
        public int RepairedBlocks { get; set; }
        public long Attempts { get; set; }
        public TimeSpan Duration { get; set; }
        public bool IsValid { get; set; }
    }

    public class BlockChain
    {
        public List<Block> Chain { get; private set; }
        public int Difficulty { get; private set; } = 1;
        public TimeSpan TargetBlockTime { get; set; } = TimeSpan.FromMilliseconds(250);
        public decimal BaseReward { get; set; } = 50m;

        private readonly HashingService _hashingService;
        private readonly TransactionService _transactionService = new TransactionService();
        private readonly MerkleService _merkleService = new MerkleService();
        private readonly HashingService _commitmentHashing = new HashingService();

        public BlockChain()
        {
            Chain = new List<Block>();
            _hashingService = new HashingService();
            AddGenesisBlock();
        }

        private void AddGenesisBlock()
        {
            // A shared genesis is required so independently started nodes can verify one chain.
            var genesis = new Block { Index = 0, Timestamp = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), Data = "",
                Author = "system", PreviousHash = "0", DifficultyAtMining = 0, Nonce = 0 };
            genesis.MerkleRoot = _merkleService.ComputeRoot(genesis.Transactions);
            genesis.Hash = _hashingService.ComputeHash(genesis);
            Chain.Add(genesis);
        }

        public Block AddBlock(string data, string author = "unknown")
        {
            var previous = Chain[Chain.Count - 1];
            var block = new Block { Index = previous.Index + 1, Timestamp = DateTime.UtcNow,
                Data = data ?? string.Empty, Author = author ?? string.Empty,
                PreviousHash = previous.Hash, DifficultyAtMining = Difficulty, MiningReward = GetCurrentReward() };
            Mine(block, block.DifficultyAtMining);
            Chain.Add(block);
            AdjustDifficultyIfNeeded();
            return block;
        }

        public Block FindByData(string data)
        {
            if (data == null) return null;
            return Chain.FirstOrDefault(block => (block.Data ?? string.Empty).IndexOf(data, StringComparison.Ordinal) >= 0);
        }

        public Block FindByIndex(int index) => Chain.FirstOrDefault(block => block.Index == index);

        public bool TryAddTransactions(IEnumerable<Transaction> transactions, string author, out string reason)
        {
            var pending = transactions == null ? new List<Transaction>() : transactions.ToList();
            if (pending.Count == 0) { reason = "Block must contain at least one transaction."; return false; }
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var transaction in pending)
            {
                var result = _transactionService.Verify(transaction);
                if (!result.IsValid) { reason = result.Reason; return false; }
                if (!ids.Add(transaction.Id)) { reason = "Duplicate transaction ID in submitted block."; return false; }
                if (Chain.SelectMany(block => block.Transactions).Any(existing => existing.Id == transaction.Id))
                { reason = "Transaction already exists in Blockchain."; return false; }
            }

            var previous = Chain[Chain.Count - 1];
            var block = new Block { Index = previous.Index + 1, Timestamp = DateTime.UtcNow,
                Data = "", Author = author ?? "miner", PreviousHash = previous.Hash,
                DifficultyAtMining = Difficulty, Transactions = pending, MiningReward = GetCurrentReward() };
            block.MerkleRoot = _merkleService.ComputeRoot(pending);
            block.TransactionReferenceIds = pending.Select(transaction => transaction.Id).ToList();
            block.TransactionReferenceHashes = pending.Select(transaction => _commitmentHashing.ComputeHash(transaction.GetCommitment())).ToList();
            Mine(block, block.DifficultyAtMining);
            Chain.Add(block);
            AdjustDifficultyIfNeeded();
            reason = "Accepted";
            return true;
        }

        public bool IsAlreadyInChain(string transactionId) =>
            Chain.SelectMany(block => block.Transactions).Any(transaction => transaction.Id == transactionId);

        public decimal GetCurrentReward()
        {
            var completedBlocks = Chain.Count - 1;
            var halvings = completedBlocks / 5;
            var reward = BaseReward;
            for (var i = 0; i < halvings; i++) reward /= 2m;
            return reward;
        }

        public MerkleProof GetMerkleProof(string transactionId)
        {
            foreach (var block in Chain)
            {
                var proof = _merkleService.GetMerkleProof(block, transactionId);
                if (proof != null) return proof;
            }
            return null;
        }

        public bool VerifyMerkleProof(Transaction transaction, MerkleProof proof)
        {
            var block = proof == null ? null : FindByIndex(proof.BlockIndex);
            return block != null && _merkleService.VerifyMerkleProof(transaction, proof, block.MerkleRoot);
        }

        public List<CorruptedTransaction> FindCorruptedTransactions()
        {
            return Chain.SelectMany(block => _merkleService.FindCorruptedTransactions(block)).ToList();
        }

        public decimal GetBalance(string address)
        {
            var transfers = Chain.SelectMany(block => block.Transactions ?? new List<Transaction>())
                .Sum(transaction => (transaction.ToAddress == address ? transaction.Amount : 0m)
                    - (transaction.FromAddress == address ? transaction.Amount : 0m));
            return transfers + Chain.Where(block => block.Author == address).Sum(block => block.MiningReward);
        }

        public bool TryReplaceChain(IEnumerable<Block> replacement, out string reason)
        {
            if (replacement == null) { reason = "Replacement chain is missing."; return false; }
            var candidate = replacement.Select(block => block?.Clone()).ToList();
            if (candidate.Count <= Chain.Count) { reason = "Peer chain is not longer than the local chain."; return false; }
            if (candidate[0] == null || Chain[0] == null || candidate[0].Hash != Chain[0].Hash)
            { reason = "Peer chain does not share the network genesis block."; return false; }

            var previous = Chain;
            Chain = candidate;
            var issue = FindFirstInvalidBlock();
            if (issue != null)
            {
                Chain = previous;
                reason = $"Peer chain rejected at block {issue.Index}: {issue.Reason}";
                return false;
            }
            reason = $"Accepted {candidate.Count - previous.Count} new blocks.";
            return true;
        }

        public BlockChain Fork()
        {
            var fork = new BlockChain();
            fork.Chain = Chain.Select(block => block.Clone()).ToList();
            fork.Difficulty = Difficulty;
            fork.BaseReward = BaseReward;
            fork.TargetBlockTime = TargetBlockTime;
            return fork;
        }

        public bool SynchronizeFrom(BlockChain peer, out string reason)
        {
            if (peer == null) throw new ArgumentNullException(nameof(peer));
            if (FindFirstInvalidBlock() != null) { reason = "Local chain is invalid; repair it before synchronization."; return false; }
            var peerIssue = peer.FindFirstInvalidBlock();
            if (peerIssue != null) { reason = $"Peer chain is invalid at block {peerIssue.Index}: {peerIssue.Reason}"; return false; }
            if (peer.Chain.Count <= Chain.Count) { reason = "Peer has no longer chain to synchronize."; return false; }

            var commonCount = 0;
            while (commonCount < Chain.Count && commonCount < peer.Chain.Count &&
                Chain[commonCount].Hash == peer.Chain[commonCount].Hash) commonCount++;
            if (commonCount == 0) { reason = "Chains have no common genesis block."; return false; }
            var suffix = peer.Chain.Skip(commonCount).Select(block => block.Clone()).ToList();
            var synchronized = ReorganizeFrom(commonCount, suffix, out reason);
            if (synchronized) Difficulty = peer.Difficulty;
            return synchronized;
        }

        public bool ReorganizeFrom(int startIndex, IEnumerable<Block> replacementSuffix, out string reason)
        {
            if (startIndex < 1 || startIndex > Chain.Count) { reason = "Reorganization index is outside the chain."; return false; }
            var suffix = replacementSuffix == null ? new List<Block>() : replacementSuffix.Select(block => block?.Clone()).ToList();
            var candidate = Chain.Take(startIndex).Select(block => block.Clone()).Concat(suffix).ToList();
            if (candidate.Count <= Chain.Count) { reason = "Replacement chain does not contain more blocks."; return false; }
            var previous = Chain;
            Chain = candidate;
            var issue = FindFirstInvalidBlock();
            if (issue != null)
            {
                Chain = previous;
                reason = $"Replacement chain rejected at block {issue.Index}: {issue.Reason}";
                return false;
            }
            reason = $"Reorganized from block {startIndex}; restored {suffix.Count} blocks.";
            return true;
        }

        public bool IsChainValid() => FindFirstInvalidBlock() == null;
        public bool IsValid() => IsChainValid();

        public InvalidBlockResult FindFirstInvalidBlock()
        {
            if (Chain.Count == 0) return new InvalidBlockResult { Index = 0, Reason = "Blockchain is empty." };
            for (var i = 0; i < Chain.Count; i++)
            {
                var current = Chain[i];
                if (current == null) return new InvalidBlockResult { Index = i, Reason = "Block is missing." };
                if (current.Index != i) return new InvalidBlockResult { Index = i, Reason = "Block index does not match its chain position." };
                var corrupted = _merkleService.FindCorruptedTransactions(current).FirstOrDefault();
                if (corrupted != null) return new InvalidBlockResult { Index = i, Reason = "Transaction data differs from its reference hash.", TransactionId = corrupted.TransactionId };
                if (current.Transactions.Count > 0 && current.MerkleRoot != _merkleService.ComputeRoot(current.Transactions))
                    return new InvalidBlockResult { Index = i, Reason = "MerkleRoot does not match block transactions.", TransactionId = current.Transactions[0].Id };
                if (i == 0)
                {
                    if (current.PreviousHash != "0") return new InvalidBlockResult { Index = i, Reason = "Invalid genesis PreviousHash." };
                    if (current.Hash != _hashingService.ComputeHash(current)) return new InvalidBlockResult { Index = i, Reason = "Invalid Hash." };
                    continue;
                }
                var previous = Chain[i - 1];
                if (current.PreviousHash != previous.Hash)
                    return new InvalidBlockResult { Index = i, Reason = "PreviousHash does not match the preceding block." };
                if (current.Hash != _hashingService.ComputeHash(current))
                    return new InvalidBlockResult { Index = i, Reason = "Invalid Hash." };
                if (!HasProofOfWork(current.Hash, current.DifficultyAtMining))
                    return new InvalidBlockResult { Index = i, Reason = "Proof of Work does not meet DifficultyAtMining." };
            }
            return null;
        }

        public RepairResult RepairChain(int startIndex)
        {
            if (startIndex < 1 || startIndex >= Chain.Count)
                throw new ArgumentOutOfRangeException(nameof(startIndex), "Repair must start at a non-genesis block in the chain.");
            var invalid = FindFirstInvalidBlock();
            if (invalid == null || invalid.Index > startIndex)
                return new RepairResult { IsValid = IsChainValid() };

            var stopwatch = Stopwatch.StartNew();
            long totalAttempts = 0;
            var repaired = 0;
            for (var i = Math.Max(startIndex, invalid.Index); i < Chain.Count; i++)
            {
                var block = Chain[i];
                block.PreviousHash = Chain[i - 1].Hash;
                var difficulty = Math.Max(1, block.DifficultyAtMining);
                Mine(block, difficulty);
                totalAttempts += block.MiningAttempts;
                repaired++;
            }
            stopwatch.Stop();
            return new RepairResult { RepairedBlocks = repaired, Attempts = totalAttempts,
                Duration = stopwatch.Elapsed, IsValid = IsChainValid() };
        }

        public void PrintDifficultyHistory()
        {
            Console.WriteLine("Difficulty history:");
            foreach (var block in Chain)
                Console.WriteLine($"Block {block.Index}: Difficulty={block.DifficultyAtMining}, Attempts={block.MiningAttempts}, MiningDuration={block.MiningDuration.TotalMilliseconds:F2} ms");
        }

        public static bool HasProofOfWork(string hash, int difficulty) =>
            difficulty >= 0 && hash != null && hash.StartsWith(new string('0', difficulty), StringComparison.Ordinal);

        private void Mine(Block block, int difficulty)
        {
            block.DifficultyAtMining = difficulty;
            var stopwatch = Stopwatch.StartNew();
            block.Nonce = 0;
            block.MiningAttempts = 0;
            do
            {
                block.Hash = _hashingService.ComputeHash(block);
                block.MiningAttempts++;
                if (HasProofOfWork(block.Hash, difficulty)) break;
                block.Nonce++;
            } while (true);
            stopwatch.Stop();
            block.MiningDuration = stopwatch.Elapsed;
        }

        private void AdjustDifficultyIfNeeded()
        {
            if (Chain.Count < 4 || (Chain.Count - 1) % 3 != 0) return;
            var recent = Chain.Skip(Chain.Count - 3).Select(block => block.MiningDuration.TotalMilliseconds).ToArray();
            var average = recent.Average();
            var target = TargetBlockTime.TotalMilliseconds;
            if (average < target / 2 && Difficulty < 4) Difficulty++;
            else if (average > target * 2 && Difficulty > 1) Difficulty--;
        }
    }
}
