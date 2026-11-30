using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BlockCHain
{
    public class HashingService
    {
        public string ComputeHash(Block block)
        {
            if (block == null) throw new ArgumentNullException(nameof(block));
            var blockData = string.Join("|", block.Index.ToString(CultureInfo.InvariantCulture),
                block.Timestamp.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture),
                Encode(block.Data), Encode(block.Author), Encode(block.PreviousHash),
                block.DifficultyAtMining.ToString(CultureInfo.InvariantCulture),
                block.Nonce.ToString(CultureInfo.InvariantCulture), Encode(block.MerkleRoot),
                block.MiningReward.ToString("G29", CultureInfo.InvariantCulture),
                string.Join(";", (block.Transactions ?? new System.Collections.Generic.List<Transaction>())
                    .Select(transaction => Encode(transaction.GetCommitment()))));
            return ComputeHash(blockData);
        }

        public string ComputeHash(string input)
        {
            using (var sha256 = SHA256.Create())
            {
                var bytes = Encoding.UTF8.GetBytes(input ?? string.Empty);
                return BitConverter.ToString(sha256.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
            }
        }

        private static string Encode(string value)
        {
            value = value ?? string.Empty;
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
        }
    }
}
