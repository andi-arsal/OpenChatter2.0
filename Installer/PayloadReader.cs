using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;

// Pembaca payload.llarchive (format LLARCHIVE v1/v2, tanpa password) + dekoder LZMA mandiri.
// Installer tidak butuh DLL pihak ketiga: LZMA diurai oleh kelas LzmaDecoder di bawah.

sealed class PayloadEntry
{
	public string Path;
	public bool IsDir;
	public byte Method;      // 0 store, 1 deflate, 2 LZMA, 3 anggota blok solid (LZMA)
	public long Size, Packed, Offset;
	public uint Crc;
	public int Block = -1;
}

static class Payload
{
	sealed class Blk { public long Offset, Packed, Size; public bool Encrypted; }

	static byte[] data;
	static List<PayloadEntry> entries;
	static List<Blk> blocks;

	static readonly byte[] Magic = { 0x4C, 0x4C, 0x41, 0x52, 0x43, 0x48, 0x1A, 0x01 };
	static readonly byte[] EndMagic = { 0x4C, 0x4C, 0x45, 0x4E, 0x44, 0x1A, 0x01, 0x00 };
	const int FooterSize = 48;

	static void Load()
	{
		if (entries != null) return;
		using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.llarchive"))
		{
			if (s == null) throw new InvalidOperationException("payload.llarchive tidak ada di dalam installer.");
			using (MemoryStream ms = new MemoryStream())
			{
				s.CopyTo(ms);
				data = ms.ToArray();
			}
		}
		if (data.Length < 8 + FooterSize) throw new InvalidDataException("payload rusak.");
		for (int i = 0; i < 6; i++) if (data[i] != Magic[i]) throw new InvalidDataException("payload bukan LLARCHIVE.");

		int f = data.Length - FooterSize;
		long dirOff = BitConverter.ToInt64(data, f);
		long dirLen = BitConverter.ToInt64(data, f + 8);
		int count = BitConverter.ToInt32(data, f + 16);
		int flags = BitConverter.ToInt32(data, f + 20);
		for (int i = 0; i < 8; i++) if (data[f + 40 + i] != EndMagic[i]) throw new InvalidDataException("payload terpotong.");
		if ((flags & 1) != 0) throw new InvalidDataException("payload terenkripsi tidak didukung.");
		if (dirOff < 8 || dirLen < 0 || dirOff + dirLen > f) throw new InvalidDataException("direktori payload rusak.");

		byte[] plain;
		using (DeflateStream ds = new DeflateStream(new MemoryStream(data, (int)dirOff, (int)dirLen), CompressionMode.Decompress))
		using (MemoryStream o = new MemoryStream())
		{
			ds.CopyTo(o);
			plain = o.ToArray();
		}

		List<PayloadEntry> list = new List<PayloadEntry>();
		List<Blk> bl = new List<Blk>();
		using (BinaryReader r = new BinaryReader(new MemoryStream(plain), Encoding.UTF8))
		{
			string dm = Encoding.ASCII.GetString(r.ReadBytes(4));
			bool v2 = dm == "LLD2";
			if (dm != "LLD1" && !v2) throw new InvalidDataException("direktori payload rusak.");
			if (v2)
			{
				int bc = r.ReadInt32();
				for (int i = 0; i < bc; i++)
				{
					Blk b = new Blk();
					b.Offset = r.ReadInt64(); b.Packed = r.ReadInt64(); b.Size = r.ReadInt64();
					b.Encrypted = r.ReadByte() != 0;
					bl.Add(b);
				}
			}
			for (int i = 0; i < count; i++)
			{
				PayloadEntry e = new PayloadEntry();
				e.Path = r.ReadString().Replace('\\', '/').Trim('/');
				byte fl = r.ReadByte();
				e.IsDir = (fl & 1) != 0;
				if ((fl & 2) != 0) throw new InvalidDataException("payload terenkripsi tidak didukung.");
				e.Method = r.ReadByte();
				e.Size = r.ReadInt64();
				e.Packed = r.ReadInt64();
				e.Offset = r.ReadInt64();
				e.Crc = r.ReadUInt32();
				r.ReadInt64(); // mtime
				if (v2) e.Block = r.ReadInt32();
				if (e.Method == 3 && (e.Block < 0 || e.Block >= bl.Count)) throw new InvalidDataException("direktori payload rusak.");
				list.Add(e);
			}
		}
		blocks = bl;
		entries = list;
	}

