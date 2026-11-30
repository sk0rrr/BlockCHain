using System;
using System.Security.Cryptography;

namespace BlockCHain
{
    public sealed class Wallet : IDisposable
    {
        private readonly ECDsaCng _key;
        public string Address { get; }
        public string PublicKey { get; }

        public Wallet()
        {
            _key = new ECDsaCng(CngKey.Create(CngAlgorithm.ECDsaP256));
            _key.HashAlgorithm = CngAlgorithm.Sha256;
            PublicKey = Convert.ToBase64String(_key.Key.Export(CngKeyBlobFormat.EccPublicBlob));
            Address = TransactionService.AddressFromPublicKey(PublicKey);
        }

        public Transaction CreateTransaction(string recipientAddress, decimal amount)
        {
            if (amount <= 0) throw new ArgumentOutOfRangeException(nameof(amount), "Amount must be positive.");
            var transaction = new Transaction { FromAddress = Address, ToAddress = recipientAddress,
                Amount = amount, Timestamp = DateTime.UtcNow, PublicKey = PublicKey };
            transaction.Id = TransactionService.ComputeId(transaction);
            transaction.Signature = Convert.ToBase64String(_key.SignData(Transaction.Utf8(transaction.GetSigningPayload())));
            return transaction;
        }

        public void Dispose() => _key.Dispose();
    }
}
