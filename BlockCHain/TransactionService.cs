using System;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace BlockCHain
{
    public sealed class TransactionVerificationResult
    {
        public bool IsValid { get; set; }
        public string Reason { get; set; }
    }

    public sealed class TransactionAuditReport
    {
        public int Checked { get; set; }
        public int Accepted { get; set; }
        public int Rejected { get; set; }
    }

    public sealed class TransactionService
    {
        public int TotalChecked { get; private set; }
        public int TotalAccepted { get; private set; }
        public int TotalRejected { get; private set; }

        public Transaction CreateTransaction(Wallet sender, string recipientAddress, decimal amount)
        {
            if (sender == null) throw new ArgumentNullException(nameof(sender));
            return sender.CreateTransaction(recipientAddress, amount);
        }

        public TransactionVerificationResult Verify(Transaction transaction)
        {
            var result = VerifyCore(transaction);
            TotalChecked++;
            if (result.IsValid) TotalAccepted++; else TotalRejected++;
            return result;
        }

        private TransactionVerificationResult VerifyCore(Transaction transaction)
        {
            if (transaction == null) return Invalid("Transaction is missing.");
            if (transaction.Amount <= 0) return Invalid("Amount must be positive.");
            if (string.IsNullOrWhiteSpace(transaction.FromAddress) || string.IsNullOrWhiteSpace(transaction.ToAddress))
                return Invalid("Sender and recipient addresses are required.");
            if (!IsAddress(transaction.ToAddress)) return Invalid("Recipient address is malformed.");
            if (string.IsNullOrWhiteSpace(transaction.PublicKey) || string.IsNullOrWhiteSpace(transaction.Signature))
                return Invalid("Digital signature or public key is missing.");
            try
            {
                if (AddressFromPublicKey(transaction.PublicKey) != transaction.FromAddress)
                    return Invalid("Sender address does not match the signing public key.");
            }
            catch (FormatException) { return Invalid("Public key is malformed."); }
            if (ComputeId(transaction) != transaction.Id) return Invalid("Transaction ID does not match its data.");
            try
            {
                using (var key = CngKey.Import(Convert.FromBase64String(transaction.PublicKey), CngKeyBlobFormat.EccPublicBlob))
                using (var verifier = new ECDsaCng(key))
                {
                    verifier.HashAlgorithm = CngAlgorithm.Sha256;
                    if (!verifier.VerifyData(Transaction.Utf8(transaction.GetSigningPayload()), Convert.FromBase64String(transaction.Signature)))
                        return Invalid("Digital signature is invalid.");
                }
            }
            catch (CryptographicException) { return Invalid("Public key or signature is malformed."); }
            catch (FormatException) { return Invalid("Public key or signature is malformed."); }
            return new TransactionVerificationResult { IsValid = true, Reason = "Valid" };
        }

        public TransactionAuditReport GetAuditReport() => new TransactionAuditReport {
            Checked = TotalChecked, Accepted = TotalAccepted, Rejected = TotalRejected };

        public TransactionVerificationResult VerifyById(BlockChain chain, string id)
        {
            if (chain == null) throw new ArgumentNullException(nameof(chain));
            var transaction = chain.Chain.SelectMany(block => block.Transactions ?? new System.Collections.Generic.List<Transaction>())
                .FirstOrDefault(item => item.Id == id);
            return transaction == null ? new TransactionVerificationResult { IsValid = false, Reason = "Transaction ID was not found." } : Verify(transaction);
        }

        public TransactionAuditReport AuditChain(BlockChain chain)
        {
            if (chain == null) throw new ArgumentNullException(nameof(chain));
            var report = new TransactionAuditReport();
            var seen = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            foreach (var transaction in chain.Chain.SelectMany(block => block.Transactions ?? new System.Collections.Generic.List<Transaction>()))
            {
                report.Checked++;
                var result = Verify(transaction);
                if (result.IsValid && seen.Add(transaction.Id)) report.Accepted++;
                else report.Rejected++;
            }
            return report;
        }

        public static string ComputeId(Transaction transaction)
        {
            var content = transaction.GetSigningPayload() + "|" + (transaction.PublicKey ?? string.Empty);
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(content))).Replace("-", "").ToLowerInvariant();
        }

        public static string AddressFromPublicKey(string publicKey)
        {
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(Convert.FromBase64String(publicKey ?? string.Empty));
                return BitConverter.ToString(digest).Replace("-", "").ToLowerInvariant().Substring(0, 40);
            }
        }

        private static bool IsAddress(string address) => address != null && address.Length == 40 &&
            address.All(character => (character >= '0' && character <= '9') || (character >= 'a' && character <= 'f'));

        private static TransactionVerificationResult Invalid(string reason) =>
            new TransactionVerificationResult { IsValid = false, Reason = reason };
    }
}
