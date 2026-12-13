using System;
using System.Collections.Generic;

namespace MapEditor3D;

/// <summary>
/// 寻路（A*，8 方向）。规则见 游戏基础框架.md 第二章“寻路”，与 pathfinding/pathfind.py 保持一致。
/// 格子索引 = lat * Width + x。
/// </summary>
public static class PathFinder
{
	/// <summary>上坡：坡度倍率 = 1 + UpK × dh²。</summary>
	public const float UpK = 2.0f;
	/// <summary>下坡：坡度倍率 = 1 − DownK × |dh|，不低于 DownMin。</summary>
	public const float DownK = 0.15f;
	public const float DownMin = 0.4f;
	/// <summary>海拔：目标格的倍率 = 1 + AltK × 高度等级。</summary>
	public const float AltK = 0.2f;

	private const float Sqrt2 = 1.41421356f;

	/// <summary>海洋、高原、不可通行不可移动。</summary>
	public static bool IsBlocked(byte terrain) => terrain == 3 || terrain == 4 || terrain == 5;

	/// <summary>地形倍率：平地 1，山地 2.5，水域 3。</summary>
	public static float TerrainMul(byte terrain)
	{
		switch (terrain)
		{
			case 1: return 2.5f;
			case 2: return 3.0f;
			default: return 1f;
		}
	}

	private static int Level(MapData d, int idx) => Math.Min((int)d.Elevation[idx], 6);

	private static float StepCost(MapData d, int a, int b, float dist)
	{
		int la = Level(d, a);
		int lb = Level(d, b);
		int dh = lb - la;
		float slope;
		if (dh > 0) slope = 1f + UpK * dh * dh;
		else if (dh < 0) slope = Math.Max(DownMin, 1f - DownK * (-dh));
		else slope = 1f;
		float altitude = 1f + AltK * lb;
		return dist * TerrainMul(d.Terrain[b]) * slope * altitude;
	}

	private static float Octile(int dx, int dy)
	{
		dx = Math.Abs(dx);
		dy = Math.Abs(dy);
		return (dx + dy) + (Sqrt2 - 2f) * Math.Min(dx, dy);
	}

	/// <summary>
	/// 求起点到终点的代价最小路径。失败时返回 false，并给出原因（中文）。
	/// </summary>
	public static bool Find(MapData d, int sx, int sy, int gx, int gy,
		out List<(int x, int lat)> path, out float cost, out string error)
	{
		path = null;
		cost = 0f;
		error = null;
		int w = d.Width;
		int h = d.Height;

		if (sx < 0 || sx >= w || sy < 0 || sy >= h || gx < 0 || gx >= w || gy < 0 || gy >= h)
		{
			error = "坐标超出地图范围。";
			return false;
		}

		int s = sy * w + sx;
		int g = gy * w + gx;
		if (IsBlocked(d.Terrain[s]))
		{
			error = $"起点为{d.TerrainName(d.Terrain[s])}，无法通行。";
			return false;
		}
		if (IsBlocked(d.Terrain[g]))
		{
			error = $"终点为{d.TerrainName(d.Terrain[g])}，无法通行。";
			return false;
		}

		int n = w * h;
		var best = new float[n];
		var came = new int[n];
		var closed = new bool[n];
		for (int i = 0; i < n; i++)
		{
			best[i] = float.PositiveInfinity;
			came[i] = -1;
		}
		best[s] = 0f;

		var pq = new PriorityQueue<int, float>();
		pq.Enqueue(s, DownMin * Octile(sx - gx, sy - gy));

		int[] ndx = { -1, 1, 0, 0, -1, 1, -1, 1 };
		int[] ndy = { 0, 0, -1, 1, -1, -1, 1, 1 };
		float[] ndist = { 1f, 1f, 1f, 1f, Sqrt2, Sqrt2, Sqrt2, Sqrt2 };

		while (pq.TryDequeue(out int cur, out _))
		{
			if (closed[cur])
				continue;
			if (cur == g)
				break;
			closed[cur] = true;

			int cx = cur % w;
			int cy = cur / w;
			float gc = best[cur];
			for (int k = 0; k < 8; k++)
			{
				int nx = cx + ndx[k];
				int ny = cy + ndy[k];
				if (nx < 0 || nx >= w || ny < 0 || ny >= h)
					continue;
				int nb = ny * w + nx;
				if (closed[nb] || IsBlocked(d.Terrain[nb]))
					continue;

				float ng = gc + StepCost(d, cur, nb, ndist[k]);
				if (ng < best[nb])
				{
					best[nb] = ng;
					came[nb] = cur;
					float hh = DownMin * Octile(nx - gx, ny - gy);
					pq.Enqueue(nb, ng + hh);
				}
			}
		}

		if (float.IsPositiveInfinity(best[g]))
		{
			error = "两点之间没有可通行的路线。";
			return false;
		}

		var result = new List<(int x, int lat)>();
		for (int cur = g; cur != -1; cur = came[cur])
			result.Add((cur % w, cur / w));
		result.Reverse();

		path = result;
		cost = best[g];
		return true;
	}

	/// <summary>路径的实际长度（公里），按格子中心的经纬度计算。</summary>
	public static double LengthKm(MapData d, List<(int x, int lat)> path)
	{
		double total = 0;
		for (int i = 1; i < path.Count; i++)
		{
			var a = path[i - 1];
			var b = path[i];
			double lat0 = d.LatOf((a.lat + b.lat) / 2);
			double dx = (d.LonOf(b.x) - d.LonOf(a.x)) * 111.32 * Math.Cos(lat0 * Math.PI / 180.0);
			double dy = (d.LatOf(b.lat) - d.LatOf(a.lat)) * 110.57;
			total += Math.Sqrt(dx * dx + dy * dy);
		}
		return total;
	}
}
