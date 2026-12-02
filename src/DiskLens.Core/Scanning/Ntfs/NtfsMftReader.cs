using System.Buffers.Binary;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DiskLens.Core.Scanning.Ntfs;

/// <summary>
/// Reads an NTFS volume's Master File Table directly (the technique WizTree and TreeSize's
/// "MFT scan" use). Every file record is parsed once, sequentially, in large reads – no
/// directory traversal at all – which is why it is an order of magnitude faster than
/// enumeration on local disks.
///
/// Works on any seekable handle: a raw volume (\\.\C:, needs admin) or an NTFS image file
/// (used by the self-tests).
/// </summary>
public sealed class NtfsMftReader
{
    // Attribute type codes
    private const uint AT_STANDARD_INFORMATION = 0x10;
    private const uint AT_ATTRIBUTE_LIST = 0x20;
    private const uint AT_FILE_NAME = 0x30;
    private const uint AT_DATA = 0x80;
    private const uint AT_END = 0xFFFFFFFF;

    public const int RootRecord = 5;

    private readonly SafeFileHandle _handle;
    private readonly long _volumeOffset;

    public int BytesPerSector { get; private set; }
    public long BytesPerCluster { get; private set; }
    public int RecordSize { get; private set; }
    public long MftStartLcn { get; private set; }
    public long TotalSectors { get; private set; }

    // ---- Result arrays, indexed by MFT record number ----
    public int RecordCount { get; private set; }
    public string?[] Names = Array.Empty<string>();
    public int[] Parents = Array.Empty<int>();
    public byte[] NameNs = Array.Empty<byte>();     // namespace of chosen name (255 = none)
    public ushort[] Seq = Array.Empty<ushort>();
    public ushort[] ParentSeq = Array.Empty<ushort>();
    public byte[] RecFlags = Array.Empty<byte>();   // 1 = in use, 2 = directory, 4 = data sizes set
    public long[] Sizes = Array.Empty<long>();
    public long[] Allocs = Array.Empty<long>();
    public long[] Created = Array.Empty<long>();    // DateTime ticks (UTC)
    public long[] Modified = Array.Empty<long>();
    public long[] Accessed = Array.Empty<long>();
    public uint[] Attrs = Array.Empty<uint>();
    /// <summary>Additional names of hard-linked files (the primary name is in Names/Parents).</summary>
    public List<HardLink> ExtraLinks = new();
    public readonly record struct HardLink(int Record, int Parent, ushort ParentSeq, string Name);

    public const byte F_INUSE = 1, F_DIR = 2, F_SIZESET = 4;

    public NtfsMftReader(SafeFileHandle handle, long volumeOffset = 0)
    {
        _handle = handle;
        _volumeOffset = volumeOffset;
    }

