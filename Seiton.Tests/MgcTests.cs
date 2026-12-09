using System.Globalization;
using Seiton.Services;
using Xunit;

namespace Seiton.Tests;

/// <summary>
/// 市区町村・POI の読み取り（Seiton\Services\MgcGeo.cs / MgcPoi.cs）。
/// 本体は mgc リポジトリ（Rust）の実装で、ここはその C# 版。同じ結果を返すことを、Rust 実装の出力を固定した
/// 正解データ（TestData\geo-*.tsv、poi-expected.txt。mgc の tests/golden を写したもの）で確かめる。
/// </summary>
public class MgcTests
{
    private static string Data(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", name);

    private static readonly Lazy<MgcGeo> Geo = new(() => MgcGeo.FromBytes(File.ReadAllBytes(Data("mgc.bin"))));
    private static readonly Lazy<MgcPoi> Poi = new(() => MgcPoi.FromBytes(File.ReadAllBytes(Data("mgc-poi.bin"))));

    private static string FormatGeo(MgcMuni? m) =>
        m is { } v ? $"{v.Code}\t{v.Prefecture}\t{v.Name}\t{(v.Borderline ? 1 : 0)}" : "\t\t\t";

    private static string FormatPoi(MgcPoiHit h) =>
        string.Join('\t', h.Name, h.Lat.ToString("F5", CultureInfo.InvariantCulture), h.Lon.ToString("F5", CultureInfo.InvariantCulture), h.Rank, h.Qid, h.Exact ? 1 : 0);

    [Fact]
    public void 座標4509点がRust実装と完全に一致する()
    {
        var points = File.ReadAllLines(Data("geo-points.txt")).Where(l => l.Length > 0).ToArray();
        var expected = File.ReadAllLines(Data("geo-expected.tsv"));
        Assert.Equal(points.Length, expected.Length);
        var geo = Geo.Value;
        var mismatches = new List<string>();
        for (var i = 0; i < points.Length; i++)
        {
            var t = points[i].Split(' ');
            var got = FormatGeo(geo.Lookup(double.Parse(t[0], CultureInfo.InvariantCulture), double.Parse(t[1], CultureInfo.InvariantCulture)));
            if (got != expected[i]) mismatches.Add($"{points[i]}: 期待 [{expected[i]}] 実際 [{got}]");
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} / {points.Length} 点が不一致:\n" + string.Join('\n', mismatches.Take(10)));
    }

    [Fact]
    public void POI名前検索58クエリがRust実装と完全に一致する()
    {
        var expected = new List<(string Query, List<string> Lines)>();
        foreach (var line in File.ReadAllLines(Data("poi-expected.txt")))
        {
            if (line.StartsWith("## ", StringComparison.Ordinal)) expected.Add((line[3..], []));
            else if (line.Length > 0) expected[^1].Lines.Add(line);
        }
        Assert.Equal(58, expected.Count);
        var poi = Poi.Value;
        var mismatches = new List<string>();
        foreach (var (query, lines) in expected)
        {
            var got = poi.Search(query, 10).Select(FormatPoi).ToList();
            if (!got.SequenceEqual(lines)) mismatches.Add($"「{query}」: 期待 {lines.Count} 件 / 実際 {got.Count} 件\n  期待: {string.Join(" | ", lines.Take(3))}\n  実際: {string.Join(" | ", got.Take(3))}");
        }
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} クエリが不一致:\n" + string.Join('\n', mismatches.Take(5)));
    }

    [Fact]
    public void 東京タワーは港区()
    {
        var m = Geo.Value.Lookup(35.6586, 139.7454);
        Assert.NotNull(m);
        Assert.Equal("13103", m!.Value.Code);
        Assert.Equal("東京都港区", m.Value.FullName);
    }

    [Theory]
    [InlineData(35.6812, 139.7671, "13101")] // 東京駅
    [InlineData(43.0621, 141.3544, "01101")] // 札幌市役所
    [InlineData(34.6873, 135.5262, "27128")] // 大阪城
    [InlineData(34.9858, 135.7588, "26106")] // 京都駅（下京区）
    [InlineData(26.2124, 127.6809, "47201")] // 那覇市役所
    public void 既知の地点(double lat, double lon, string code) => Assert.Equal(code, Geo.Value.Lookup(lat, lon)?.Code);

    [Fact]
    public void 海上と範囲外とNaNは該当なし()
    {
        var geo = Geo.Value;
        Assert.Null(geo.Lookup(30.0, 150.0));
        Assert.Null(geo.Lookup(0.0, 0.0));
        Assert.Null(geo.Lookup(double.NaN, 139.0));
        Assert.Null(geo.Lookup(35.0, double.PositiveInfinity));
    }

    [Fact]
    public void メタデータが読める()
    {
        Assert.Equal(1905, Geo.Value.MuniCount);
        Assert.Equal(2026, Geo.Value.DataYear);
        Assert.Contains("国土数値情報", Geo.Value.Attribution);
        Assert.Equal(19032, Poi.Value.Count);
        Assert.Contains("Wikidata", Poi.Value.Attribution);
    }

    [Fact]
    public void 表示用の名前_境界付近には付近を付ける()
    {
        Assert.Equal("東京都港区", GeoPlaces.Format(new MgcMuni("13103", "東京都", "港区", false)));
        Assert.Equal("東京都港区付近", GeoPlaces.Format(new MgcMuni("13103", "東京都", "港区", true)));
        Assert.Null(GeoPlaces.Format(null));
    }

    [Fact]
    public void 壊れたデータは例外か_ファイルが無ければnull()
    {
        Assert.Throws<InvalidDataException>(() => MgcGeo.FromBytes(new byte[100]));
        Assert.Throws<InvalidDataException>(() => MgcGeo.FromBytes([(byte)'M', (byte)'G', (byte)'C', 0]));
        Assert.Throws<InvalidDataException>(() => MgcPoi.FromBytes(new byte[100]));
        using var dir = new TempDir();
        Assert.Null(MgcGeo.TryLoad(dir.Combine("無い.bin")));
        File.WriteAllBytes(dir.Combine("壊れ.bin"), new byte[200]);
        Assert.Null(MgcGeo.TryLoad(dir.Combine("壊れ.bin")));
        Assert.Null(MgcPoi.TryLoad(dir.Combine("壊れ.bin")));
    }

    [Fact]
    public void 検索キーの正規化はRust実装と同じ()
    {
        Assert.Equal("abc東京タワー1", MgcPoi.Normalize("Ａｂｃ　東京・タワー-1"));
        Assert.Equal("", MgcPoi.Normalize(" 　・-"));
    }

    [Fact]
    public void POIは別名でも引け_同名は有名な順()
    {
        var poi = Poi.Value;
        Assert.Equal("鹿苑寺", poi.Search("金閣寺", 5)[0].Name);
        var shimizu = poi.Search("清水寺", 5);
        Assert.True(shimizu.Count >= 2);
        Assert.True(shimizu[0].Rank >= shimizu[1].Rank);
        Assert.Empty(poi.Search("", 5));
        Assert.Empty(poi.Search("東京", 0));
        Assert.Empty(poi.Search("存在しない場所xyz", 5));
    }
}
