using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace BlockCHain
{
    [DataContract]
    internal sealed class WireTransaction
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public string FromAddress { get; set; }
        [DataMember] public string ToAddress { get; set; }
        [DataMember] public decimal Amount { get; set; }
        [DataMember] public long TimestampBinary { get; set; }
        [DataMember] public string PublicKey { get; set; }
        [DataMember] public string Signature { get; set; }
        public static WireTransaction From(Transaction tx) => new WireTransaction { Id = tx.Id, FromAddress = tx.FromAddress, ToAddress = tx.ToAddress, Amount = tx.Amount, TimestampBinary = tx.Timestamp.ToBinary(), PublicKey = tx.PublicKey, Signature = tx.Signature };
        public Transaction ToTransaction() => new Transaction { Id = Id, FromAddress = FromAddress, ToAddress = ToAddress, Amount = Amount, Timestamp = DateTime.FromBinary(TimestampBinary), PublicKey = PublicKey, Signature = Signature };
    }

    [DataContract]
    internal sealed class WireBlock
    {
        [DataMember] public int Index { get; set; }
        [DataMember] public long TimestampBinary { get; set; }
        [DataMember] public string Data { get; set; }
        [DataMember] public string Author { get; set; }
        [DataMember] public string PreviousHash { get; set; }
        [DataMember] public string Hash { get; set; }
        [DataMember] public int DifficultyAtMining { get; set; }
        [DataMember] public long Nonce { get; set; }
        [DataMember] public long MiningAttempts { get; set; }
        [DataMember] public long MiningDurationTicks { get; set; }
        [DataMember] public decimal MiningReward { get; set; }
        [DataMember] public List<WireTransaction> Transactions { get; set; }
        [DataMember] public List<string> TransactionReferenceHashes { get; set; }
        [DataMember] public List<string> TransactionReferenceIds { get; set; }
        [DataMember] public string MerkleRoot { get; set; }
        public static WireBlock From(Block block) => new WireBlock { Index = block.Index, TimestampBinary = block.Timestamp.ToBinary(), Data = block.Data, Author = block.Author, PreviousHash = block.PreviousHash, Hash = block.Hash, DifficultyAtMining = block.DifficultyAtMining, Nonce = block.Nonce, MiningAttempts = block.MiningAttempts, MiningDurationTicks = block.MiningDuration.Ticks, MiningReward = block.MiningReward, Transactions = (block.Transactions ?? new List<Transaction>()).Select(WireTransaction.From).ToList(), TransactionReferenceHashes = block.TransactionReferenceHashes ?? new List<string>(), TransactionReferenceIds = block.TransactionReferenceIds ?? new List<string>(), MerkleRoot = block.MerkleRoot };
        public Block ToBlock() => new Block { Index = Index, Timestamp = DateTime.FromBinary(TimestampBinary), Data = Data, Author = Author, PreviousHash = PreviousHash, Hash = Hash, DifficultyAtMining = DifficultyAtMining, Nonce = Nonce, MiningAttempts = MiningAttempts, MiningDuration = TimeSpan.FromTicks(MiningDurationTicks), MiningReward = MiningReward, Transactions = (Transactions ?? new List<WireTransaction>()).Select(tx => tx.ToTransaction()).ToList(), TransactionReferenceHashes = TransactionReferenceHashes ?? new List<string>(), TransactionReferenceIds = TransactionReferenceIds ?? new List<string>(), MerkleRoot = MerkleRoot };
    }

    /// <summary>Preserves timestamp ticks exactly; standard JSON date encoding only keeps milliseconds.</summary>
    internal static class ChainWireCodec
    {
        public static string EncodeChain(IEnumerable<Block> blocks) => Encode((blocks ?? Enumerable.Empty<Block>()).Select(WireBlock.From).ToList());
        public static List<Block> DecodeChain(string json) => (Decode<List<WireBlock>>(json) ?? new List<WireBlock>()).Select(block => block.ToBlock()).ToList();
        public static string EncodeTransactions(IEnumerable<Transaction> transactions) => Encode((transactions ?? Enumerable.Empty<Transaction>()).Select(WireTransaction.From).ToList());
        public static List<Transaction> DecodeTransactions(string json) => (Decode<List<WireTransaction>>(json) ?? new List<WireTransaction>()).Select(tx => tx.ToTransaction()).ToList();

        private static string Encode<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream()) { serializer.WriteObject(stream, value); return Encoding.UTF8.GetString(stream.ToArray()); }
        }
        private static T Decode<T>(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return default(T);
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json))) return (T)serializer.ReadObject(stream);
        }
    }
}
