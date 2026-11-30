using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace BlockCHain
{
    internal static class ConsoleApplication
    {
        public static async Task RunAsync(string[] args)
        {
            var port = ReadOption(args, "--port", 5000);
            var dataPath = ReadTextOption(args, "--data") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "blockchain.json");
            var chain = new BlockChain();
            var loadReason = string.Empty;
            if (File.Exists(dataPath) && ChainStore.TryLoad(dataPath, out var saved, out loadReason))
            {
                if (saved.Count > 1) chain.TryReplaceChain(saved, out loadReason);
                Console.WriteLine(loadReason);
            }
            else if (File.Exists(dataPath)) Console.WriteLine(loadReason);

            var mempool = new MempoolService(chain);
            using (var node = new NetworkNode(chain, mempool, port))
            {
                node.Status += message => Console.WriteLine("[Network] " + message);
                node.TransactionReceived += transaction => Console.WriteLine("[Mempool] Received transaction " + transaction.Id);
                try { node.Start(); }
                catch (SocketException ex) { Console.WriteLine("Could not start network listener: " + ex.Message); }

                foreach (var endpoint in ReadTextOptions(args, "--connect"))
                {
                    if (TryParseEndpoint(endpoint, out var host, out var peerPort))
                        await node.AddPeerAsync(host, peerPort).ConfigureAwait(false);
                    else Console.WriteLine("Invalid peer address: " + endpoint);
                }

                var wallets = new List<Wallet>();
                Wallet active = null;
                Console.WriteLine("Blockchain payment node. Type a menu number; 0 exits.");
                var exit = false;
                while (!exit)
                {
                    Console.WriteLine();
                    Console.WriteLine("1 Create wallet | 2 Select wallet | 3 Send | 4 Mine pending | 5 Balances and history");
                    Console.WriteLine("6 Mempool | 7 Peers | 8 Blockchain status | 9 Connect peer | 10 Synchronize | 11 Save chain | 0 Exit");
                    Console.Write("Choice: ");
                    var choice = Console.ReadLine();
                    if (choice == null || choice.Trim() == "0") { exit = true; continue; }
                    try
                    {
                        switch (choice.Trim())
                        {
                            case "1":
                                var wallet = new Wallet(); wallets.Add(wallet); active = wallet;
                                Console.WriteLine("Wallet created and selected: " + wallet.Address);
                                break;
                            case "2":
                                for (var i = 0; i < wallets.Count; i++) Console.WriteLine($"{i + 1}. {wallets[i].Address}{(wallets[i] == active ? " (active)" : string.Empty)}");
                                if (wallets.Count == 0) { Console.WriteLine("Create a wallet first."); break; }
                                Console.Write("Wallet number: ");
                                if (int.TryParse(Console.ReadLine(), out var selection) && selection >= 1 && selection <= wallets.Count)
                                { active = wallets[selection - 1]; Console.WriteLine("Active wallet: " + active.Address); }
                                else Console.WriteLine("Invalid wallet number.");
                                break;
                            case "3":
                                if (active == null) { Console.WriteLine("Create or select a wallet first."); break; }
                                Console.Write("Recipient address: "); var recipient = Console.ReadLine();
                                Console.Write("Amount: ");
                                if (!decimal.TryParse(Console.ReadLine(), out var amount) || amount <= 0) { Console.WriteLine("Enter a positive amount."); break; }
                                var available = mempool.GetAvailableBalance(active.Address);
                                if (amount > available) { Console.WriteLine($"Insufficient available balance ({available:0.########} BTC)."); break; }
                                var payment = active.CreateTransaction(recipient, amount);
                                var submitted = mempool.Submit(payment);
                                Console.WriteLine(submitted.Reason + " Transaction ID: " + payment.Id);
                                if (submitted.Accepted) await node.BroadcastTransactionAsync(payment).ConfigureAwait(false);
                                break;
                            case "4":
                                if (active == null) { Console.WriteLine("Create or select a wallet first; the active wallet receives the block reward."); break; }
                                var pending = mempool.TakeForMining(100).ToList();
                                if (pending.Count == 0) chain.AddBlock("", active.Address);
                                else if (!chain.TryAddTransactions(pending, active.Address, out var blockReason)) { Console.WriteLine(blockReason); break; }
                                var confirmedIds = pending.Select(transaction => transaction.Id).ToList();
                                mempool.RemoveConfirmed(confirmedIds);
                                Console.WriteLine($"Block mined. Height={chain.Chain.Count - 1}; reward={chain.Chain.Last().MiningReward:0.########} BTC; confirmed={confirmedIds.Count}.");
                                break;
                            case "5":
                                if (wallets.Count == 0) Console.WriteLine("No wallets yet.");
                                foreach (var item in wallets)
                                {
                                    var confirmed = chain.GetBalance(item.Address);
                                    var spendable = mempool.GetAvailableBalance(item.Address);
                                    Console.WriteLine($"{item.Address}  confirmed={confirmed:0.########} BTC  available={spendable:0.########} BTC{(item == active ? "  [active]" : string.Empty)}");
                                    var confirmedTx = chain.Chain.SelectMany(block => block.Transactions ?? new List<Transaction>()).Where(tx => tx.FromAddress == item.Address || tx.ToAddress == item.Address).Select(tx => new { Tx = tx, Confirmed = true });
                                    var pendingTx = mempool.GetPendingTransactions().Where(tx => tx.FromAddress == item.Address || tx.ToAddress == item.Address).Select(tx => new { Tx = tx, Confirmed = false });
                                    foreach (var entry in confirmedTx.Concat(pendingTx).OrderBy(entry => entry.Tx.Timestamp))
                                        Console.WriteLine($"  {(entry.Confirmed ? "confirmed" : "pending ")} {(entry.Tx.FromAddress == item.Address ? "sent to " + entry.Tx.ToAddress : "received from " + entry.Tx.FromAddress)} {entry.Tx.Amount:0.########} BTC  {entry.Tx.Id}");
                                }
                                break;
                            case "6":
                                var queue = mempool.GetPendingTransactions();
                                Console.WriteLine($"Mempool: {queue.Count} transaction(s).");
                                foreach (var tx in queue) Console.WriteLine($"{tx.Id} | {tx.FromAddress} -> {tx.ToAddress} | {tx.Amount:0.########} BTC");
                                break;
                            case "7":
                                Console.WriteLine($"This node: {node.Address}");
                                if (node.Peers.Count == 0) Console.WriteLine("No peers connected.");
                                foreach (var peer in node.Peers) Console.WriteLine(peer);
                                break;
                            case "8":
                                var issue = chain.FindFirstInvalidBlock();
                                Console.WriteLine($"Height={chain.Chain.Count - 1}; difficulty={chain.Difficulty}; valid={issue == null}; mempool={mempool.GetPendingTransactions().Count}; peers={node.Peers.Count}");
                                if (issue != null) Console.WriteLine($"Invalid block {issue.Index}: {issue.Reason}");
                                break;
                            case "9":
                                Console.Write("Peer host:port: ");
                                if (TryParseEndpoint(Console.ReadLine(), out var host, out var peerPort)) await node.AddPeerAsync(host, peerPort).ConfigureAwait(false);
                                else Console.WriteLine("Enter an address such as 127.0.0.1:5001.");
                                break;
                            case "10": await node.SynchronizeAsync().ConfigureAwait(false); Console.WriteLine("Chain synchronization and mempool exchange finished."); break;
                            case "11": ChainStore.Save(chain, dataPath); Console.WriteLine("Chain saved to " + dataPath); break;
                            default: Console.WriteLine("Unknown menu choice."); break;
                        }
                    }
                    catch (Exception ex) { Console.WriteLine("Operation failed: " + ex.Message); }
                }
                foreach (var wallet in wallets) wallet.Dispose();
                try { ChainStore.Save(chain, dataPath); Console.WriteLine("Chain saved on exit."); }
                catch (Exception ex) { Console.WriteLine("Could not save chain on exit: " + ex.Message); }
            }
        }

        private static int ReadOption(string[] args, string name, int fallback)
        {
            var value = ReadTextOption(args, name);
            return int.TryParse(value, out var parsed) && parsed >= 1 && parsed <= 65535 ? parsed : fallback;
        }
        private static string ReadTextOption(string[] args, string name)
        {
            var index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        private static IEnumerable<string> ReadTextOptions(string[] args, string name)
        {
            for (var i = 0; i < args.Length - 1; i++) if (args[i] == name) yield return args[++i];
        }
        private static bool TryParseEndpoint(string value, out string host, out int port)
        {
            host = null; port = 0;
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            var split = value.LastIndexOf(':');
            if (split <= 0 || !int.TryParse(value.Substring(split + 1), out port) || port < 1 || port > 65535) return false;
            host = value.Substring(0, split).Trim('[', ']');
            return host.Length > 0;
        }
    }
}