    private void ReadAt(long offset, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = RandomAccess.Read(_handle, buffer[total..], _volumeOffset + offset + total);
            if (n <= 0) throw new EndOfStreamException($"Short read at volume offset {offset + total}");
            total += n;
        }
    }

    public void ReadBootSector()
    {
        Span<byte> boot = stackalloc byte[512];
        ReadAt(0, boot);
        if (Encoding.ASCII.GetString(boot.Slice(3, 8)) != "NTFS    ")
            throw new InvalidDataException("Not an NTFS volume (boot sector OEM id is not 'NTFS').");

        BytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot[0x0B..]);
        int spc = boot[0x0D];
        if (spc > 0x80) spc = 1 << (256 - spc);          // 128K+ clusters (Win10 1709+)
        BytesPerCluster = (long)spc * BytesPerSector;
        TotalSectors = BinaryPrimitives.ReadInt64LittleEndian(boot[0x28..]);
        MftStartLcn = BinaryPrimitives.ReadInt64LittleEndian(boot[0x30..]);
        sbyte cpr = (sbyte)boot[0x40];
        RecordSize = cpr < 0 ? 1 << -cpr : (int)(cpr * BytesPerCluster);
        if (BytesPerSector < 256 || BytesPerCluster <= 0 || RecordSize < 256 || RecordSize > 65536)
            throw new InvalidDataException("Implausible NTFS geometry in boot sector.");
    }

    public long VolumeBytes => TotalSectors * BytesPerSector;

    /// <summary>Data runs of $MFT::$DATA as (LCN, cluster count). LCN = -1 for sparse.</summary>
    private List<(long lcn, long count)> _mftRuns = new();
    private long _mftDataSize;

    /// <summary>Parse the whole MFT. <paramref name="onProgress"/> gets 0..1.</summary>
    public void Read(Action<double>? onProgress = null, CancellationToken ct = default)
    {
        if (BytesPerCluster == 0) ReadBootSector();
        LoadMftLayout();

        long recordCount = _mftDataSize / RecordSize;
        if (recordCount > int.MaxValue) throw new NotSupportedException("MFT too large.");
        RecordCount = (int)recordCount;
        int n = RecordCount;
        Names = new string?[n];
        Parents = new int[n];
        Array.Fill(Parents, -1);
        NameNs = new byte[n];
        Array.Fill(NameNs, (byte)255);
        Seq = new ushort[n];
        ParentSeq = new ushort[n];
        RecFlags = new byte[n];
        Sizes = new long[n];
        Allocs = new long[n];
        Created = new long[n];
        Modified = new long[n];
        Accessed = new long[n];
        Attrs = new uint[n];
        ExtraLinks = new List<HardLink>();

        // Read in large chunks along the MFT's runs.
        int recordsPerChunk = Math.Max(1, (int)(4L * 1024 * 1024 / RecordSize));
        var buffer = new byte[recordsPerChunk * RecordSize];
        long vcnBytePos = 0;    // byte position within the MFT stream
        int recordIndex = 0;

        foreach (var (lcn, count) in _mftRuns)
        {
            long runBytes = count * BytesPerCluster;
            long runPos = 0;
            while (runPos < runBytes && recordIndex < n)
            {
                ct.ThrowIfCancellationRequested();
                long remainingInRun = runBytes - runPos;
                long remainingRecords = n - recordIndex;
                int toRead = (int)Math.Min(buffer.Length, Math.Min(remainingInRun, remainingRecords * RecordSize));
                toRead -= toRead % RecordSize;
                if (toRead <= 0) break;
                var span = buffer.AsSpan(0, toRead);
                if (lcn < 0) span.Clear();
                else ReadAt(lcn * BytesPerCluster + runPos, span);

                for (int off = 0; off < toRead; off += RecordSize)
                {
                    ParseRecord(span.Slice(off, RecordSize), recordIndex);
                    recordIndex++;
                }
                runPos += toRead;
                vcnBytePos += toRead;
                onProgress?.Invoke((double)recordIndex / n);
            }
        }
    }

    // ------------------------------------------------------------------ $MFT layout

    private void LoadMftLayout()
    {
        var rec = new byte[RecordSize];
        ReadAt(MftStartLcn * BytesPerCluster, rec);
        if (!ApplyFixups(rec)) throw new InvalidDataException("$MFT record 0 is corrupt.");

        var runs = new List<(long vcn, List<(long, long)> runs)>();
        long dataSize = -1;
        List<(long startVcn, long recordRef)>? extensionRefs = null;

        foreach (var a in EnumerateAttributes(rec))
        {
            if (a.Type == AT_DATA && a.NameLength == 0 && a.NonResident)
            {
                var span = rec.AsSpan(a.Offset, a.Length);
                long startVcn = BinaryPrimitives.ReadInt64LittleEndian(span[0x10..]);
                if (startVcn == 0) dataSize = BinaryPrimitives.ReadInt64LittleEndian(span[0x30..]);
                runs.Add((startVcn, DecodeRuns(span)));
            }
            else if (a.Type == AT_ATTRIBUTE_LIST)
            {
                extensionRefs = ReadAttributeListDataRefs(rec, a);
            }
        }

        // Very fragmented MFT: $DATA continues in extension records listed in $ATTRIBUTE_LIST.
        if (extensionRefs != null)
        {
            _mftRuns = Flatten(runs);
            foreach (var (startVcn, recRef) in extensionRefs)
            {
                if (startVcn == 0 && runs.Any(r => r.vcn == 0)) continue;
                if (runs.Any(r => r.vcn == startVcn)) continue;
                var ext = ReadRecordViaRuns(recRef);
                if (ext == null) continue;
                foreach (var a in EnumerateAttributes(ext))
                {
                    if (a.Type == AT_DATA && a.NameLength == 0 && a.NonResident)
                    {
                        var span = ext.AsSpan(a.Offset, a.Length);
                        long sv = BinaryPrimitives.ReadInt64LittleEndian(span[0x10..]);
                        if (sv == 0) dataSize = BinaryPrimitives.ReadInt64LittleEndian(span[0x30..]);
                        if (!runs.Any(r => r.vcn == sv)) runs.Add((sv, DecodeRuns(span)));
                    }
                }
            }
        }

        if (dataSize <= 0 || runs.Count == 0) throw new InvalidDataException("Could not locate $MFT data runs.");
        _mftRuns = Flatten(runs);
        _mftDataSize = dataSize;
    }

    private static List<(long, long)> Flatten(List<(long vcn, List<(long, long)> runs)> runs)
        => runs.OrderBy(r => r.vcn).SelectMany(r => r.runs).ToList();

    private byte[]? ReadRecordViaRuns(long recordNumber)
    {
        long byteOffset = recordNumber * RecordSize;
        long pos = 0;
        foreach (var (lcn, count) in _mftRuns)
        {
            long len = count * BytesPerCluster;
            if (byteOffset < pos + len)
            {
                if (lcn < 0) return null;
                var rec = new byte[RecordSize];
                ReadAt(lcn * BytesPerCluster + (byteOffset - pos), rec);
                return ApplyFixups(rec) ? rec : null;
            }
            pos += len;
        }
        return null;
    }

    private List<(long startVcn, long recordRef)> ReadAttributeListDataRefs(byte[] rec, AttrInfo a)
    {
        var result = new List<(long, long)>();
        byte[] data;
        var span = rec.AsSpan(a.Offset, a.Length);
        if (!a.NonResident)
        {
            int vlen = (int)BinaryPrimitives.ReadUInt32LittleEndian(span[0x10..]);
            int voff = BinaryPrimitives.ReadUInt16LittleEndian(span[0x14..]);
            data = span.Slice(voff, vlen).ToArray();
        }
        else
        {
            long realSize = BinaryPrimitives.ReadInt64LittleEndian(span[0x30..]);
            var runs = DecodeRuns(span);
            data = new byte[realSize];
            long written = 0;
            foreach (var (lcn, count) in runs)
            {
                long bytes = Math.Min(count * BytesPerCluster, realSize - written);
                if (bytes <= 0) break;
                long aligned = (bytes + BytesPerSector - 1) / BytesPerSector * BytesPerSector;
                var tmp = new byte[aligned];
                if (lcn >= 0) ReadAt(lcn * BytesPerCluster, tmp);
                Array.Copy(tmp, 0, data, written, bytes);
                written += bytes;
            }
        }
        int p = 0;
        while (p + 0x1A <= data.Length)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(p));
            int len = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p + 4));
            if (len == 0) break;
            byte nameLen = data[p + 6];
            long startVcn = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(p + 8));
            long reference = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(p + 0x10)) & 0x0000FFFFFFFFFFFF;
            if (type == AT_DATA && nameLen == 0 && reference != 0) result.Add((startVcn, reference));
            p += len;
        }
        return result;
    }

    // ------------------------------------------------------------------ record parsing

    private readonly struct AttrInfo
    {
        public readonly uint Type; public readonly int Offset; public readonly int Length;
        public readonly bool NonResident; public readonly int NameLength; public readonly int NameOffset;
        public readonly ushort Flags;
        public AttrInfo(uint t, int o, int l, bool nr, int nl, int no, ushort f)
        { Type = t; Offset = o; Length = l; NonResident = nr; NameLength = nl; NameOffset = no; Flags = f; }
    }

    private static IEnumerable<AttrInfo> EnumerateAttributes(byte[] rec)
    {
        var list = new List<AttrInfo>();
        CollectAttributes(rec, list);
        return list;
    }

    private static void CollectAttributes(ReadOnlySpan<byte> rec, List<AttrInfo> list)
    {
        int off = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x14..]);
        int used = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(rec[0x18..]), (uint)rec.Length);
        while (off + 0x18 <= used)
        {
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(rec[off..]);
            if (type == AT_END) break;
            int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(rec[(off + 4)..]);
            if (len < 0x18 || off + len > used) break;
            list.Add(new AttrInfo(type, off, len, rec[off + 8] != 0, rec[off + 9],
                BinaryPrimitives.ReadUInt16LittleEndian(rec[(off + 0x0A)..]),
                BinaryPrimitives.ReadUInt16LittleEndian(rec[(off + 0x0C)..])));
            off += len;
        }
    }

    /// <summary>Applies the NTFS update-sequence fixups in place. Returns false for corrupt / non-FILE records.</summary>
    public static bool ApplyFixups(Span<byte> rec)
    {
        if (rec.Length < 48 || rec[0] != (byte)'F' || rec[1] != (byte)'I' || rec[2] != (byte)'L' || rec[3] != (byte)'E')
            return false;
        int usaOff = BinaryPrimitives.ReadUInt16LittleEndian(rec[4..]);
        int usaCount = BinaryPrimitives.ReadUInt16LittleEndian(rec[6..]);
        if (usaCount < 2 || usaOff + usaCount * 2 > rec.Length) return false;
        ushort usn = BinaryPrimitives.ReadUInt16LittleEndian(rec[usaOff..]);
        for (int i = 1; i < usaCount; i++)
        {
            int pos = i * 512 - 2;
            if (pos + 2 > rec.Length) break;
            if (BinaryPrimitives.ReadUInt16LittleEndian(rec[pos..]) != usn) return false; // torn write
            rec[pos] = rec[usaOff + i * 2];
            rec[pos + 1] = rec[usaOff + i * 2 + 1];
        }
        return true;
    }

    [ThreadStatic] private static List<AttrInfo>? _attrScratch;

    private void ParseRecord(Span<byte> rec, int index)
    {
        if (!ApplyFixups(rec)) return;
        ushort flags = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x16..]);
        if ((flags & 1) == 0) return; // not in use

        long baseRef = BinaryPrimitives.ReadInt64LittleEndian(rec[0x20..]) & 0x0000FFFFFFFFFFFF;
        bool isExtension = baseRef != 0;
        int target = isExtension ? (int)baseRef : index;
        if (target < 0 || target >= RecordCount) return;

        if (!isExtension)
        {
            RecFlags[target] |= F_INUSE;
            if ((flags & 2) != 0) RecFlags[target] |= F_DIR;
            Seq[target] = BinaryPrimitives.ReadUInt16LittleEndian(rec[0x10..]);
        }

        var attrs = _attrScratch ??= new List<AttrInfo>(16);
        attrs.Clear();
        CollectAttributes(rec, attrs);

        foreach (var a in attrs)
        {
            var span = rec.Slice(a.Offset, a.Length);
            switch (a.Type)
            {
                case AT_STANDARD_INFORMATION when !a.NonResident:
                {
                    int voff = BinaryPrimitives.ReadUInt16LittleEndian(span[0x14..]);
                    var v = span[voff..];
                    if (v.Length < 0x24) break;
                    Created[target] = FileTimeToTicks(BinaryPrimitives.ReadInt64LittleEndian(v));
                    Modified[target] = FileTimeToTicks(BinaryPrimitives.ReadInt64LittleEndian(v[0x08..]));
                    Accessed[target] = FileTimeToTicks(BinaryPrimitives.ReadInt64LittleEndian(v[0x18..]));
                    Attrs[target] = BinaryPrimitives.ReadUInt32LittleEndian(v[0x20..]);
                    break;
                }
                case AT_FILE_NAME when !a.NonResident:
                {
                    int voff = BinaryPrimitives.ReadUInt16LittleEndian(span[0x14..]);
                    var v = span[voff..];
                    if (v.Length < 0x42) break;
                    byte ns = v[0x41];
                    int nameLen = v[0x40];
                    if (0x42 + nameLen * 2 > v.Length) break;
                    long parentRef = BinaryPrimitives.ReadInt64LittleEndian(v);
                    int parent = (int)(parentRef & 0x0000FFFFFFFFFFFF);
                    ushort pseq = (ushort)((ulong)parentRef >> 48);
                    var nameSpan = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(v.Slice(0x42, nameLen * 2));

                    // Preference: Win32&DOS(3) / Win32(1) > POSIX(0) > DOS(2)
                    int rank = ns switch { 3 => 3, 1 => 3, 0 => 2, _ => 1 };
                    int curRank = NameNs[target] switch { 3 => 3, 1 => 3, 0 => 2, 2 => 1, _ => 0 };

                    if (curRank >= 2 && ns != 2)
                    {
                        // Second non-DOS name: a hard link in another place (or same folder, other name).
                        if (parent != Parents[target] || !nameSpan.SequenceEqual(Names[target]))
                            ExtraLinks.Add(new HardLink(target, parent, pseq, new string(nameSpan)));
                        break;
                    }
                    if (rank <= curRank) break;
                    if (curRank == 2 && Names[target] != null) // POSIX link replaced by a Win32 one: keep it as extra link
                        ExtraLinks.Add(new HardLink(target, Parents[target], ParentSeq[target], Names[target]!));
                    Parents[target] = parent;
                    ParentSeq[target] = pseq;
                    Names[target] = new string(nameSpan);
                    NameNs[target] = ns;
                    break;
                }
                case AT_DATA when a.NameLength == 0:
                {
                    if (!a.NonResident)
                    {
                        Sizes[target] = BinaryPrimitives.ReadUInt32LittleEndian(span[0x10..]);
                        Allocs[target] = 0; // resident: lives inside the MFT record
                        RecFlags[target] |= F_SIZESET;
                    }
                    else
                    {
                        long startVcn = BinaryPrimitives.ReadInt64LittleEndian(span[0x10..]);
                        if (startVcn != 0) break; // sizes are only valid in the first extent
                        ushort compUnit = BinaryPrimitives.ReadUInt16LittleEndian(span[0x22..]);
                        long alloc = BinaryPrimitives.ReadInt64LittleEndian(span[0x28..]);
                        long real = BinaryPrimitives.ReadInt64LittleEndian(span[0x30..]);
                        bool compressedOrSparse = compUnit != 0 || (a.Flags & 0x8001) != 0;
                        if (compressedOrSparse && span.Length >= 0x48)
                            alloc = BinaryPrimitives.ReadInt64LittleEndian(span[0x40..]);
                        Sizes[target] = real;
                        Allocs[target] = alloc;
                        RecFlags[target] |= F_SIZESET;
                    }
                    break;
                }
            }
        }
    }

    private static long FileTimeToTicks(long ft)
    {
        if (ft <= 0 || ft > DateTime.MaxValue.ToFileTimeUtc()) return 0;
        return DateTime.FromFileTimeUtc(ft).Ticks;
    }

    /// <summary>Decodes a non-resident attribute's mapping pairs into (LCN, count) runs.</summary>
    private static List<(long lcn, long count)> DecodeRuns(ReadOnlySpan<byte> attr)
    {
        var runs = new List<(long, long)>();
        int p = BinaryPrimitives.ReadUInt16LittleEndian(attr[0x20..]);
        long lcn = 0;
        while (p < attr.Length && attr[p] != 0)
        {
            int header = attr[p++];
            int lenBytes = header & 0x0F, offBytes = header >> 4;
            if (lenBytes == 0 || p + lenBytes + offBytes > attr.Length) break;
            long count = 0;
            for (int i = 0; i < lenBytes; i++) count |= (long)attr[p + i] << (8 * i);
            p += lenBytes;
            if (offBytes == 0)
            {
                runs.Add((-1, count)); // sparse
            }
            else
            {
                long delta = 0;
                for (int i = 0; i < offBytes; i++) delta |= (long)attr[p + i] << (8 * i);
                if ((attr[p + offBytes - 1] & 0x80) != 0) delta |= -1L << (8 * offBytes); // sign-extend
                p += offBytes;
                lcn += delta;
                runs.Add((lcn, count));
            }
        }
        return runs;
    }

    /// <summary>True when the record is in use and its parent reference is still valid.</summary>
    public bool IsLinked(int i)
    {
        if ((RecFlags[i] & F_INUSE) == 0 || Names[i] == null) return false;
        int p = Parents[i];
        if (p < 0 || p >= RecordCount || (RecFlags[p] & F_INUSE) == 0) return false;
        return Seq[p] == ParentSeq[i] || ParentSeq[i] == 0;
    }
}
