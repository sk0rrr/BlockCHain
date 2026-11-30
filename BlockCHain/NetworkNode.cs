using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BlockCHain
{
    [DataContract]
    public sealed class PeerAddress
    {
        [DataMember] public string Host { get; set; }
        [DataMember] public int Port { get; set; }
        public string Key => (Host ?? string.Empty).Trim().ToLowerInvariant() + ":" + Port;
        public override string ToString() => Host + ":" + Port;
    }

    [DataContract]
    internal sealed class NetworkMessage
    {
        [DataMember] public string Type { get; set; }
        [DataMember] public string Data { get; set; }
    }

    /// <summary>Small newline-delimited TCP P2P layer for the existing chain and mempool.</summary>
    public sealed class NetworkNode : IDisposable
    {
        private readonly BlockChain _chain;
        private readonly MempoolService _mempool;
        private readonly TcpListener _listener;
        private readonly object _peerLock = new object();
        private readonly HashSet<string> _knownPeers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private Task _acceptTask;
        private int _started;

        public int Port { get; }
        public string AdvertisedHost { get; }
        public PeerAddress Address => new PeerAddress { Host = AdvertisedHost, Port = Port };
        public event Action<Transaction> TransactionReceived;
        public event Action<string> Status;

        public NetworkNode(BlockChain chain, MempoolService mempool, int port, string advertisedHost = null)
        {
            _chain = chain ?? throw new ArgumentNullException(nameof(chain));
            _mempool = mempool ?? throw new ArgumentNullException(nameof(mempool));
            if (port < 1 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            Port = port;
            AdvertisedHost = string.IsNullOrWhiteSpace(advertisedHost) ? FindAdvertisedHost() : NormalizeHost(advertisedHost);
            _listener = new TcpListener(IPAddress.Any, Port);
        }

        public IReadOnlyList<PeerAddress> Peers
        {
            get { lock (_peerLock) return _knownPeers.Select(ParsePeer).Where(peer => peer != null).ToList().AsReadOnly(); }
        }

        public void Start()
        {
            if (Interlocked.Exchange(ref _started, 1) != 0) return;
            _listener.Start();
            _acceptTask = AcceptLoopAsync(_stop.Token);
            OnStatus("Listening on " + Address);
        }

        public async Task<bool> AddPeerAsync(string host, int port, bool discover = true)
        {
            var peer = new PeerAddress { Host = NormalizeHost(host), Port = port };
            if (!TryAddPeer(peer)) return false;
            return await ConnectPeerAsync(peer, discover).ConfigureAwait(false);
        }

        private async Task<bool> ConnectPeerAsync(PeerAddress peer, bool discover)
        {
            try
            {
                await SendRequestAsync(peer, "ADD_PEER", Serialize(Address)).ConfigureAwait(false);
                var chainText = await SendRequestAsync(peer, "GET_CHAIN", string.Empty).ConfigureAwait(false);
                var blocks = ChainWireCodec.DecodeChain(chainText);
                if (blocks != null && _chain.TryReplaceChain(blocks, out var chainReason))
                {
                    _mempool.Revalidate();
                    OnStatus("Chain synchronized from " + peer + ": " + chainReason);
                }

                var pendingText = await SendRequestAsync(peer, "GET_MEMPOOL", string.Empty).ConfigureAwait(false);
                var pending = ChainWireCodec.DecodeTransactions(pendingText);
                foreach (var transaction in pending) AcceptAndRelay(transaction, peer.Key);

                if (discover)
                {
                    var peerText = await SendRequestAsync(peer, "GET_PEERS", string.Empty).ConfigureAwait(false);
                    var discovered = Deserialize<List<PeerAddress>>(peerText) ?? new List<PeerAddress>();
                    foreach (var candidate in discovered)
                    {
                        if (candidate == null || !TryAddPeer(candidate)) continue;
                        _ = Task.Run(() => ConnectPeerAsync(candidate, false));
                    }
                }
                OnStatus("Connected to " + peer);
                return true;
            }
            catch (Exception ex)
            {
                RemovePeer(peer.Key);
                OnStatus("Could not connect to " + peer + ": " + ex.Message);
                return false;
            }
        }

        public async Task BroadcastTransactionAsync(Transaction transaction)
        {
            if (transaction == null) return;
            var json = ChainWireCodec.EncodeTransactions(new[] { transaction });
            foreach (var peer in Peers)
            {
                try { await SendRequestAsync(peer, "TRANSACTION", json).ConfigureAwait(false); }
                catch (Exception ex) { OnStatus("Peer " + peer + " is unavailable: " + ex.Message); }
            }
        }

        public async Task SynchronizeAsync()
        {
            foreach (var peer in Peers)
            {
                try
                {
                    var chainText = await SendRequestAsync(peer, "GET_CHAIN", string.Empty).ConfigureAwait(false);
                    var blocks = ChainWireCodec.DecodeChain(chainText);
                    if (blocks != null && _chain.TryReplaceChain(blocks, out var reason))
                    {
                        _mempool.Revalidate();
                        OnStatus("Chain synchronized from " + peer + ": " + reason);
                    }
                    var pendingText = await SendRequestAsync(peer, "GET_MEMPOOL", string.Empty).ConfigureAwait(false);
                    var pending = ChainWireCodec.DecodeTransactions(pendingText);
                    foreach (var transaction in pending) AcceptAndRelay(transaction, peer.Key);
                }
                catch (Exception ex) { OnStatus("Synchronization with " + peer + " failed: " + ex.Message); }
            }
        }

        private async Task AcceptLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var client = await _listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    _ = Task.Run(() => HandleClientAsync(client, token), token);
                }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) { OnStatus("Listener error: " + ex.Message); }
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken token)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 10000;
                    client.SendTimeout = 10000;
                    var remote = client.Client.RemoteEndPoint as IPEndPoint;
                    using (var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false)))
                    using (var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
                    {
                        var line = await reader.ReadLineAsync().ConfigureAwait(false);
                        if (string.IsNullOrWhiteSpace(line)) return;
                        var message = Deserialize<NetworkMessage>(line);
                        var response = await HandleMessageAsync(message, remote, token).ConfigureAwait(false);
                        await writer.WriteLineAsync(Serialize(response)).ConfigureAwait(false);
                    }
                }
                catch (Exception ex) { OnStatus("Incoming request failed: " + ex.Message); }
            }
        }

        private async Task<NetworkMessage> HandleMessageAsync(NetworkMessage message, IPEndPoint remote, CancellationToken token)
        {
            if (message == null) return Reply("ERROR", "Missing message.");
            switch (message.Type)
            {
                case "GET_CHAIN": return Reply("CHAIN", ChainWireCodec.EncodeChain(_chain.Chain));
                case "GET_MEMPOOL": return Reply("MEMPOOL", ChainWireCodec.EncodeTransactions(_mempool.GetPendingTransactions()));
                case "GET_PEERS": return Reply("PEERS", Serialize(Peers.ToList()));
                case "ADD_PEER":
                    var advertisedPeer = Deserialize<PeerAddress>(message.Data);
                    var wasAdded = TryAddPeer(advertisedPeer);
                    return Reply("OK", wasAdded ? "Peer registered." : "Peer already known or is this node.");
                case "TRANSACTION":
                    var transaction = ChainWireCodec.DecodeTransactions(message.Data).FirstOrDefault();
                    var accepted = AcceptAndRelay(transaction, remote == null ? null : RemoteKey(remote));
                    return Reply(accepted ? "ACCEPTED" : "REJECTED", accepted ? "Queued and relayed." : "Invalid, duplicate, or already confirmed.");
                case "PEERS":
                    var peers = Deserialize<List<PeerAddress>>(message.Data) ?? new List<PeerAddress>();
                    foreach (var peer in peers) TryAddPeer(peer);
                    return Reply("OK", "Peer list merged.");
                default: return Reply("ERROR", "Unknown message type: " + message.Type);
            }
        }

        private bool AcceptAndRelay(Transaction transaction, string sourceKey)
        {
            var result = _mempool.Submit(transaction);
            if (!result.Accepted) return false;
            TransactionReceived?.Invoke(transaction);
            _ = Task.Run(async () =>
            {
                foreach (var peer in Peers.Where(item => !string.Equals(item.Key, sourceKey, StringComparison.OrdinalIgnoreCase)))
                {
                    try { await SendRequestAsync(peer, "TRANSACTION", ChainWireCodec.EncodeTransactions(new[] { transaction })).ConfigureAwait(false); }
                    catch (Exception ex) { OnStatus("Relay to " + peer + " failed: " + ex.Message); }
                }
            });
            return true;
        }

        private async Task<string> SendRequestAsync(PeerAddress peer, string type, string data)
        {
            using (var client = new TcpClient())
            {
                await client.ConnectAsync(peer.Host, peer.Port).ConfigureAwait(false);
                using (var reader = new StreamReader(client.GetStream(), new UTF8Encoding(false)))
                using (var writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false)) { AutoFlush = true })
                {
                    await writer.WriteLineAsync(Serialize(new NetworkMessage { Type = type, Data = data ?? string.Empty })).ConfigureAwait(false);
                    var line = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) throw new IOException("Peer closed without a response.");
                    var response = Deserialize<NetworkMessage>(line);
                    if (response.Type == "ERROR") throw new IOException(response.Data);
                    return response.Data;
                }
            }
        }

        private bool TryAddPeer(PeerAddress peer)
        {
            if (peer == null || string.IsNullOrWhiteSpace(peer.Host) || peer.Port < 1 || peer.Port > 65535) return false;
            peer.Host = NormalizeHost(peer.Host);
            if (peer.Port == Port && IsLoopbackOrLocal(peer.Host)) return false;
            lock (_peerLock) return _knownPeers.Add(peer.Key);
        }

        private void RemovePeer(string key) { lock (_peerLock) _knownPeers.Remove(key); }
        private static PeerAddress ParsePeer(string key)
        {
            var split = key.LastIndexOf(':');
            if (split <= 0 || !int.TryParse(key.Substring(split + 1), out var port)) return null;
            return new PeerAddress { Host = key.Substring(0, split), Port = port };
        }
        private bool IsLoopbackOrLocal(string host)
        {
            if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || IPAddress.TryParse(host, out var address) && IPAddress.IsLoopback(address)) return true;
            return string.Equals(host, AdvertisedHost, StringComparison.OrdinalIgnoreCase);
        }
        private static string RemoteKey(IPEndPoint endpoint) => NormalizeHost(endpoint.Address.ToString()) + ":" + endpoint.Port;
        private static string NormalizeHost(string host)
        {
            var normalized = host.Trim().Trim('[', ']').ToLowerInvariant();
            return normalized == "localhost" ? IPAddress.Loopback.ToString() : normalized;
        }
        private static string FindAdvertisedHost()
        {
            try
            {
                var address = Dns.GetHostAddresses(Dns.GetHostName())
                    .FirstOrDefault(item => item.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(item));
                if (address != null) return address.ToString();
            }
            catch { }
            return IPAddress.Loopback.ToString();
        }
        private static NetworkMessage Reply(string type, string data) => new NetworkMessage { Type = type, Data = data ?? string.Empty };
        private void OnStatus(string message) { Status?.Invoke(message); }

        private static string Serialize<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private static T Deserialize<T>(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return default(T);
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(value))) return (T)serializer.ReadObject(stream);
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
            try { _acceptTask?.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _stop.Dispose();
        }
    }
}
