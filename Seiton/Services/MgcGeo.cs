using System.Buffers.Binary;
using System.Text;

namespace Seiton.Services;

/// <summary>座標から割り出した市区町村。</summary>
internal readonly record struct MgcMuni(string Code, string Prefecture, string Name, bool Borderline)
{
    /// <summary>「東京都港区」のような、都道府県から続けた名前。</summary>
    public string FullName => Prefecture + Name;
}

/// <summary>mgc.bin / mgc-poi.bin を読むための共通の部品（リトルエンディアン、範囲外は例外）。</summary>
internal static class MgcBin
{
    public static uint U32(byte[] b, long o)
    {
        if (o < 0 || o + 4 > b.Length) throw new InvalidDataException("mgc: 範囲外を読もうとしました");
        return BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)o, 4));
    }

    public static int I32(byte[] b, long o) => unchecked((int)U32(b, o));

    public static ushort U16(byte[] b, long o)
    {
        if (o < 0 || o + 2 > b.Length) throw new InvalidDataException("mgc: 範囲外を読もうとしました");
        return BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan((int)o, 2));
    }

    /// <summary>文字列領域の先頭から rel の位置にある「u16 長 + UTF-8」の文字列。</summary>
    public static string Str(byte[] b, long stringsOff, uint rel)
    {
        var p = stringsOff + rel;
        var len = U16(b, p);
        if (p + 2 + len > b.Length) throw new InvalidDataException("mgc: 文字列が範囲外です");
        return Encoding.UTF8.GetString(b, (int)p + 2, len);
    }

    public static uint Varint(byte[] b, ref int pos)
    {
        uint v = 0;
        var shift = 0;
        while (true)
        {
            if (shift > 28 || pos >= b.Length) throw new InvalidDataException("mgc: 不正な可変長整数です");
            var x = b[pos++];
            v |= (uint)(x & 0x7F) << shift;
            if ((x & 0x80) == 0) return v;
            shift += 7;
        }
    }

    public static int Unzigzag(uint v) => (int)(v >> 1) ^ -(int)(v & 1);
}

/// <summary>
/// 座標 → 市区町村の、読み取り専用の逆ジオコーダ（mgc.bin、国土数値情報 N03 を簡略化したもの）。
/// 形式と判定の手順は mgc リポジトリの crates/mgc/src/format.rs と lib.rs に合わせてある（Rust 実装と同じ結果を返す。
/// 一致は Seiton.Tests の MgcGeoTests が、Rust 実装の出力を固定した正解データで確かめる）。
/// 通信はしない。スレッドセーフ（読み取りだけ）。
/// </summary>
internal sealed class MgcGeo
{
    private const int HeaderLen = 80;
    private const int MuniRec = 16;
    private const int PolyRec = 24;
    private const uint NoneCell = 0xFFFF_FFFF;
    private const uint BoundaryBit = 0x8000_0000;
    private const double Q = 1e4; // 座標の量子化倍率（1e-4 度 ≒ 10m）
    private const double FallbackQ = 18.0; // どのポリゴンにも入らない点を最寄りに寄せる許容量（約 200m）

    private sealed record MuniBase(string Code, string Prefecture, string Name);

    private readonly record struct Poly(uint Muni, int MinLat, int MinLon, int MaxLat, int MaxLon, uint Data);

    private readonly byte[] _b;
    private readonly int _originLat, _originLon, _cell;
    private readonly uint _cols, _rows, _nMunis, _nPolys, _attr, _borderQ, _nLists;
    private readonly long _strings, _munis, _pidx, _pdata, _grid, _blist;
    private readonly MuniBase?[] _muniCache;

    public int DataYear { get; }
    public int MuniCount => (int)_nMunis;

    /// <summary>出典・加工表示。画面のどこかに必ず出すこと。</summary>
    public string Attribution => MgcBin.Str(_b, _strings, _attr);