	/// <summary>Nama semua file (bukan folder) di payload, memakai '/'.</summary>
	public static List<string> Names()
	{
		Load();
		List<string> l = new List<string>();
		foreach (PayloadEntry e in entries) if (!e.IsDir) l.Add(e.Path);
		return l;
	}

	public static long TotalBytes()
	{
		Load();
		long t = 0;
		foreach (PayloadEntry e in entries) if (!e.IsDir) t += e.Size;
		return t;
	}

	public static string ReadText(string name)
	{
		Load();
		foreach (PayloadEntry e in entries)
			if (!e.IsDir && string.Equals(e.Path, name, StringComparison.OrdinalIgnoreCase))
				return new UTF8Encoding(false).GetString(Read(e, new Dictionary<int, byte[]>()));
		return "";
	}

	/// <summary>Ekstrak semua file. onFile(entry, bytesSebelumnya, total) dipanggil sebelum tiap file ditulis; openOutput memberi aliran tujuan.</summary>
	public static void ExtractAll(Func<PayloadEntry, Stream> openOutput, Action<PayloadEntry, long, long> onFile)
	{
		Load();
		long total = TotalBytes(), done = 0;
		Dictionary<int, byte[]> cache = new Dictionary<int, byte[]>();
		foreach (PayloadEntry e in entries)
		{
			if (e.IsDir) continue;
			if (onFile != null) onFile(e, done, total);
			byte[] buf = Read(e, cache);
			using (Stream o = openOutput(e)) o.Write(buf, 0, buf.Length);
			done += e.Size;
		}
	}

	static byte[] Read(PayloadEntry e, Dictionary<int, byte[]> cache)
	{
		byte[] res;
		if (e.Method == 3)
		{
			byte[] blk;
			if (!cache.TryGetValue(e.Block, out blk))
			{
				cache.Clear();   // hanya satu blok yang disimpan di memori
				Blk b = blocks[e.Block];
				if (b.Encrypted) throw new InvalidDataException("payload terenkripsi tidak didukung.");
				blk = LzmaDecoder.Decode(data, (int)b.Offset, (int)b.Packed, b.Size);
				cache[e.Block] = blk;
			}
			res = new byte[e.Size];
			Buffer.BlockCopy(blk, (int)e.Offset, res, 0, (int)e.Size);
		}
		else if (e.Method == 0)
		{
			res = new byte[e.Size];
			Buffer.BlockCopy(data, (int)e.Offset, res, 0, (int)e.Size);
		}
		else if (e.Method == 1)
		{
			res = new byte[e.Size];
			using (DeflateStream ds = new DeflateStream(new MemoryStream(data, (int)e.Offset, (int)e.Packed), CompressionMode.Decompress))
				ReadFully(ds, res);
		}
		else if (e.Method == 2) res = LzmaDecoder.Decode(data, (int)e.Offset, (int)e.Packed, e.Size);
		else throw new InvalidDataException("metode kompresi tidak dikenal: " + e.Method);

		if (Crc32(res) != e.Crc) throw new InvalidDataException("CRC salah (payload rusak): " + e.Path);
		return res;
	}

	static void ReadFully(Stream s, byte[] buf)
	{
		int off = 0;
		while (off < buf.Length)
		{
			int n = s.Read(buf, off, buf.Length - off);
			if (n <= 0) throw new EndOfStreamException();
			off += n;
		}
	}

