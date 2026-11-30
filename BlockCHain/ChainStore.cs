using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BlockCHain
{
    /// <summary>Optional JSON persistence for the chain. Wallet private keys are never stored here.</summary>
    public static class ChainStore
    {
        public static void Save(BlockChain chain, string path)
        {
            if (chain == null) throw new ArgumentNullException(nameof(chain));
            if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A file path is required.", nameof(path));
            var fullPath = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath));
            var tempPath = fullPath + ".tmp";
            File.WriteAllText(tempPath, ChainWireCodec.EncodeChain(chain.Chain), new UTF8Encoding(false));
            if (File.Exists(fullPath)) File.Replace(tempPath, fullPath, null);
            else File.Move(tempPath, fullPath);
        }

        public static bool TryLoad(string path, out List<Block> blocks, out string reason)
        {
            blocks = null;
            if (!File.Exists(path)) { reason = "No saved chain file exists."; return false; }
            try
            {
                blocks = ChainWireCodec.DecodeChain(File.ReadAllText(path, Encoding.UTF8));
                if (blocks == null || blocks.Count == 0) { reason = "Saved chain is empty."; blocks = null; return false; }
                var verifier = new BlockChain();
                if (blocks[0].Hash != verifier.Chain[0].Hash) { reason = "Saved chain has a different network genesis."; blocks = null; return false; }
                if (blocks.Count > 1 && !verifier.TryReplaceChain(blocks, out reason)) { blocks = null; return false; }
                reason = "Saved chain loaded and validated.";
                return true;
            }
            catch (Exception ex) { blocks = null; reason = "Could not load saved chain: " + ex.Message; return false; }
        }
    }
}
