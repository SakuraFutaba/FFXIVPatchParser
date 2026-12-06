using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Iced.Intel;

namespace FFXIVPatchParser;

public readonly record struct ClientImageReference(uint SiteRva, uint TargetRva);

public sealed partial class ClientFunctionIndex
{
    public sealed partial class ImageListing
    {
        // 高位存目标、低位存来源，同一目标的引用在排序后相邻。
        private ulong[] references = [];
        private ulong[] jumpSites = [];

        public int IncomingReferenceCount(uint rva) => IncomingReferencesIn(rva, 1);
        public int IncomingJumpCount(uint rva) => CountSites(jumpSites, rva, 1);

        private static int SiteStart(ulong[] sites, ulong target)
        {
            int lo = 0, hi = sites.Length;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if ((sites[mid] >> 32) < target) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        private int IncomingReferencesIn(uint rva, int length) => CountSites(references, rva, length);

        private static int CountSites(ulong[] sites, uint rva, int length) => length <= 0 ? 0 :
            SiteStart(sites, (ulong)rva + (uint)length) - SiteStart(sites, rva);

        public IEnumerable<ClientImageReference> ReadIncomingReferences(uint rva, int length, CancellationToken token = default) =>
            ReadSites(references, rva, length, token);

        public IEnumerable<ClientImageReference> ReadIncomingJumps(uint rva, int length, CancellationToken token = default) =>
            ReadSites(jumpSites, rva, length, token);

        private static IEnumerable<ClientImageReference> ReadSites(ulong[] sites, uint rva, int length, CancellationToken token)
        {
            if (length <= 0) yield break;
            int end = SiteStart(sites, (ulong)rva + (uint)length);
            for (int i = SiteStart(sites, rva); i < end; i++)
            {
                token.ThrowIfCancellationRequested();
                yield return new((uint)sites[i], (uint)(sites[i] >> 32));
            }
        }

        private void IndexImageReferences(CancellationToken token)
        {
            string path = Path.Combine(Workspace.Temp, "exe-image-index", imageCacheKey + "-xref-sites-v2.bin");
            if (TryLoadReferences(path)) return;
            var found = new List<ulong>();
            var jumps = new List<ulong>();
            foreach (var (_, site, _, instruction) in EnumerateInstructions(0, upwards: false, token))
            {
                var destination = NearTarget(instruction);
                if (destination is uint target && FindSpan(rvaSpans, target, file: false) != null)
                {
                    (instruction.FlowControl == FlowControl.Call ? found : jumps).Add(PackSite(site, target));
                }
                if (instruction.IsIPRelativeMemoryOperand && instruction.IPRelativeMemoryAddress <= uint.MaxValue &&
                    instruction.IPRelativeMemoryAddress != destination)
                    Add(site, (uint)instruction.IPRelativeMemoryAddress);
            }
            foreach (uint site in pointerLocations)
            {
                token.ThrowIfCancellationRequested();
                if (!owner.Map(site, false, out int offset, out int remaining) || remaining < 8) continue;
                ulong va = BinaryPrimitives.ReadUInt64LittleEndian(owner.image.AsSpan(offset));
                if (va >= owner.ImageBase && va - owner.ImageBase <= uint.MaxValue) Add(site, (uint)(va - owner.ImageBase));
            }
            foreach (uint site in owner.ImportSlotRvas)
            {
                token.ThrowIfCancellationRequested();
                if (owner.FindImportSlot(site)?.HintNameRva is not uint target ||
                    !owner.Map(site, false, out int offset, out int remaining) || remaining < 8 ||
                    BinaryPrimitives.ReadUInt64LittleEndian(owner.image.AsSpan(offset)) != target) continue;
                Add(site, target);
            }
            references = found.ToArray();
            jumpSites = jumps.ToArray();
            Array.Sort(references);
            Array.Sort(jumpSites);
            token.ThrowIfCancellationRequested();
            SaveReferences(path);

            void Add(uint site, uint target)
            {
                if (FindSpan(rvaSpans, target, file: false) != null) found.Add(PackSite(site, target));
            }
        }

        private static ulong PackSite(uint site, uint target) => ((ulong)target << 32) | site;

        private bool TryLoadReferences(string path)
        {
            try
            {
                using var input = new BinaryReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
                int count = input.ReadInt32(), jumps = input.ReadInt32();
                if (count < 0 || jumps < 0 || 40L + count * 8L + jumps * 8L != input.BaseStream.Length ||
                    input.BaseStream.Length > owner.image.Length * 4L) return false;
                var digest = input.ReadBytes(32);
                var entries = new ulong[count];
                var destinations = new ulong[jumps];
                var entryBytes = MemoryMarshal.AsBytes(entries.AsSpan());
                var jumpBytes = MemoryMarshal.AsBytes(destinations.AsSpan());
                input.BaseStream.ReadExactly(entryBytes);
                input.BaseStream.ReadExactly(jumpBytes);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                hash.AppendData(entryBytes);
                hash.AppendData(jumpBytes);
                if (!hash.GetHashAndReset().AsSpan().SequenceEqual(digest)) return false;
                references = entries;
                jumpSites = destinations;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        private void SaveReferences(string path)
        {
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using (var output = new BinaryWriter(new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
                {
                    var entries = MemoryMarshal.AsBytes(references.AsSpan());
                    var jumps = MemoryMarshal.AsBytes(jumpSites.AsSpan());
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    hash.AppendData(entries);
                    hash.AppendData(jumps);
                    output.Write(references.Length);
                    output.Write(jumpSites.Length);
                    output.Write(hash.GetHashAndReset());
                    output.Write(entries);
                    output.Write(jumps);
                }
                File.Move(pending, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(pending); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