	static uint[] crcTable;
	static uint Crc32(byte[] b)
	{
		if (crcTable == null)
		{
			uint[] t = new uint[256];
			for (uint i = 0; i < 256; i++)
			{
				uint c = i;
				for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320u : c >> 1;
				t[i] = c;
			}
			crcTable = t;
		}
		uint crc = 0xFFFFFFFFu;
		for (int i = 0; i < b.Length; i++) crc = crcTable[(crc ^ b[i]) & 0xFF] ^ (crc >> 8);
		return ~crc;
	}
}

/// <summary>Dekoder LZMA (5 byte properti di depan data). Hasil didekode langsung ke buffer keluaran.</summary>
static class LzmaDecoder
{
	public static byte[] Decode(byte[] src, int offset, int length, long outSize)
	{
		if (length < 10) throw new InvalidDataException("blok LZMA terlalu pendek.");
		int d = src[offset];
		if (d >= 9 * 5 * 5) throw new InvalidDataException("properti LZMA salah.");
		int lc = d % 9; d /= 9;
		int lp = d % 5;
		int pb = d / 5;
		D dec = new D(src, offset + 5, offset + length, lc, lp, pb);
		byte[] o = new byte[outSize];
		dec.Run(o);
		return o;
	}

	sealed class Len
	{
		public ushort[] choice = Init(2);              // [0] choice, [1] choice2
		public ushort[][] low = new ushort[16][], mid = new ushort[16][];
		public ushort[] high = Init(256);
		public Len()
		{
			for (int i = 0; i < 16; i++) { low[i] = Init(8); mid[i] = Init(8); }
		}
	}

	static ushort[] Init(int n)
	{
		ushort[] a = new ushort[n];
		for (int i = 0; i < n; i++) a[i] = 1024;
		return a;
	}

	sealed class D
	{
		readonly byte[] s;
		int sp;
		readonly int end;
		uint range, code;
		readonly int lc, lp, pb;

		readonly ushort[] lit;
		readonly ushort[] isMatch = Init(12 << 4), isRep = Init(12), isRepG0 = Init(12), isRepG1 = Init(12), isRepG2 = Init(12);
		readonly ushort[] isRep0Long = Init(12 << 4);
		readonly ushort[][] posSlot = new ushort[4][];
		readonly ushort[] posDec = Init(115);
		readonly ushort[] align = Init(16);
		readonly Len lenDec = new Len(), repLenDec = new Len();

		public D(byte[] src, int start, int end, int lc, int lp, int pb)
		{
			s = src; sp = start; this.end = end;
			this.lc = lc; this.lp = lp; this.pb = pb;
			lit = Init(0x300 << (lc + lp));
			for (int i = 0; i < 4; i++) posSlot[i] = Init(64);

			if (Next() != 0) throw new InvalidDataException("aliran LZMA rusak.");
			range = 0xFFFFFFFFu;
			for (int i = 0; i < 4; i++) code = (code << 8) | (uint)Next();
		}

		int Next()
		{
			if (sp >= end) throw new InvalidDataException("aliran LZMA terpotong.");
			return s[sp++];
		}

		int Bit(ushort[] p, int i)
		{
			uint prob = p[i];
			uint bound = (range >> 11) * prob;
			int bit;
			if (code < bound) { range = bound; p[i] = (ushort)(prob + ((2048 - prob) >> 5)); bit = 0; }
			else { range -= bound; code -= bound; p[i] = (ushort)(prob - (prob >> 5)); bit = 1; }
			if (range < (1u << 24)) { range <<= 8; code = (code << 8) | (uint)Next(); }
			return bit;
		}

		uint Direct(int n)
		{
			uint res = 0;
			for (; n > 0; n--)
			{
				range >>= 1;
				uint b = 0;
				if (code >= range) { code -= range; b = 1; }
				if (range < (1u << 24)) { range <<= 8; code = (code << 8) | (uint)Next(); }
				res = (res << 1) | b;
			}
			return res;
		}

