using System.Text;

namespace Seiton.Services;

/// <summary>名前検索の 1 件。</summary>
/// <param name="Rank">有名さ（Wikipedia の言語版数）。大きいほど有名。</param>
/// <param name="Exact">名前（別名を含む）が完全一致した。</param>
internal readonly record struct MgcPoiHit(string Name, double Lat, double Lon, uint Rank, uint Qid, bool Exact);

/// <summary>
/// 有名な場所の名前 → 座標（mgc-poi.bin、Wikidata 由来の CC0 データ）。名前（別名を含む）の完全一致を先に、続いて前方一致。
/// それぞれ有名さの高い順。形式と検索の手順は mgc リポジトリの crates/mgc/src/poi.rs に合わせてある。
/// 通信はしない。スレッドセーフ（読み取りだけ）。
/// </summary>
internal sealed class MgcPoi
{
    private const int HeaderLen = 48;
    private const int EntryRec = 20;
    private const int KeyRec = 8;
    private const double PoiQ = 1e5; // 座標の量子化倍率（1e-5 度 ≒ 1m）

    private readonly byte[] _b;
    private readonly uint _nEntries, _nKeys, _attr;
    private readonly long _entries, _keys, _strings;

    public int Count => (int)_nEntries;

    /// <summary>データの取得日（yyyymmdd）。</summary>
    public int Retrieved { get; }

    public string Attribution => MgcBin.Str(_b, _strings, _attr);

    private MgcPoi(byte[] b)
    {
        _b = b;
        if (b.Length < HeaderLen || b[0] != (byte)'M' || b[1] != (byte)'G' || b[2] != (byte)'P' || b[3] != 0)
            throw new InvalidDataException("mgc: mgc-poi.bin ではありません");
        if (MgcBin.U16(b, 4) != 1) throw new InvalidDataException("mgc: 未対応の形式のバージョンです");
        _nEntries = MgcBin.U32(b, 8);
        _nKeys = MgcBin.U32(b, 12);
        _entries = MgcBin.U32(b, 16);
        _keys = MgcBin.U32(b, 20);
        _strings = MgcBin.U32(b, 24);
        if (MgcBin.U32(b, 28) != b.Length) throw new InvalidDataException("mgc: ファイルの長さが合いません");
        _attr = MgcBin.U32(b, 32);
        Retrieved = (int)MgcBin.U32(b, 36);
        long len = b.Length;
        if (_entries + _nEntries * (long)EntryRec > len || _keys + _nKeys * (long)KeyRec > len || _strings > len)
            throw new InvalidDataException("mgc: 領域が範囲外です");
    }

    public static MgcPoi FromBytes(byte[] bytes) => new(bytes);

    /// <summary>ファイルから読む。無い・壊れているときは null。</summary>
    public static MgcPoi? TryLoad(string path)
    {
        try
        {
            return new MgcPoi(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// 検索キーの正規化: 全角英数記号→半角、英字は小文字、空白・中点・ハイフンを除く。
    /// 作る側（mgc-build）と検索する側で同じ規則でなければ引けないので、Rust 実装（poi.rs の normalize）と揃えること。
    /// </summary>
    public static string Normalize(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c0 in s)
        {
            var c = c0 is >= '！' and <= '～' ? (char)(c0 - 0xFEE0) : c0;
            if (char.IsWhiteSpace(c) || c is '・' or '･' or '·' or '-' or '‐') continue;
            sb.Append(c);
        }
        return sb.ToString().ToLowerInvariant();
    }

    private ReadOnlySpan<byte> KeyBytes(uint i)
    {
        var o = _keys + i * (long)KeyRec;
        var p = _strings + MgcBin.U32(_b, o);
        var len = MgcBin.U16(_b, p);
        if (p + 2 + len > _b.Length) throw new InvalidDataException("mgc: キーが範囲外です");
        return _b.AsSpan((int)p + 2, len);
    }

    private uint KeyEntry(uint i) => MgcBin.U32(_b, _keys + i * (long)KeyRec + 4);

    private MgcPoiHit HitAt(uint entry, bool exact)
    {
        if (entry >= _nEntries) throw new InvalidDataException("mgc: 項目番号が範囲外です");
        var o = _entries + entry * (long)EntryRec;
        return new MgcPoiHit(
            MgcBin.Str(_b, _strings, MgcBin.U32(_b, o + 12)),
            MgcBin.I32(_b, o) / PoiQ,
            MgcBin.I32(_b, o + 4) / PoiQ,
            MgcBin.U32(_b, o + 8),
            MgcBin.U32(_b, o + 16),
            exact);
    }

    /// <summary>名前検索。完全一致を先に、続いて前方一致。それぞれ有名さの高い順。最大 <paramref name="limit"/> 件。</summary>
    public List<MgcPoiHit> Search(string query, int limit)
    {
        var result = new List<MgcPoiHit>();
        var q = Normalize(query);
        if (q.Length == 0 || limit <= 0) return result;
        var qb = Encoding.UTF8.GetBytes(q);

        // 下限二分探索（キーはバイト列の昇順）
        uint lo = 0, hi = _nKeys;
        while (lo < hi)
        {
            var mid = lo + (hi - lo) / 2;
            if (KeyBytes(mid).SequenceCompareTo(qb) < 0) lo = mid + 1;
            else hi = mid;
        }

        var found = new List<(uint Entry, bool Exact)>();
        for (var i = lo; i < _nKeys; i++)
        {
            var k = KeyBytes(i);
            if (!k.StartsWith(qb)) break;
            found.Add((KeyEntry(i), k.SequenceEqual(qb)));
        }

        // 同じ項目は完全一致を優先して 1 件に。項目番号が小さいほど有名
        found.Sort((a, b) => a.Entry != b.Entry ? a.Entry.CompareTo(b.Entry) : b.Exact.CompareTo(a.Exact));
        var unique = new List<(uint Entry, bool Exact)>();
        foreach (var f in found)
        {
            if (unique.Count == 0 || unique[^1].Entry != f.Entry) unique.Add(f);
        }
        unique.Sort((a, b) => a.Exact != b.Exact ? b.Exact.CompareTo(a.Exact) : a.Entry.CompareTo(b.Entry));
        foreach (var (entry, exact) in unique.Take(limit)) result.Add(HitAt(entry, exact));
        return result;
    }
}