    private MgcGeo(byte[] b)
    {
        _b = b;
        if (b.Length < HeaderLen || b[0] != (byte)'M' || b[1] != (byte)'G' || b[2] != (byte)'C' || b[3] != 0)
            throw new InvalidDataException("mgc: mgc.bin ではありません");
        if (MgcBin.U16(b, 4) != 1) throw new InvalidDataException("mgc: 未対応の形式のバージョンです");
        DataYear = (int)MgcBin.U32(b, 8);
        _originLat = MgcBin.I32(b, 12);
        _originLon = MgcBin.I32(b, 16);
        _cell = MgcBin.I32(b, 20);
        _cols = MgcBin.U32(b, 24);
        _rows = MgcBin.U32(b, 28);
        _nMunis = MgcBin.U32(b, 32);
        _nPolys = MgcBin.U32(b, 36);
        _attr = MgcBin.U32(b, 40);
        _strings = MgcBin.U32(b, 44);
        _munis = MgcBin.U32(b, 48);
        _pidx = MgcBin.U32(b, 52);
        _pdata = MgcBin.U32(b, 56);
        _grid = MgcBin.U32(b, 60);
        _blist = MgcBin.U32(b, 64);
        if (MgcBin.U32(b, 68) != b.Length) throw new InvalidDataException("mgc: ファイルの長さが合いません");
        var borderQ = MgcBin.U32(b, 72);
        _borderQ = borderQ == 0 ? 10 : borderQ;
        if (_cell <= 0 || _cols == 0 || _rows == 0) throw new InvalidDataException("mgc: グリッドが不正です");

        long len = b.Length;
        if (_munis + _nMunis * (long)MuniRec > len
            || _pidx + _nPolys * (long)PolyRec > len
            || _grid + (long)_cols * _rows * 4 > len
            || _pdata > len || _strings > len || _blist + 4 > len)
            throw new InvalidDataException("mgc: 領域が範囲外です");
        _nLists = MgcBin.U32(b, _blist);
        if (_blist + 4 + ((long)_nLists + 1) * 4 > len) throw new InvalidDataException("mgc: 境界リストが範囲外です");
        _muniCache = new MuniBase?[_nMunis];
    }

    public static MgcGeo FromBytes(byte[] bytes) => new(bytes);

