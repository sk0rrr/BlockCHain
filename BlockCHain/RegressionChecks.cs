using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace BlockCHain
{
    public static class RegressionChecks
    {
        private static int _checks;
        private static int _skipped;

        public static void RunAll()
        {
            _checks = 0;
            _skipped = 0;
            Check("1. Author is shown and hashed", CheckAuthor);
            Check("2. Async parallel miner finds proof", CheckAsyncMining);
            Check("3. Difficulty history, detection, and repair", CheckDifficultyAndRepair);
            Check("4. Whole transaction batch validation", CheckSafeBlockCreation);
            Check("5. Reading response exists", CheckReadingResponse);
            Check("6. Wallet signatures and transaction audit", CheckWalletSecurity);
            Check("7. Reward halves every five blocks", CheckHalving);
            Check("8. Mempool limits, duplicate rejection, and expiry", CheckMempool);
            Check("9. Merkle proofs and corruption detection", CheckMerkle);
            Check("10. First-invalid-block diagnostics", CheckDetective);
            Check("11. Wallet transfer and offline chain recovery", CheckSynchronization);
            Check("12. Chain persistence and validation", CheckPersistence);
            Check("13. P2P sync, peer discovery, and transaction relay", CheckP2P);
            Console.WriteLine($"{_checks} regression checks passed; {_skipped} skipped.");
        }

        private static void Check(string label, Action action)
        {
            try
            {
                action();
                _checks++;
                Console.WriteLine("PASS " + label);
            }
            catch (SkipRegressionCheckException ex)
            {
                _skipped++;
                Console.WriteLine("SKIP " + label + ": " + ex.Message);
            }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Regression check failed: " + message);
        }

        private static void CheckAuthor()
        {
            var chain = new BlockChain();
            var block = chain.AddBlock("author check", "Ada");
            Require(block.Author == "Ada" && chain.IsValid(), "author/hash round trip");
            block.Author = "Mallory";
            Require(!chain.IsValid(), "author is covered by block hash");
        }

        private static void CheckAsyncMining()
        {
            var workers = Math.Max(2, Math.Min(Environment.ProcessorCount, 4));
            var result = new MiningService().MineAsync("regression", 2, workers).GetAwaiter().GetResult();
            Require(result.Workers == workers && result.Attempts > 0 && BlockChain.HasProofOfWork(result.Hash, 2), "parallel result has valid PoW");
        }

        private static void CheckDifficultyAndRepair()
        {
            var chain = new BlockChain { TargetBlockTime = TimeSpan.FromSeconds(10) };
            for (var i = 1; i <= 3; i++) chain.AddBlock("history " + i);
            Require(chain.Difficulty >= 2 && chain.Chain.Skip(1).All(block => block.MiningAttempts > 0), "difficulty retarget and history");
            chain.Chain[1].Data = "tampered";
            var invalid = chain.FindFirstInvalidBlock();
            Require(invalid != null && invalid.Index == 1, "first damage located");
            var repaired = chain.RepairChain(invalid.Index);
            Require(repaired.RepairedBlocks == 3 && repaired.Attempts > 0 && repaired.IsValid, "block and successors repaired");
        }

        private static void CheckSafeBlockCreation()
        {
            using (var a = new Wallet()) using (var b = new Wallet()) using (var c = new Wallet())
            using (var d = new Wallet()) using (var e = new Wallet())
            {
                var wallets = new[] { a, b, c, d, e };
                var batch = Enumerable.Range(0, 5).Select(i => wallets[i].CreateTransaction(wallets[(i + 1) % 5].Address, i + 1)).ToList();
                var chain = new BlockChain();
                Require(chain.TryAddTransactions(batch, "miner", out _), "valid batch accepted");
                var count = chain.Chain.Count;
                batch[0].Amount += 1;
                Require(!chain.TryAddTransactions(batch, "miner", out _) && chain.Chain.Count == count, "invalid batch rejected atomically");
            }
        }

        private static void CheckReadingResponse()
        {
            var baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            var file = Path.GetFullPath(Path.Combine(baseDirectory, "..", "..", "..", "..", "Task5-Response.md"));
            Require(File.Exists(file) && File.ReadAllText(file).Length > 100, "three-sentence response is present");
        }

        private static void CheckWalletSecurity()
        {
            using (var alice = new Wallet()) using (var bob = new Wallet()) using (var mallory = new Wallet())
            {
                var chain = new BlockChain();
                var valid = Enumerable.Range(1, 5).Select(i => alice.CreateTransaction(bob.Address, i)).ToList();
                Require(chain.TryAddTransactions(valid, "miner", out _), "five transactions accepted");
                var service = new TransactionService();
                var report = service.AuditChain(chain);
                Require(report.Checked == 5 && report.Accepted == 5 && report.Rejected == 0, "audit counts");
                Require(service.VerifyById(chain, valid[0].Id).IsValid, "lookup by ID");
                var tampered = alice.CreateTransaction(bob.Address, 4); tampered.ToAddress = mallory.Address;
                var missingSignature = alice.CreateTransaction(bob.Address, 2); missingSignature.Signature = null;
                var forged = mallory.CreateTransaction(bob.Address, 1); forged.FromAddress = alice.Address; forged.Id = TransactionService.ComputeId(forged);
                Require(!service.Verify(tampered).IsValid && !service.Verify(missingSignature).IsValid && !service.Verify(forged).IsValid, "tampering, absent signature, and impersonation rejected");
                var totals = service.GetAuditReport();
                Require(totals.Checked == 9 && totals.Accepted == 6 && totals.Rejected == 3, "all verification attempts reported");
            }
        }

        private static void CheckHalving()
        {
            var chain = new BlockChain();
            Block fifth = null, sixth = null, tenth = null, eleventh = null;
            for (var i = 1; i <= 11; i++)
            {
                var block = chain.AddBlock("reward " + i);
                if (i == 5) fifth = block; if (i == 6) sixth = block;
                if (i == 10) tenth = block; if (i == 11) eleventh = block;
            }
            Require(fifth.MiningReward == 50m && sixth.MiningReward == 25m && tenth.MiningReward == 25m && eleventh.MiningReward == 12.5m, "reward boundaries");
        }

        private static void CheckMempool()
        {
            using (var alice = new Wallet()) using (var bob = new Wallet())
            {
                var chain = new BlockChain();
                chain.AddBlock("Alice funding", alice.Address);
                var pool = new MempoolService(chain);
                var firstThree = Enumerable.Range(1, 3).Select(i => alice.CreateTransaction(bob.Address, i)).ToList();
                Require(firstThree.All(tx => pool.Submit(tx).Accepted), "three queue entries accepted");
                Require(!pool.Submit(alice.CreateTransaction(bob.Address, 4)).Accepted, "fourth queue entry rejected");
                Require(chain.TryAddTransactions(firstThree, "miner", out _), "pending entries mined");
                Require(pool.RemoveConfirmed(firstThree.Select(tx => tx.Id)) == 3 && !pool.Submit(firstThree[0]).Accepted, "confirmed entries removed and deduplicated");
                pool.Lifetime = TimeSpan.FromMilliseconds(40);
                pool.Submit(bob.CreateTransaction(alice.Address, 1));
                Thread.Sleep(70);
                Require(pool.Sweep() == 1 && pool.LastRemovals.Last().Reason.Contains("Expired"), "expired entry removed with reason");
            }
        }

        private static void CheckMerkle()
        {
            using (var alice = new Wallet()) using (var bob = new Wallet())
            {
                var transactions = Enumerable.Range(1, 8).Select(i => alice.CreateTransaction(bob.Address, i)).ToList();
                var chain = new BlockChain();
                Require(chain.TryAddTransactions(transactions, "miner", out _), "eight transactions accepted");
                var proof = chain.GetMerkleProof(transactions[5].Id);
                Require(chain.VerifyMerkleProof(transactions[5], proof), "valid proof accepted");
                var edited = transactions[5].CloneForCheck();
                edited.Amount++;
                Require(!chain.VerifyMerkleProof(edited, proof), "edited transaction proof rejected");
                transactions[1].Amount++;
                transactions[6].ToAddress = alice.Address;
                Require(chain.FindCorruptedTransactions().Count == 2, "both corruptions found");
            }
        }

        private static void CheckDetective()
        {
            var chain = new BlockChain();
            for (var i = 1; i <= 3; i++) chain.AddBlock("detective " + i);
            Require(chain.FindFirstInvalidBlock() == null, "clean chain accepted");
            var oldPrevious = chain.Chain[2].PreviousHash;
            chain.Chain[2].PreviousHash = "broken-link";
            Require(chain.FindFirstInvalidBlock().Reason.Contains("PreviousHash"), "broken link diagnosed");
            chain.Chain[2].PreviousHash = oldPrevious;
            chain.Chain[1].Data = "changed";
            var hashing = new HashingService();
            do { chain.Chain[1].Data += "x"; chain.Chain[1].Hash = hashing.ComputeHash(chain.Chain[1]); }
            while (BlockChain.HasProofOfWork(chain.Chain[1].Hash, chain.Chain[1].DifficultyAtMining));
            var invalid = chain.FindFirstInvalidBlock();
            Require(invalid.Index == 1 && invalid.Reason.Contains("Proof of Work"), "manual rehash still diagnosed");
        }

        private static void CheckSynchronization()
        {
            using (var alice = new Wallet()) using (var bob = new Wallet())
            {
                var online = new BlockChain();
                var offline = online.Fork();
                var transaction = alice.CreateTransaction(bob.Address, 8.5m);
                Require(online.TryAddTransactions(new[] { transaction }, "miner", out _), "wallet transfer mined");
                online.AddBlock("confirmation 1"); online.AddBlock("confirmation 2");
                Require(offline.SynchronizeFrom(online, out _) && offline.IsValid() && offline.GetBalance(bob.Address) == 8.5m, "offline node restored full chain and funds");
            }
        }

        private static void CheckP2P()
        {
            var firstPort = GetFreePort();
            var secondPort = GetFreePort();
            using (var alice = new Wallet()) using (var bob = new Wallet())
            {
            var firstChain = new BlockChain();
            firstChain.AddBlock("seed block", alice.Address);
            var secondChain = new BlockChain();
            var firstPool = new MempoolService(firstChain);
            var secondPool = new MempoolService(secondChain);
            using (var firstNode = new NetworkNode(firstChain, firstPool, firstPort))
            using (var secondNode = new NetworkNode(secondChain, secondPool, secondPort))
            {
                firstNode.Status += message => Console.WriteLine("P2P first: " + message);
                secondNode.Status += message => Console.WriteLine("P2P second: " + message);
                var networkRestricted = false;
                secondNode.Status += message => { if (message.IndexOf("forbidden by its access permissions", StringComparison.OrdinalIgnoreCase) >= 0) networkRestricted = true; };
                firstNode.Start(); secondNode.Start();
                var completed = System.Threading.Tasks.Task.Run(async () =>
                {
                    var connected = await secondNode.AddPeerAsync("127.0.0.1", firstPort);
                    if (!connected && networkRestricted) throw new SkipRegressionCheckException("The environment blocks local TCP connections.");
                    Require(connected, "bootstrap connection succeeds");
                    Require(secondChain.Chain.Count == firstChain.Chain.Count && secondChain.IsChainValid(), "chain sync occurs at connection");
                    Require(firstNode.Peers.Any(peer => peer.Port == secondPort) && secondNode.Peers.Any(peer => peer.Port == firstPort), "peers exchange and register addresses");
                    var transaction = alice.CreateTransaction(bob.Address, 1m);
                    Require(firstPool.Submit(transaction).Accepted, "local transaction accepted");
                    await firstNode.BroadcastTransactionAsync(transaction);
                    for (var i = 0; i < 100 && !secondPool.GetPendingTransactions().Any(tx => tx.Id == transaction.Id); i++) Thread.Sleep(20);
                    Require(secondPool.GetPendingTransactions().Count(tx => tx.Id == transaction.Id) == 1, "remote transaction propagated exactly once");
                    Require(secondNode.Peers.Count == 1, "peer list excludes self and duplicates");
                });
                var finished = System.Threading.Tasks.Task.WhenAny(completed, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(15))).GetAwaiter().GetResult();
                Require(finished == completed, "network scenario completes without hanging");
                completed.GetAwaiter().GetResult();
            }
            }
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static void CheckPersistence()
        {
            var chain = new BlockChain();
            chain.AddBlock("saved block", "miner");
            var path = Path.Combine(Path.GetTempPath(), "blockchain-regression-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                ChainStore.Save(chain, path);
                Require(ChainStore.TryLoad(path, out var blocks, out var reason), "saved chain loads: " + reason);
                var restored = new BlockChain();
                Require(restored.TryReplaceChain(blocks, out reason) && restored.IsChainValid(), "saved chain validates: " + reason);
                Require(restored.Chain.Last().Hash == chain.Chain.Last().Hash, "saved block data round trips");
            }
            finally { if (File.Exists(path)) File.Delete(path); }
        }
    }

    internal sealed class SkipRegressionCheckException : Exception
    {
        public SkipRegressionCheckException(string message) : base(message) { }
    }

    internal static class TransactionCheckCopy
    {
        public static Transaction CloneForCheck(this Transaction transaction) => new Transaction {
            Id = transaction.Id, FromAddress = transaction.FromAddress, ToAddress = transaction.ToAddress,
            Amount = transaction.Amount, Timestamp = transaction.Timestamp, PublicKey = transaction.PublicKey,
            Signature = transaction.Signature };
    }
}
