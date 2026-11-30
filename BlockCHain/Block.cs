using System;
using System.Collections.Generic;
using System.Linq;

namespace BlockCHain
{
    public class Block
    {
        public int Index { get; set; }
        public DateTime Timestamp { get; set; }
        public string Data { get; set; }
        public string Author { get; set; }
        public string PreviousHash { get; set; }
        public string Hash { get; set; }
        public int DifficultyAtMining { get; set; }
        public long Nonce { get; set; }
        public long MiningAttempts { get; set; }
        public TimeSpan MiningDuration { get; set; }
        public decimal MiningReward { get; set; }
        public List<Transaction> Transactions { get; set; } = new List<Transaction>();
        public List<string> TransactionReferenceHashes { get; set; } = new List<string>();
        public List<string> TransactionReferenceIds { get; set; } = new List<string>();
        public string MerkleRoot { get; set; }

        public Block Clone()
        {
            return new Block { Index = Index, Timestamp = Timestamp, Data = Data, Author = Author,
                PreviousHash = PreviousHash, Hash = Hash, DifficultyAtMining = DifficultyAtMining,
                Nonce = Nonce, MiningAttempts = MiningAttempts, MiningDuration = MiningDuration,
                MiningReward = MiningReward, MerkleRoot = MerkleRoot,
                Transactions = (Transactions ?? new List<Transaction>()).Select(tx => new Transaction {
                    Id = tx.Id, FromAddress = tx.FromAddress, ToAddress = tx.ToAddress, Amount = tx.Amount,
                    Timestamp = tx.Timestamp, PublicKey = tx.PublicKey, Signature = tx.Signature }).ToList(),
                TransactionReferenceHashes = (TransactionReferenceHashes ?? new List<string>()).ToList(),
                TransactionReferenceIds = (TransactionReferenceIds ?? new List<string>()).ToList() };
        }
    }
}