    /// <summary>ファイルから読む。無い・壊れているときは null（アプリは位置の名前を出さないだけにする）。</summary>
    public static MgcGeo? TryLoad(string path)
    {
        try
        {
            return new MgcGeo(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>座標 → 市区町村。海上・範囲外は null。境界付近は <see cref="MgcMuni.Borderline"/> が true。</summary>
    public MgcMuni? Lookup(double lat, double lon)
    {
        if (!double.IsFinite(lat) || !double.IsFinite(lon)) return null;
        var qlat = Math.Round(lat * Q, MidpointRounding.AwayFromZero);
        var qlon = Math.Round(lon * Q, MidpointRounding.AwayFromZero);
        var fy = (qlat - _originLat) / _cell;
        var fx = (qlon - _originLon) / _cell;
        if (fy < 0 || fx < 0 || fy >= _rows || fx >= _cols) return null;
        var idx = (long)(uint)fy * _cols + (uint)fx;
        var cell = MgcBin.U32(_b, _grid + idx * 4);
        if (cell == NoneCell) return null;
        if ((cell & BoundaryBit) == 0) return Muni(cell, false);
        return ResolveBoundary(cell & ~BoundaryBit, qlat, qlon);
    }

    private MgcMuni? ResolveBoundary(uint list, double qlat, double qlon)
    {
        if (list >= _nLists) return null;
        var offs = _blist + 4;
        var ids = offs + ((long)_nLists + 1) * 4;
        long s = MgcBin.U32(_b, offs + list * 4L);
        long e = MgcBin.U32(_b, offs + (list + 1L) * 4);

        var kx = Math.Cos(qlat / Q * (Math.PI / 180.0));
        var bestD = double.PositiveInfinity;
        uint bestM = 0;
        var hasBest = false;
        uint? hit = null;
        for (var i = s; i < e; i++)
        {
            var rec = PolyAt(MgcBin.U32(_b, ids + i * 4));
            var rings = Rings(rec);
            var inBbox = qlat >= rec.MinLat && qlat <= rec.MaxLat && qlon >= rec.MinLon && qlon <= rec.MaxLon;
            if (hit is null && inBbox && Inside(rings, qlat, qlon)) hit = rec.Muni;
            foreach (var r in rings)
            {
                var n = r.Length / 2;
                for (var k = 0; k < n; k++)
                {
                    var next = (k + 1) % n;
                    var d = SegDist(qlat, qlon, r[2 * k], r[2 * k + 1], r[2 * next], r[2 * next + 1], kx);
                    if (!hasBest || d < bestD)
                    {
                        bestD = d;
                        bestM = rec.Muni;
                        hasBest = true;
                    }
                }
            }
        }
        // 境界付近かどうかは、最寄りの辺が簡略化誤差の帯域内にあるかで決める
        if (hit is { } m) return Muni(m, hasBest && bestD <= _borderQ);
        if (hasBest && bestD <= FallbackQ) return Muni(bestM, true);
        return null;
    }

    private Poly PolyAt(uint pid)
    {
        if (pid >= _nPolys) throw new InvalidDataException("mgc: ポリゴン番号が範囲外です");
        var o = _pidx + pid * (long)PolyRec;
        return new Poly(MgcBin.U32(_b, o), MgcBin.I32(_b, o + 4), MgcBin.I32(_b, o + 8), MgcBin.I32(_b, o + 12), MgcBin.I32(_b, o + 16), MgcBin.U32(_b, o + 20));
    }

    /// <summary>リングごとの (lat, lon) を交互に並べた配列。</summary>
    private List<int[]> Rings(Poly rec)
    {
        var pos = checked((int)(_pdata + rec.Data));
        var nRings = MgcBin.Varint(_b, ref pos);
        var rings = new List<int[]>();
        for (uint i = 0; i < nRings; i++)
        {
            var n = MgcBin.Varint(_b, ref pos);
            if (n > (uint)(_b.Length - pos)) throw new InvalidDataException("mgc: リングの点数が不正です");
            var pts = new int[n * 2];
            int lat = 0, lon = 0;
            for (var k = 0; k < n; k++)
            {
                lat = unchecked(lat + MgcBin.Unzigzag(MgcBin.Varint(_b, ref pos)));
                lon = unchecked(lon + MgcBin.Unzigzag(MgcBin.Varint(_b, ref pos)));
                pts[2 * k] = lat;
                pts[2 * k + 1] = lon;
            }
            rings.Add(pts);
        }
        return rings;
    }

    /// <summary>偶奇規則の内外判定（穴を持つポリゴンは、リングを全部渡す）。</summary>
    private static bool Inside(List<int[]> rings, double lat, double lon)
    {
        var c = false;
        foreach (var r in rings)
        {
            var n = r.Length / 2;
            if (n == 0) continue;
            var j = n - 1;
            for (var i = 0; i < n; i++)
            {
                double yi = r[2 * i], xi = r[2 * i + 1];
                double yj = r[2 * j], xj = r[2 * j + 1];
                if ((yi > lat) != (yj > lat) && lon < (xj - xi) * (lat - yi) / (yj - yi) + xi) c = !c;
                j = i;
            }
        }
        return c;
    }

    /// <summary>点と線分の距離（緯度の量子化単位。経度は kx で補正）。</summary>
    private static double SegDist(double pLat, double pLon, int aLat, int aLon, int bLat, int bLon, double kx)
    {
        double py = pLat, px = pLon * kx;
        double ay = aLat, ax = aLon * kx;
        double by = bLat, bx = bLon * kx;
        double dy = by - ay, dx = bx - ax;
        var l2 = dx * dx + dy * dy;
        var t = l2 == 0.0 ? 0.0 : Math.Clamp(((px - ax) * dx + (py - ay) * dy) / l2, 0.0, 1.0);
        double cy = ay + t * dy, cx = ax + t * dx;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }

    private MgcMuni Muni(uint idx, bool borderline)
    {
        if (idx >= _nMunis) throw new InvalidDataException("mgc: 市区町村番号が範囲外です");
        var m = _muniCache[idx];
        if (m is null)
        {
            var o = _munis + idx * (long)MuniRec;
            var end = 0;
            while (end < 8 && _b[o + end] != 0) end++;
            m = new MuniBase(Encoding.UTF8.GetString(_b, (int)o, end), MgcBin.Str(_b, _strings, MgcBin.U32(_b, o + 8)), MgcBin.Str(_b, _strings, MgcBin.U32(_b, o + 12)));
            _muniCache[idx] = m;
        }
        return new MgcMuni(m.Code, m.Prefecture, m.Name, borderline);
    }
}

/// <summary>
/// アプリに同梱した mgc.bin（Assets\mgc.bin）を、最初に使うときに 1 回だけ読み込む入口。
/// 同梱が無い・壊れているときは何も出さない（写真の情報欄に市区町村が出ないだけ）。
/// </summary>
internal static class GeoPlaces
{
    public static string DataPath => Path.Combine(AppContext.BaseDirectory, "Assets", "mgc.bin");

    private static readonly Lazy<MgcGeo?> LazyGeo = new(() => MgcGeo.TryLoad(DataPath));

    public static MgcGeo? Geo => LazyGeo.Value;

    /// <summary>出典・加工表示（データが無ければ null）。</summary>
    public static string? Attribution => Geo?.Attribution;

    /// <summary>座標 → 「東京都港区」。境界付近は「東京都港区付近」。海上・範囲外・データ無しは null。</summary>
    public static string? Describe(double lat, double lon)
    {
        try
        {
            return Format(Geo?.Lookup(lat, lon));
        }
        catch (InvalidDataException)
        {
            return null; // 壊れたデータ。表示を諦めるだけで、画面は止めない
        }
    }

    internal static string? Format(MgcMuni? m) => m is { } v ? v.FullName + (v.Borderline ? "付近" : "") : null;
}
