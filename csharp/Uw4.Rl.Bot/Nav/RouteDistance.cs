using System.Collections.Concurrent;
using Uw4.Core.Rules;
using Uw4.Core.Sailing;
using Uw4.Data;

namespace Uw4.Bot.Nav;

/// <summary>
/// 港到港的估計航程（像素）：優先用 sail_routes.json 的航線最短路（Core 的 SailRoutes.Path，長度是實際繞陸的路徑長），
/// 沒有航線相連時退回「直線 × 1.5」。為什麼不用直線：奧斯陸→斯德哥爾摩這種要繞半島的航段，直線會低估兩三倍，
/// 規劃以為 7 天、出海才發現要 25 天，結果反覆緊急返港（Phase 2 第一輪實跑抓到）。
/// 地圖與航線都是靜態資料，結果全行程共用快取。
/// </summary>
public static class RouteDistance
{
    private static readonly ConcurrentDictionary<(int, int), double> Cache = new();

    public static double Pixels(World w, SailRoutes routes, int a, int b)
    {
        if (a == b) return 0;
        var key = a < b ? (a, b) : (b, a);
        return Cache.GetOrAdd(key, k =>
        {
            TownStatic sa = w.TownStatics[k.Item1], sb = w.TownStatics[k.Item2];
            double straight = PassMap.PixelDistance(sa.SeaEntryX, sa.SeaEntryY, sb.SeaEntryX, sb.SeaEntryY);
            IReadOnlyList<SailRoute>? path = routes.Path(k.Item1, k.Item2);
            if (path is { Count: > 0 })
            {
                double len = path.Sum(r => (double)r.Length);
                // 航線長度比直線還短（資料單位或捷徑異常）時，以直線為下界。
                return Math.Max(len, straight);
            }
            return straight * 1.5;
        });
    }

    /// <summary>
    /// Phase 4.1h 續航安全航線（七主角共用、純航線圖演算法）：
    /// 標準 SailRoutes.Path 只求總距離最短，跨大西洋會直接排布利斯特↔哈瓦那（9,347 px）、拉斯帕馬斯↔聖約翰（5,597 px）、綠角↔卡恩內（4,078 px），
    /// 導致 25 天續航的 4 砲台主力艦隊永遠跨不進新大陸（即使綠角↔伯南布哥只要 3,139 px ≈ 16 天）。
    /// ① 若標準最短路的每段都 ≤ maxLegPixels 且中途港已啟用，直接沿用；
    /// ② 否則只用「單段 ≤ maxLegPixels、兩端港皆已啟用」的航線求最短路；
    /// ③ 仍無路可通時改求「瓶頸段長度最小（minimax）、同瓶頸再求總長最短」的航線，確保一定走最短的大洋橋（例如綠角↔伯南布哥）。
    /// </summary>
    public static IReadOnlyList<SailRoute>? SafePath(World w, SailRoutes routes, int from, int to, double maxLegPixels, Func<int, bool>? allowStop = null)
    {
        if (from == to) return Array.Empty<SailRoute>();
        bool Active(int t) => t == from || t == to || (t >= 0 && t < Uw4Constants.TOWN_COUNT && t < w.Towns.Length && TownQueries.IsActive(w, t) && (allowStop == null || allowStop(t)));
        IReadOnlyList<SailRoute>? raw = routes.Path(from, to);
        if (raw is { Count: > 0 } && raw.All(r => r.Length <= maxLegPixels && Active(r.StartTownId) && Active(r.EndTownId)))
            return raw;

        // ② 單段長度受限的 Bellman-Ford
        var dist = new Dictionary<int, int> { [from] = 0 };
        var via = new Dictionary<int, (SailRoute Route, int Prev)>();
        for (int round = 0; round < SailRoutes.MaxLegs; round++)
        {
            bool changed = false;
            foreach (SailRoute r in routes.Routes)
            {
                if (r.Length > maxLegPixels || !Active(r.StartTownId) || !Active(r.EndTownId)) continue;
                changed |= RelaxLen(r, r.StartTownId, r.EndTownId);
                changed |= RelaxLen(r, r.EndTownId, r.StartTownId);
            }
            if (!changed) break;
        }
        if (dist.ContainsKey(to)) return Reconstruct(via, from, to);

        // ③ 最小瓶頸（minimax）備援：先壓低整條路的最長單段，再壓低總長
        var best = new Dictionary<int, (int MaxEdge, int Total)> { [from] = (0, 0) };
        via.Clear();
        for (int round = 0; round < SailRoutes.MaxLegs; round++)
        {
            bool changed = false;
            foreach (SailRoute r in routes.Routes)
            {
                if (!Active(r.StartTownId) || !Active(r.EndTownId)) continue;
                changed |= RelaxMiniMax(r, r.StartTownId, r.EndTownId);
                changed |= RelaxMiniMax(r, r.EndTownId, r.StartTownId);
            }
            if (!changed) break;
        }
        return best.ContainsKey(to) ? Reconstruct(via, from, to) : allowStop == null ? raw : null;

        bool RelaxLen(SailRoute r, int a, int b)
        {
            if (!dist.TryGetValue(a, out int da)) return false;
            int cand = da + r.Length;
            if (dist.TryGetValue(b, out int db) && db <= cand) return false;
            dist[b] = cand;
            via[b] = (r, a);
            return true;
        }

        bool RelaxMiniMax(SailRoute r, int a, int b)
        {
            if (!best.TryGetValue(a, out var ba)) return false;
            var cand = (Math.Max(ba.MaxEdge, r.Length), ba.Total + r.Length);
            if (best.TryGetValue(b, out var bb) && (bb.MaxEdge < cand.Item1 || (bb.MaxEdge == cand.Item1 && bb.Total <= cand.Item2))) return false;
            best[b] = cand;
            via[b] = (r, a);
            return true;
        }
    }

    /// <summary>Phase 4.3：安全航線（SafePath）總像素長度，供 CountCommit 與 HopTown 採同一把尺量進度，避免跨洋沿安全橋繞行時被標準最短路誤判打轉。</summary>
    public static double SafePixels(World w, SailRoutes routes, int from, int to, double maxLegPixels)
    {
        if (from == to) return 0;
        var path = SafePath(w, routes, from, to, maxLegPixels);
        if (path is { Count: > 0 }) return path.Sum(r => (double)r.Length);
        return Pixels(w, routes, from, to);
    }

    private static List<SailRoute> Reconstruct(Dictionary<int, (SailRoute Route, int Prev)> via, int from, int to)
    {
        var path = new List<SailRoute>();
        for (int t = to; t != from; t = via[t].Prev) path.Add(via[t].Route);
        path.Reverse();
        return path;
    }
}