		int Tree(ushort[] p, int n)
		{
			int m = 1;
			for (int i = 0; i < n; i++) m = (m << 1) + Bit(p, m);
			return m - (1 << n);
		}

		int RevTree(ushort[] p, int off, int n)
		{
			int m = 1, sym = 0;
			for (int i = 0; i < n; i++)
			{
				int b = Bit(p, off + m);
				m = (m << 1) + b;
				sym |= b << i;
			}
			return sym;
		}

		int DecodeLen(Len l, int ps)
		{
			if (Bit(l.choice, 0) == 0) return Tree(l.low[ps], 3);
			if (Bit(l.choice, 1) == 0) return 8 + Tree(l.mid[ps], 3);
			return 16 + Tree(l.high, 8);
		}

		public void Run(byte[] o)
		{
			long outSize = o.Length;
			long pos = 0;
			int state = 0;
			uint rep0 = 0, rep1 = 0, rep2 = 0, rep3 = 0;
			int pbMask = (1 << pb) - 1, lpMask = (1 << lp) - 1;

			while (pos < outSize)
			{
				int posState = (int)pos & pbMask;
				if (Bit(isMatch, (state << 4) + posState) == 0)
				{
					int prev = pos > 0 ? o[pos - 1] : 0;
					int b = 0x300 * ((((int)pos & lpMask) << lc) + (prev >> (8 - lc)));
					int sym = 1;
					if (state >= 7)
					{
						int mb = o[pos - rep0 - 1];
						do
						{
							int matchBit = (mb >> 7) & 1;
							mb <<= 1;
							int bit = Bit(lit, b + ((1 + matchBit) << 8) + sym);
							sym = (sym << 1) | bit;
							if (matchBit != bit) break;
						} while (sym < 0x100);
					}
					while (sym < 0x100) sym = (sym << 1) | Bit(lit, b + sym);
					o[pos++] = (byte)sym;
					state = state < 4 ? 0 : (state < 10 ? state - 3 : state - 6);
					continue;
				}

				int len;
				if (Bit(isRep, state) != 0)
				{
					if (pos == 0) throw new InvalidDataException("aliran LZMA rusak.");
					if (Bit(isRepG0, state) == 0)
					{
						if (Bit(isRep0Long, (state << 4) + posState) == 0)
						{
							state = state < 7 ? 9 : 11;
							o[pos] = o[pos - rep0 - 1];
							pos++;
							continue;
						}
					}
					else
					{
						uint dist;
						if (Bit(isRepG1, state) == 0) dist = rep1;
						else
						{
							if (Bit(isRepG2, state) == 0) dist = rep2;
							else { dist = rep3; rep3 = rep2; }
							rep2 = rep1;
						}
						rep1 = rep0;
						rep0 = dist;
					}
					len = DecodeLen(repLenDec, posState);
					state = state < 7 ? 8 : 11;
				}
				else
				{
					rep3 = rep2; rep2 = rep1; rep1 = rep0;
					len = DecodeLen(lenDec, posState);
					state = state < 7 ? 7 : 10;

					int slot = Tree(posSlot[len > 3 ? 3 : len], 6);
					if (slot < 4) rep0 = (uint)slot;
					else
					{
						int nd = (slot >> 1) - 1;
						uint dist = (uint)((2 | (slot & 1)) << nd);
						if (slot < 14) dist += (uint)RevTree(posDec, (int)dist - slot, nd);
						else
						{
							dist += Direct(nd - 4) << 4;
							dist += (uint)RevTree(align, 0, 4);
						}
						rep0 = dist;
						if (rep0 == 0xFFFFFFFFu) break;   // penanda akhir
					}
				}

				len += 2;
				if (rep0 >= pos) throw new InvalidDataException("aliran LZMA rusak (jarak).");
				long from = pos - rep0 - 1;
				for (; len > 0 && pos < outSize; len--) o[pos++] = o[from++];
			}
			if (pos != outSize) throw new InvalidDataException("aliran LZMA lebih pendek dari ukuran yang dinyatakan.");
		}
	}
}
