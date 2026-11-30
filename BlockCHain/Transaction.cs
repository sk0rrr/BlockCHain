using System;
using System.Globalization;
using System.Text;

namespace BlockCHain
{
    public sealed class Transaction
    {
        public string Id { get; set; }
        public string FromAddress { get; set; }
        public string ToAddress { get; set; }
        public decimal Amount { get; set; }
        public DateTime Timestamp { get; set; }
        public string PublicKey { get; set; }
        public string Signature { get; set; }

        public string GetSigningPayload()
        {
            return string.Join("|", FromAddress ?? string.Empty, ToAddress ?? string.Empty,
                Amount.ToString("G29", CultureInfo.InvariantCulture),
                Timestamp.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
        }

        public string GetCommitment()
        {
            return string.Join("|", Id ?? string.Empty, GetSigningPayload(), PublicKey ?? string.Empty, Signature ?? string.Empty);
        }

        internal static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value ?? string.Empty);
    }
}
