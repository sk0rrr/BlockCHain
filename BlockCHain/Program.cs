using BlockCHain;
using System;
using System.Linq;

if (args.Length > 0 && args[0] == "--self-test")
{
    RegressionChecks.RunAll();
    Environment.Exit(0);
}

if (args.Length > 0 && args[0] == "--sync-demo")
{
    using var alice = new Wallet();
    using var bob = new Wallet();
    var online = new BlockChain();
    var offline = online.Fork();
    var payment = alice.CreateTransaction(bob.Address, 8.5m);
    var paymentId = payment.Id;
    var accepted = online.TryAddTransactions(new[] { payment }, "miner", out var result);
    Console.WriteLine($"Payment mined: {accepted}; {result}; recipient balance={online.GetBalance(bob.Address)} BTC; tx={new TransactionService().VerifyById(online, paymentId).Reason}");
    online.AddBlock("confirmation one", "miner");
    online.AddBlock("confirmation two", "miner");
    var synced = offline.SynchronizeFrom(online, out result);
    Console.WriteLine($"Offline node sync: {synced}; {result}; blocks={offline.Chain.Count}; valid={offline.IsChainValid()}; recipient balance={offline.GetBalance(bob.Address)} BTC");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--detective-demo")
{
    var chain = new BlockChain();
    for (var i = 1; i <= 5; i++) chain.AddBlock("record " + i, "miner");
    Console.WriteLine($"Untouched chain: {(chain.FindFirstInvalidBlock() == null ? "valid" : "invalid")}");
    chain.Chain[2].Data = "altered record";
    var first = chain.FindFirstInvalidBlock();
    Console.WriteLine($"Tamper: block={first.Index}, reason={first.Reason}, txId={first.TransactionId ?? "n/a"}");
    var rehash = new HashingService();
    do { chain.Chain[2].Data += "x"; chain.Chain[2].Hash = rehash.ComputeHash(chain.Chain[2]); }
    while (BlockChain.HasProofOfWork(chain.Chain[2].Hash, chain.Chain[2].DifficultyAtMining));
    first = chain.FindFirstInvalidBlock();
    Console.WriteLine($"Manual rehash: block={first.Index}, reason={first.Reason}");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--merkle-demo")
{
    using var alice = new Wallet();
    using var bob = new Wallet();
    var transactions = Enumerable.Range(1, 8).Select(i => alice.CreateTransaction(bob.Address, i)).ToList();
    var chain = new BlockChain();
    chain.TryAddTransactions(transactions, "miner", out var result);
    var proof = chain.GetMerkleProof(transactions[5].Id);
    Console.WriteLine($"Block: {result}; transactions=8; MerkleRoot={chain.FindByIndex(proof.BlockIndex).MerkleRoot}");
    Console.WriteLine($"Valid inclusion proof: {chain.VerifyMerkleProof(transactions[5], proof)}");
    var edited = new Transaction { Id=transactions[5].Id, FromAddress=transactions[5].FromAddress, ToAddress=transactions[5].ToAddress, Amount=transactions[5].Amount+10, Timestamp=transactions[5].Timestamp, PublicKey=transactions[5].PublicKey, Signature=transactions[5].Signature };
    Console.WriteLine($"Edited transaction proof: {chain.VerifyMerkleProof(edited, proof)}");
    transactions[1].Amount += 100;
    transactions[6].ToAddress = alice.Address;
    var issues = chain.FindCorruptedTransactions();
    Console.WriteLine($"Corrupted transactions found: {issues.Count}; positions={string.Join(",", issues.Select(issue => issue.Position))}; chain valid={chain.IsChainValid()}");
    foreach (var issue in issues)
        Console.WriteLine($"Tx {issue.TransactionId} at {issue.Position}: original={issue.OriginalHash}; current={issue.CurrentHash}");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--mempool-demo")
{
    using var alice = new Wallet();
    using var bob = new Wallet();
    using var carol = new Wallet();
    var chain = new BlockChain();
    chain.AddBlock("Alice funding", alice.Address);
    chain.AddBlock("Carol funding", carol.Address);
    var mempool = new MempoolService(chain);
    for (var i = 1; i <= 4; i++)
    {
        var result = mempool.Submit(alice.CreateTransaction(bob.Address, i));
        Console.WriteLine($"Alice tx {i}: accepted={result.Accepted}; {result.Reason}");
    }
    var other = mempool.Submit(carol.CreateTransaction(bob.Address, 2));
    var minedTransactions = mempool.TakeForMining(3);
    chain.TryAddTransactions(minedTransactions, "miner", out var blockReason);
    var removed = mempool.RemoveConfirmed(minedTransactions.Select(tx => tx.Id));
    Console.WriteLine($"Mined block: {blockReason}; cleared={removed}; pending={mempool.GetPendingTransactions().Count}");
    var duplicate = mempool.Submit(minedTransactions[0]);
    Console.WriteLine($"Confirmed transaction resubmission: accepted={duplicate.Accepted}; {duplicate.Reason}");
    mempool.Lifetime = TimeSpan.FromMilliseconds(100);
    mempool.Submit(carol.CreateTransaction(alice.Address, 3));
    System.Threading.Thread.Sleep(150);
    mempool.Sweep();
    Console.WriteLine("Expired entry: " + mempool.LastRemovals.Last().Reason);
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--reward-demo")
{
    var chain = new BlockChain();
    for (var i = 1; i <= 12; i++)
    {
        var block = chain.AddBlock("block " + i, "miner");
        Console.WriteLine($"Block {block.Index}: reward={block.MiningReward} BTC");
    }
    Console.WriteLine($"Next reward: {chain.GetCurrentReward()} BTC");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--audit-demo")
{
    using var alice = new Wallet();
    using var bob = new Wallet();
    using var carol = new Wallet();
    using var dave = new Wallet();
    using var erin = new Wallet();
    var wallets = new[] { alice, bob, carol, dave, erin };
    var transactions = new System.Collections.Generic.List<Transaction>();
    for (var i = 0; i < wallets.Length; i++) transactions.Add(wallets[i].CreateTransaction(wallets[(i + 1) % wallets.Length].Address, i + 1));
    var chain = new BlockChain();
    chain.TryAddTransactions(transactions, "miner", out var blockResult);
    var service = new TransactionService();
    var audit = service.AuditChain(chain);
    Console.WriteLine($"Checked={audit.Checked}, valid={audit.Accepted}, rejected={audit.Rejected}; block={blockResult}");
    Console.WriteLine($"Lookup by ID: {service.VerifyById(chain, transactions[0].Id).Reason}");
    var amount = wallets[0].CreateTransaction(wallets[1].Address, 3); amount.Amount = 300;
    var address = wallets[1].CreateTransaction(wallets[2].Address, 2); address.ToAddress = wallets[3].Address;
    var missingSignature = wallets[2].CreateTransaction(wallets[3].Address, 4); missingSignature.Signature = null;
    var forgedOwner = wallets[3].CreateTransaction(wallets[4].Address, 5); forgedOwner.FromAddress = wallets[0].Address; forgedOwner.Id = TransactionService.ComputeId(forgedOwner);
    foreach (var attempt in new[] { amount, address, missingSignature, forgedOwner })
    {
        var verification = service.Verify(attempt);
        var submitted = chain.TryAddTransactions(new[] { attempt }, "miner", out var rejection);
        Console.WriteLine($"tamper: accepted={submitted && verification.IsValid}; {verification.Reason}; chain={rejection}");
    }
    var totals = service.GetAuditReport();
    Console.WriteLine($"Verification report: total={totals.Checked}, accepted={totals.Accepted}, rejected={totals.Rejected}");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--wallet-demo")
{
    using var alice = new Wallet();
    using var bob = new Wallet();
    using var carol = new Wallet();
    using var dave = new Wallet();
    using var erin = new Wallet();
    var wallets = new[] { alice, bob, carol, dave, erin };
    var validTransactions = new System.Collections.Generic.List<Transaction>();
    for (var i = 0; i < wallets.Length; i++)
        validTransactions.Add(wallets[i].CreateTransaction(wallets[(i + 1) % wallets.Length].Address, i + 1));
    var chain = new BlockChain();
    var accepted = chain.TryAddTransactions(validTransactions, "miner", out var reason);
    Console.WriteLine($"5 signed transactions accepted: {accepted}; {reason}; valid={chain.IsChainValid()}");
    var before = chain.Chain.Count;
    var altered = wallets[0].CreateTransaction(wallets[1].Address, 1);
    altered.Amount = 999;
    var rejected = chain.TryAddTransactions(new[] { altered }, "miner", out reason);
    Console.WriteLine($"Altered transaction accepted: {rejected}; reason={reason}; block count unchanged={chain.Chain.Count == before}");
    var forged = wallets[1].CreateTransaction(wallets[2].Address, 1);
    forged.FromAddress = wallets[0].Address;
    forged.Id = TransactionService.ComputeId(forged);
    var forgedResult = new TransactionService().Verify(forged);
    Console.WriteLine($"Owner impersonation accepted: {forgedResult.IsValid}; reason={forgedResult.Reason}");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--difficulty-demo")
{
    var chain = new BlockChain();
    for (var i = 1; i <= 9; i++) chain.AddBlock("transaction " + i, "student");
    chain.PrintDifficultyHistory();
    chain.Chain[2].Data = "tampered transaction";
    var issue = chain.FindFirstInvalidBlock();
    Console.WriteLine($"Detected block {issue.Index}: {issue.Reason}");
    var repair = chain.RepairChain(issue.Index);
    Console.WriteLine($"Repaired {repair.RepairedBlocks} blocks, attempts={repair.Attempts}, elapsed={repair.Duration.TotalMilliseconds:F2} ms, IsValid={repair.IsValid}");
    Environment.Exit(0);
}
if (args.Length > 0 && args[0] == "--benchmark")
{
    var miner = new MiningService();
    var serial = await miner.MineAsync("benchmark", 3, 1);
    var parallel = await miner.MineAsync("benchmark", 3, Math.Max(2, Environment.ProcessorCount));
    Console.WriteLine($"Serial:   workers={serial.Workers}, attempts={serial.Attempts}, time={serial.Duration.TotalMilliseconds:F2} ms");
    Console.WriteLine($"Parallel: workers={parallel.Workers}, attempts={parallel.Attempts}, time={parallel.Duration.TotalMilliseconds:F2} ms");
    Console.WriteLine("Both results satisfy the same difficulty; timing depends on the machine and scheduling.");
    Environment.Exit(0);
}

await ConsoleApplication.RunAsync(args);








